using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Communities;
using iPath.Application.Notifications;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Accounts;

// Complete is a nag for the UI; nothing is ever blocked by it. Missing lists the required fields (system setting)
// that are empty.
public sealed record ProfileCompleteness(bool Complete, IReadOnlyList<string> Missing)
{
    public static ProfileCompleteness Of(UserProfile profile, AccountSettings settings)
    {
        var missing = profile.MissingFields(settings.RequiredProfileFields).Select(f => f.ToString()).ToList();
        return new ProfileCompleteness(missing.Count == 0, missing);
    }
}

public sealed record ProfileDto(
    string? FirstName,
    string? FamilyName,
    string? Initials,
    string? Specialisation,
    string? Organisation,
    string? Phone,
    string? Street,
    string? PostalCode,
    string? City,
    string? Country,
    string? Title,
    bool IsConsultant,
    ProfileCompleteness Completeness,
    bool AllowInAppMessages = true,
    string Version = "0",
    string? Language = null)
{
    public static ProfileDto From(UserProfile profile, AccountSettings settings) => new(
        profile.FirstName,
        profile.FamilyName,
        profile.Initials,
        profile.Specialisation,
        profile.Organisation,
        profile.Phone,
        profile.Street,
        profile.PostalCode,
        profile.City,
        profile.Country,
        profile.Title,
        profile.IsConsultant,
        ProfileCompleteness.Of(profile, settings),
        !profile.InAppMessagesBlocked,
        profile.Version,
        profile.MailLanguage);
}

public sealed record GetMyProfile : IQuery<Result<ProfileDto, Error>>;

public static class GetMyProfileHandler
{
    public static async Task<Result<ProfileDto, Error>> Handle(
        GetMyProfile query,
        IAuthorizer authorizer,
        IAppDbContext db,
        AccountSettings settings,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var id = actor.Value.UserId;

        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        return ProfileDto.From(profile ?? UserProfile.Empty(id), settings);
    }
}

// The profile only: user name and email are account data, which only an admin changes (A5). The request has no such
// fields, so whatever a client sends for them is ignored.
public sealed record UpdateMyProfile(
    string? FirstName,
    string? FamilyName,
    string? Initials,
    string? Specialisation,
    string? Organisation,
    string? Phone,
    string? Street,
    string? PostalCode,
    string? City,
    string? Country,
    string? Title = null,
    bool? IsConsultant = null,
    bool? AllowInAppMessages = null,
    string? Version = null,
    string? Language = null)
{
    // N1a, H1: null (left out by the client) keeps the stored preference and the stored Consultant flag.
    public bool? InAppMessagesBlocked => AllowInAppMessages is { } allow ? !allow : null;
}

// UIMOB2: the account language, one setting for the UI and the mails that exist in more than English. It is stored as the profile's
// MailLanguage (NOTIF2; no new field, existing rows keep working). null in the request keeps it, "" clears it (no language: the browser's choice, English mails), en, de or fr is stored.
internal static class AccountLanguage
{
    public static readonly Error Invalid = Error.Validation("Profile.LanguageInvalid", "language", "The language must be en, de or fr.");

    // The choice is checked before anything of the profile changes.
    public static Result<(bool Touched, string? Language), Error> Check(string? requested) => MailLanguageChoice.Check(requested, Invalid);

    public static void Apply(UserProfile profile, (bool Touched, string? Language) choice)
    {
        if (choice.Touched && profile.MailLanguage != choice.Language)
        {
            profile.SetMailLanguage(choice.Language);
        }
    }
}

public static class UpdateMyProfileHandler
{
    public static async Task<Result<ProfileDto, Error>> Handle(
        UpdateMyProfile command,
        IAuthorizer authorizer,
        IAppDbContext db,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var id = actor.Value.UserId;

        var language = AccountLanguage.Check(command.Language);
        if (language.IsFailure)
        {
            return language.Error;
        }

        var profile = await db.UserProfiles.SingleOrDefaultAsync(p => p.Id == id, ct);
        var isNew = profile is null;
        profile ??= UserProfile.Empty(id);
        var stale = StaleVersion(command.Version, profile);
        if (stale is not null)
        {
            return stale;
        }

        var before = profile.Data;
        var updated = profile.Update(new ProfileValues(
            command.FirstName,
            command.FamilyName,
            command.Initials,
            command.Specialisation,
            command.Organisation,
            command.Phone,
            command.Street,
            command.PostalCode,
            command.City,
            command.Country,
            command.Title,
            command.IsConsultant,
            InAppMessagesBlocked: command.InAppMessagesBlocked));
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        AccountLanguage.Apply(profile, language.Value);

        if (isNew)
        {
            db.UserProfiles.Add(profile);
        }

        return Saved(profile, settings, isNew || profile.Data != before, clock);
    }

    // X12 (rules V4, V5): the client's token must be the stored one; "0" while the person has no profile row.
    internal static Error? StaleVersion(string? version, UserProfile profile) =>
        string.IsNullOrWhiteSpace(version) ? ConcurrencyErrors.VersionRequired : version != profile.Version ? ConcurrencyErrors.Stale : null;

    // The response carries the token the save will give: the audit stamp of this operation, or the old one when nothing changed.
    internal static ProfileDto Saved(UserProfile profile, AccountSettings settings, bool changed, IOperationClock clock) =>
        ProfileDto.From(profile, settings) with { Version = changed ? VersionToken.Of(clock.UtcNow) : profile.Version };
}

// The full profile of ONE person: the person themself and a system admin only (address and phone are not for anyone else; the
// shared-group business card is PersonCardDto). Everyone else gets the same 404 as for an unknown id.
public sealed record GetUserProfile(Guid UserId) : IQuery<Result<ProfileDto, Error>>;

public sealed record UpdateUserProfile(Guid UserId, UpdateMyProfile Values);

public static class UserProfileAccess
{
    public static async Task<Result<Actor, Error>> AuthorizeAsync(Guid userId, IAuthorizer authorizer, UserManager<User> users, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (actor.Value.UserId != userId && !actor.Value.IsSystemAdmin)
        {
            return PersonErrors.NotFound;
        }

        return await users.FindByIdAsync(userId.ToString()) is null ? PersonErrors.NotFound : actor;
    }
}

public static class GetUserProfileHandler
{
    public static async Task<Result<ProfileDto, Error>> Handle(
        GetUserProfile query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        AccountSettings settings,
        CancellationToken ct)
    {
        var allowed = await UserProfileAccess.AuthorizeAsync(query.UserId, authorizer, users, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == query.UserId, ct);
        return ProfileDto.From(profile ?? UserProfile.Empty(query.UserId), settings);
    }
}

public static class UpdateUserProfileHandler
{
    public static async Task<Result<ProfileDto, Error>> Handle(
        UpdateUserProfile command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var allowed = await UserProfileAccess.AuthorizeAsync(command.UserId, authorizer, users, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var v = command.Values;
        // UIMOB2: only the owner sets the account language; an admin's edit of another person leaves it as stored (whatever the request carries).
        var isOwner = allowed.Value.UserId == command.UserId;
        var language = AccountLanguage.Check(isOwner ? v.Language : null);
        if (language.IsFailure)
        {
            return language.Error;
        }

        var profile = await db.UserProfiles.SingleOrDefaultAsync(p => p.Id == command.UserId, ct);
        var isNew = profile is null;
        profile ??= UserProfile.Empty(command.UserId);
        var stale = UpdateMyProfileHandler.StaleVersion(v.Version, profile);
        if (stale is not null)
        {
            return stale;
        }

        var before = profile.Data;
        var updated = profile.Update(new ProfileValues(
            v.FirstName, v.FamilyName, v.Initials, v.Specialisation, v.Organisation, v.Phone, v.Street, v.PostalCode, v.City, v.Country,
            v.Title, v.IsConsultant, InAppMessagesBlocked: v.InAppMessagesBlocked));
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        AccountLanguage.Apply(profile, language.Value);

        if (allowed.Value.UserId != command.UserId)
        {
            AdminChanges.Profile((await users.FindByIdAsync(command.UserId.ToString()))!, changed: profile.Data != before);
        }

        if (isNew)
        {
            db.UserProfiles.Add(profile);
        }

        return UpdateMyProfileHandler.Saved(profile, settings, isNew || profile.Data != before, clock);
    }
}

public sealed record AccountSection(
    Guid Id,
    string UserName,
    string Email,
    IReadOnlyList<string> Roles,
    bool HasPassword,
    IReadOnlyList<string> ExternalLogins,
    bool TermsRequired);

// Everything the UI needs after login, in sections; a missing section is reported empty, never as an error. "Waiting for
// approval" is no account state: it is a pending application and no membership of that community. TermsRequired: the
// terms gate holds this account back until it accepts the current general terms.
public sealed record MyAccountDto(
    AccountSection Account,
    ProfileDto Profile,
    IReadOnlyList<MembershipDto> Memberships,
    IReadOnlyList<PendingApplicationDto> PendingApplications);

public sealed record GetMyAccount : IQuery<Result<MyAccountDto, Error>>;

public static class GetMyAccountHandler
{
    public static async Task<Result<MyAccountDto, Error>> Handle(
        GetMyAccount query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        AccountSettings settings,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        if (user is null)
        {
            return AccountErrors.NotSignedIn;
        }

        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == user.Id, ct);
        var roles = (await users.GetRolesAsync(user)).Order(StringComparer.Ordinal).ToList();
        // The legacy reference is not a way to sign in, so it is not listed as one.
        var logins = (await users.GetLoginsAsync(user))
            .Select(l => l.LoginProvider)
            .Where(p => p != LoginProviders.Legacy)
            .Order(StringComparer.Ordinal)
            .ToList();
        var termsRequired = await TermsGate.RefusalAsync(user, db, ct) is not null;
        var account = new AccountSection(user.Id, user.UserName!, user.Email!, roles, user.PasswordHash is not null, logins, termsRequired);
        var memberships = await MembershipDto.OfAsync(db, user.Id, ct);
        var pending = await PendingApplicationDto.OfAsync(db, user.Id, ct);
        return new MyAccountDto(account, ProfileDto.From(profile ?? UserProfile.Empty(user.Id), settings), memberships, pending);
    }
}
