using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Application.Live;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

// A pending application as its applicant sees it (/me, and the answer to applying).
public sealed record PendingApplicationDto(Guid CommunityId, string Name, string Slug, DateTimeOffset AppliedOn)
{
    public static Task<List<PendingApplicationDto>> OfAsync(IAppDbContext db, Guid userId, CancellationToken ct) =>
        db.CommunityApplications
            .AsNoTracking()
            .Where(a => a.UserId == userId && a.Status == ApplicationStatus.Pending
                && !db.CommunityMemberships.Any(m => m.CommunityId == a.CommunityId && m.UserId == a.UserId))
            .Join(db.Communities, a => a.CommunityId, c => c.Id, (a, c) => new { c.Id, c.Name, c.Slug, a.AppliedOn })
            .OrderBy(x => x.Slug)
            .Select(x => new PendingApplicationDto(x.Id, x.Name, x.Slug, x.AppliedOn))
            .ToListAsync(ct);
}

// An application as the community's admins see it in their queue: who (user name, names, profile basics), the message
// and the date. No email address, as in the member list, and no account status: a ban is a system-level sanction, so
// the community's admins only learn whether granting works (CanBeGranted).
public sealed record ApplicationDto(
    Guid Id,
    Guid UserId,
    string UserName,
    string? FirstName,
    string? FamilyName,
    string? Specialisation,
    string? Organisation,
    string? City,
    string? Country,
    bool CanBeGranted,
    string? Message,
    DateTimeOffset AppliedOn,
    ApplicationStatus Status)
{
    internal static async Task<List<ApplicationDto>> LoadAsync(
        IAppDbContext db,
        UserManager<User> users,
        IQueryable<CommunityApplication> applications,
        CancellationToken ct)
    {
        var rows = await applications
            .AsNoTracking()
            .Join(users.Users, a => a.UserId, u => u.Id, (a, u) => new { Application = a, User = u })
            .Select(x => new
            {
                x.Application,
                x.User,
                Profile = db.UserProfiles
                    .Where(p => p.Id == x.Application.UserId)
                    .Select(p => new { p.Data.FirstName, p.Data.FamilyName, p.Data.Specialisation, p.Data.Organisation, p.Data.City, p.Data.Country })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);
        return rows
            .Select(x => new ApplicationDto(
                x.Application.Id,
                x.Application.UserId,
                x.User.UserName!,
                x.Profile?.FirstName,
                x.Profile?.FamilyName,
                x.Profile?.Specialisation,
                x.Profile?.Organisation,
                x.Profile?.City,
                x.Profile?.Country,
                GrantApplicationHandler.ApplicantRefusal(x.User) is null,
                x.Application.Message,
                x.Application.AppliedOn,
                x.Application.Status))
            .OrderBy(a => a.AppliedOn)
            .ThenBy(a => a.Id)
            .ToList();
    }
}

// A signed-in user who is not a member asks to join a community that accepts registrations, accepting the current
// general and community terms (the versions the UI showed). Applying again while pending answers like the first time.
public sealed record ApplyToCommunity(Guid CommunityId, string? Message, int? GeneralTermsVersion, int? CommunityTermsVersion);

public static class ApplyToCommunityHandler
{
    public static async Task<Result<PendingApplicationDto, Error>> Handle(
        ApplyToCommunity command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IMailQueue mail,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var userId = actor.Value.UserId;
        var message = CommunityApplication.ValidMessage(command.Message);
        if (message.IsFailure)
        {
            return message.Error;
        }

        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == command.CommunityId, ct);
        if (community is null)
        {
            return CommunityErrors.NotFound(command.CommunityId);
        }

        if (!community.AcceptsRegistrations)
        {
            return CommunityErrors.RegistrationClosed;
        }

        var ownRole = await db.CommunityMemberships.Where(m => m.CommunityId == community.Id && m.UserId == userId).Select(m => (CommunityRole?)m.Role).FirstOrDefaultAsync(ct);
        if (ownRole == CommunityRole.Banned)
        {
            return CommunityErrors.UserBannedHere;
        }

        if (ownRole is not null)
        {
            return CommunityErrors.AlreadyMember;
        }

        var application = await db.CommunityApplications.SingleOrDefaultAsync(a => a.CommunityId == community.Id && a.UserId == userId, ct);
        if (application is { Status: ApplicationStatus.Pending })
        {
            return new PendingApplicationDto(community.Id, community.Name, community.Slug, application.AppliedOn);
        }

        var terms = await ApplicationTerms.CheckAsync(db, community.Id, command.GeneralTermsVersion, command.CommunityTermsVersion, ct);
        if (terms.IsFailure)
        {
            return terms.Error;
        }

        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new InvalidOperationException($"Account {userId} vanished after its authorization.");
        var now = clock.UtcNow;
        if (application is null)
        {
            application = CommunityApplication.Submit(
                Guid.CreateVersion7(now),
                community.Id,
                userId,
                message.Value,
                command.GeneralTermsVersion,
                command.CommunityTermsVersion,
                now);
            db.CommunityApplications.Add(application);
        }
        else
        {
            application.Reopen(message.Value, command.GeneralTermsVersion, command.CommunityTermsVersion, now);
        }

        await ApplicationTerms.RecordAsync(db, user, isNew: false, terms.Value, now, ct);
        await ApplicationAlerts.HandOnAsync(db, users, mail, settings, user, community, application, now, ct);
        return new PendingApplicationDto(community.Id, community.Name, community.Slug, now);
    }
}

// The admins' queue: the pending applications of one community (its admins, or a system admin).
public sealed record ListApplications(Guid CommunityId) : IQuery<Result<IReadOnlyList<ApplicationDto>, Error>>;

public static class ListApplicationsHandler
{
    public static async Task<Result<IReadOnlyList<ApplicationDto>, Error>> Handle(
        ListApplications query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageApplications, query.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await db.Communities.AnyAsync(c => c.Id == query.CommunityId, ct))
        {
            return CommunityErrors.NotFound(query.CommunityId);
        }

        // An applicant whose address is not confirmed yet is not listed (A6 fix 5): the address may be someone else's. Nor is one who has a membership row
        // (a banned user: the grant would be refused; a member after a lifted ban): derived, no status. Removing the row lists it again.
        var pending = db.CommunityApplications.Where(a =>
            a.CommunityId == query.CommunityId
            && a.Status == ApplicationStatus.Pending
            && users.Users.Any(u => u.Id == a.UserId && u.EmailConfirmed)
            && !db.CommunityMemberships.Any(m => m.CommunityId == a.CommunityId && m.UserId == a.UserId));
        return await ApplicationDto.LoadAsync(db, users, pending, ct);
    }
}

// Granting makes the applicant a Member and mails them. There is no reject (the maintainer). An applicant who cannot act (the
// authorizer's rule: banned, disabled, unconfirmed, locked, awaiting takeover) is refused; an applicant who is a member
// already only closes the application. Granting a granted application answers it again, unchanged.
public sealed record GrantApplication(Guid CommunityId, Guid ApplicationId);

public static class GrantApplicationHandler
{
    public static async Task<Result<ApplicationDto, Error>> Handle(
        GrantApplication command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IMailQueue mail,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageApplications, command.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == command.CommunityId, ct);
        if (community is null)
        {
            return CommunityErrors.NotFound(command.CommunityId);
        }

        var application = await db.CommunityApplications
            .SingleOrDefaultAsync(a => a.Id == command.ApplicationId && a.CommunityId == command.CommunityId, ct);
        if (application is null)
        {
            return ApplicationErrors.NotFound;
        }

        if (application.Status == ApplicationStatus.Pending)
        {
            var user = await users.FindByIdAsync(application.UserId.ToString());
            if (user is null)
            {
                return ApplicationErrors.NotFound;
            }

            if (ApplicantRefusal(user) is { } refusal)
            {
                return refusal;
            }

            var now = clock.UtcNow;
            if (await db.CommunityMemberships.AnyAsync(m => m.CommunityId == community.Id && m.UserId == user.Id && m.Role == CommunityRole.Banned, ct))
            {
                return CommunityErrors.UserBannedHere;
            }

            var isMember = await db.CommunityMemberships.AnyAsync(m => m.CommunityId == community.Id && m.UserId == user.Id, ct);
            if (!isMember && Memberships.CommunityScope.For(actor.Value, community.Id).Check(community.Id, null, CommunityRole.Member, user) is { } refused)
            {
                return refused;
            }

            if (!isMember)
            {
                db.CommunityMemberships.Add(CommunityMembership.Add(Guid.CreateVersion7(now), community.Id, user.Id, CommunityRole.Member, now));
                mail.EnqueueValidated(user.Email, new ApplicationGrantedMail(user.UserName!, community.Name, settings.CommunityLink(community.Slug)));
            }

            application.Grant(membershipCreated: !isMember, now);
            db.RaiseLive(LiveEvent.CountsReset(user.Id, now));
            AdminChanges.Membership(user);
            user.ApplicationWasGranted();
        }

        var dto = await ApplicationDto.LoadAsync(db, users, db.CommunityApplications.Where(a => a.Id == application.Id), ct);
        return dto.Single() with { Status = application.Status };
    }

    internal static Error? ApplicantRefusal(User user) => user.ActRefusal() switch
    {
        null => null,
        _ when user.Status == AccountStatus.Banned => ApplicationErrors.ApplicantBanned,
        _ when user.Status == AccountStatus.Disabled => ApplicationErrors.ApplicantDisabled,
        _ when !user.EmailConfirmed => ApplicationErrors.ApplicantUnconfirmed,
        _ => ApplicationErrors.ApplicantCannotAct,
    };
}

// What an admin's command that makes a user a member does to that user's pending application: it is closed, so /me and
// the queue do not show it any more. The audit names the command (Via), which created the membership.
internal static class PendingApplications
{
    public static async Task CloseAsync(IAppDbContext db, Guid communityId, Guid userId, string via, DateTimeOffset now, CancellationToken ct)
    {
        var pending = await db.CommunityApplications
            .SingleOrDefaultAsync(a => a.CommunityId == communityId && a.UserId == userId && a.Status == ApplicationStatus.Pending, ct);
        pending?.Grant(membershipCreated: true, now, via);
    }
}

public sealed record CurrentTerms(TermsVersion? General, TermsVersion? Community);

internal static class ApplicationTerms
{
    // The request must name exactly the current versions: null where there are no terms. Anything else is stale.
    public static async Task<Result<CurrentTerms, Error>> CheckAsync(
        IAppDbContext db,
        Guid? communityId,
        int? generalVersion,
        int? communityVersion,
        CancellationToken ct)
    {
        var general = await CurrentAsync(db, null, ct);

        // REG1: no community (open sign-up): there are no community terms, so none may be named.
        var community = communityId is { } id ? await CurrentAsync(db, id, ct) : null;
        return general?.Version == generalVersion && community?.Version == communityVersion
            ? new CurrentTerms(general, community)
            : TermsErrors.Outdated;
    }

    public static Task<TermsVersion?> CurrentAsync(IAppDbContext db, Guid? communityId, CancellationToken ct)
    {
        var scope = TermsVersion.ScopeKeyOf(communityId);
        return db.TermsVersions.AsNoTracking()
            .Where(t => t.ScopeKey == scope)
            .OrderByDescending(t => t.Version)
            .FirstOrDefaultAsync(ct);
    }

    // One record per user and version: a version accepted before (an earlier application) is not recorded again.
    public static async Task RecordAsync(IAppDbContext db, User user, bool isNew, CurrentTerms terms, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var version in new[] { terms.General, terms.Community }.OfType<TermsVersion>())
        {
            if (isNew || !await db.TermsAcceptances.AnyAsync(a => a.UserId == user.Id && a.TermsVersionId == version.Id, ct))
            {
                db.TermsAcceptances.Add(TermsAcceptance.Record(Guid.CreateVersion7(now), user.Id, version, now));
            }
        }

        if (terms.General is not null)
        {
            user.GeneralTermsWereAccepted();
        }
    }
}

// "New application to approve": a system alert, so only a notice and the link to the queue, never who applied or
// what they wrote (the maintainer's area 2). To the community's admins who can act; with none, to the system admins who can.
// At most one per community and hour (default), which keeps it to one per admin and community and hour. The cap is
// exact only because every caller runs under the community's turn in the account gate (apply, confirm-email).
internal static class ApplicationAlerts
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    // An application whose applicant has a confirmed address goes on: the "received" mail and the alert.
    public static async Task HandOnAsync(
        IAppDbContext db,
        UserManager<User> users,
        IMailQueue mail,
        AccountSettings settings,
        User applicant,
        Community community,
        CommunityApplication application,
        DateTimeOffset now,
        CancellationToken ct)
    {
        mail.EnqueueValidated(applicant.Email, new ApplicationReceivedMail(applicant.UserName!, community.Name));
        await QueueAsync(db, users, mail, settings, community, application, now, ct);
    }

    public static async Task HandOnPendingAsync(
        IAppDbContext db,
        UserManager<User> users,
        IMailQueue mail,
        AccountSettings settings,
        User applicant,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var pending = await db.CommunityApplications
            .Where(a => a.UserId == applicant.Id && a.Status == ApplicationStatus.Pending)
            .OrderBy(a => a.CommunityId)
            .ToListAsync(ct);
        foreach (var application in pending)
        {
            var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == application.CommunityId, ct);
            await HandOnAsync(db, users, mail, settings, applicant, community, application, now, ct);
        }
    }

    private static async Task QueueAsync(
        IAppDbContext db,
        UserManager<User> users,
        IMailQueue mail,
        AccountSettings settings,
        Community community,
        CommunityApplication application,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var since = now - Interval;
        if (await db.CommunityApplications.AnyAsync(a => a.CommunityId == community.Id && a.AdminsAlertedOn > since, ct))
        {
            return;
        }

        var link = settings.ApplicationQueueLink(community.Slug);

        // REG1: a community's contact address takes the notice instead of its admins. It was only checked for its format, so a refusal of the
        // queue is no bug here and must not undo the registration or the application: that mail is then not sent.
        if (community.ApplicationAlertAddress is { } contact)
        {
            _ = mail.Enqueue(contact, new NewApplicationAlertMail(link));
            application.AdminsAlerted(now);
            return;
        }

        var adminIds = await db.CommunityMemberships
            .Where(m => m.CommunityId == community.Id && m.Role == CommunityRole.Admin)
            .Select(m => m.UserId)
            .ToListAsync(ct);
        var recipients = (await users.Users.Where(u => adminIds.Contains(u.Id)).ToListAsync(ct)).Where(u => u.CanAct).ToList();
        if (recipients.Count == 0)
        {
            recipients = (await users.GetUsersInRoleAsync(Roles.Admin)).Where(u => u.CanAct).ToList();
        }

        if (recipients.Count == 0)
        {
            return;
        }

        foreach (var recipient in recipients.OrderBy(u => u.Id))
        {
            mail.EnqueueValidated(recipient.Email, new NewApplicationAlertMail(link));
        }

        application.AdminsAlerted(now);
    }
}

public sealed record ApplicationReceivedMail(string UserName, string CommunityName) : IMailModel
{
    public static string TemplateName => "ApplicationReceived";
}

public sealed record ApplicationGrantedMail(string UserName, string CommunityName, string Link) : IMailModel
{
    public static string TemplateName => "ApplicationGranted";
}

// Content-free by design: the link is the only input.
public sealed record NewApplicationAlertMail(string Link) : IMailModel
{
    public static string TemplateName => "NewApplicationAlert";
}
