using System.Security.Cryptography;
using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Memberships;
using iPath.Application.Live;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

// One of an account's memberships, as /me and the admin's account view show it.
public sealed record MembershipDto(Guid CommunityId, string Name, string Slug, CommunityRole Role)
{
    public static Task<List<MembershipDto>> OfAsync(IAppDbContext db, Guid userId, CancellationToken ct) =>
        db.CommunityMemberships
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.Role != CommunityRole.Banned)
            .Join(db.Communities, m => m.CommunityId, c => c.Id, (m, c) => new { c.Id, c.Name, c.Slug, m.Role })
            .OrderBy(x => x.Slug)
            .Select(x => new MembershipDto(x.Id, x.Name, x.Slug, x.Role))
            .ToListAsync(ct);
}

// No email: the member list is for the community's admins, who see who is in, not how to reach them.
public sealed record MemberDto(Guid UserId, string UserName, string? FirstName, string? FamilyName, CommunityRole Role);

public sealed record ListMembers(Guid CommunityId) : IQuery<Result<IReadOnlyList<MemberDto>, Error>>;

public static class ListMembersHandler
{
    public static async Task<Result<IReadOnlyList<MemberDto>, Error>> Handle(
        ListMembers query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMembers, query.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await db.Communities.AnyAsync(c => c.Id == query.CommunityId, ct))
        {
            return CommunityErrors.NotFound(query.CommunityId);
        }

        var members = await db.CommunityMemberships
            .AsNoTracking()
            .Where(m => m.CommunityId == query.CommunityId)
            .Join(users.Users, m => m.UserId, u => u.Id, (m, u) => new { m.Role, u.Id, u.UserName })
            .Select(x => new
            {
                x.Id,
                x.UserName,
                x.Role,
                Profile = db.UserProfiles.Where(p => p.Id == x.Id).Select(p => new { p.Data.FirstName, p.Data.FamilyName }).FirstOrDefault(),
            })
            .ToListAsync(ct);
        return members
            .Select(m => new MemberDto(m.Id, m.UserName!, m.Profile?.FirstName, m.Profile?.FamilyName, m.Role))
            .OrderBy(m => m.UserName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

// Always as a plain Member (appointing admins is the system admin's: SetMemberRole); a role in the request is not read.
// The user is named by id or by email address (any case), exactly one of them.
public sealed record AddMember(Guid CommunityId, Guid? UserId, string? Email);

// An address no account has is an outcome, not a failure Result: the lookup is audited (decision Q1: adding by email
// tells a community admin whether an address has an account), and that entry must be committed with the refusal.
public sealed record AddMemberOutcome(MemberDto? Member, Error? Refusal);

public static class AddMemberHandler
{
    public static async Task<Result<AddMemberOutcome, Error>> Handle(
        AddMember command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMembers, command.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if ((command.UserId is null) == string.IsNullOrWhiteSpace(command.Email))
        {
            return CommunityErrors.MemberRequired;
        }

        var community = await db.Communities.SingleOrDefaultAsync(c => c.Id == command.CommunityId, ct);
        if (community is null)
        {
            return CommunityErrors.NotFound(command.CommunityId);
        }

        var email = command.Email?.Trim().Normalize(NormalizationForm.FormC);
        var user = command.UserId is { } id ? await users.FindByIdAsync(id.ToString()) : await users.FindByEmailAsync(email!);
        if (user is null && email is not null)
        {
            community.MemberLookupFailed(AddressHash(email), clock.UtcNow);
            return new AddMemberOutcome(null, AccountErrors.NotFound);
        }

        if (user is null)
        {
            return AccountErrors.NotFound;
        }

        var existing = await db.CommunityMemberships.Where(m => m.CommunityId == command.CommunityId && m.UserId == user.Id).Select(m => (CommunityRole?)m.Role).FirstOrDefaultAsync(ct);
        if (existing == CommunityRole.Banned)
        {
            return CommunityErrors.UserBannedHere;
        }

        if (existing is not null)
        {
            return CommunityErrors.AlreadyMember;
        }

        if (CommunityScope.For(actor.Value, command.CommunityId).Check(command.CommunityId, null, CommunityRole.Member, user) is { } refused)
        {
            return refused;
        }

        var membership = CommunityMembership.Add(Guid.CreateVersion7(clock.UtcNow), command.CommunityId, user.Id, CommunityRole.Member, clock.UtcNow);
        db.CommunityMemberships.Add(membership);
        db.RaiseLive(LiveEvent.CountsReset(user.Id, clock.UtcNow));
        await PendingApplications.CloseAsync(db, command.CommunityId, user.Id, ApplicationGrantVia.AddMember, clock.UtcNow, ct);
        AdminChanges.Membership(user);
        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == user.Id, ct);
        return new AddMemberOutcome(new MemberDto(user.Id, user.UserName!, profile?.FirstName, profile?.FamilyName, membership.Role), null);
    }

    private static string AddressHash(string email) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(email.ToUpperInvariant())));
}

// A community admin removes members; removing a community admin is the system admin's right (21 §5).
public sealed record RemoveMember(Guid CommunityId, Guid UserId);

public static class RemoveMemberHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RemoveMember command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMembers, command.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var membership = await db.CommunityMemberships
            .SingleOrDefaultAsync(m => m.CommunityId == command.CommunityId && m.UserId == command.UserId, ct);
        if (membership is null)
        {
            return CommunityErrors.MembershipNotFound;
        }

        if (CommunityScope.For(actor.Value, command.CommunityId).CanSet(command.CommunityId, membership.Role, null) is { } refused)
        {
            return refused;
        }

        membership.Remove(clock.UtcNow);
        db.CommunityMemberships.Remove(membership);
        db.RaiseLive(LiveEvent.CountsReset(command.UserId, clock.UtcNow));
        if (await users.FindByIdAsync(command.UserId.ToString()) is { } removed)
        {
            AdminChanges.Membership(removed);
        }
        return Unit.Value;
    }
}

// System admin only: appoint a community admin (Admin) or remove one (Member; the user stays a member). A user who is
// not a member yet becomes one.
public sealed record SetMemberRole(Guid CommunityId, Guid UserId, string? Role);

public static class SetMemberRoleHandler
{
    public static async Task<Result<MemberDto, Error>> Handle(
        SetMemberRole command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageCommunityAdmins, command.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!Enum.TryParse<CommunityRole>(command.Role, ignoreCase: true, out var role) || !Enum.IsDefined(role)
            || command.Role!.Any(char.IsDigit))
        {
            return CommunityErrors.UnknownRole;
        }

        if (!await db.Communities.AnyAsync(c => c.Id == command.CommunityId, ct))
        {
            return CommunityErrors.NotFound(command.CommunityId);
        }

        var user = await users.FindByIdAsync(command.UserId.ToString());
        if (user is null)
        {
            return AccountErrors.NotFound;
        }

        if (CommunityMembership.Check(role, null) is { } invalid)
        {
            return invalid;
        }

        var membership = await db.CommunityMemberships
            .SingleOrDefaultAsync(m => m.CommunityId == command.CommunityId && m.UserId == user.Id, ct);
        if (CommunityScope.For(actor.Value, command.CommunityId).Check(command.CommunityId, membership?.Role, role, user) is { } refused)
        {
            return refused;
        }

        // A non-member joins as a member first, so an appointment is always audited as one.
        if (membership is null)
        {
            membership = CommunityMembership.Add(Guid.CreateVersion7(clock.UtcNow), command.CommunityId, user.Id, CommunityRole.Member, clock.UtcNow);
            db.CommunityMemberships.Add(membership);
            await PendingApplications.CloseAsync(db, command.CommunityId, user.Id, ApplicationGrantVia.SetRole, clock.UtcNow, ct);
        }

        membership.ChangeRole(role, null, clock.UtcNow);
        db.RaiseLive(LiveEvent.CountsReset(user.Id, clock.UtcNow));

        AdminChanges.Membership(user);
        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == user.Id, ct);
        return new MemberDto(user.Id, user.UserName!, profile?.FirstName, profile?.FamilyName, membership.Role);
    }
}
