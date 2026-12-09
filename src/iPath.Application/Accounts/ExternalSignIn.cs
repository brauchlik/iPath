using iPath.Application.Abstractions;
using iPath.Application.Communities;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// What the external provider said about the person. ProviderDisplayName is how the person knows the provider (the
// configured name of the generic one), for the mail only. EmailVerified is the provider's own claim that it checked the
// address; without it, the address is never used to find or create an account.
public sealed record ExternalIdentity(
    string Provider,
    string ProviderKey,
    string? Email,
    bool EmailVerified,
    string? GivenName,
    string? Surname,
    string? ProviderDisplayName = null);

public sealed record ExternalSignIn(ExternalIdentity Identity);

// UserId: sign this account in. Null: no account has this login or address yet; the person chooses a user name first
// (CompleteExternalRegistration), and nothing is created before that.
// SIGNIN1: Refusal is an account that exists and may not sign in (banned, disabled, not confirmed, locked by an admin); RefusedUserId is that account, for the
// event log only. It is an outcome, not a failed Result, so the endpoint can write the entry (a failed Result discards what its use case changed).
public sealed record ExternalSignInOutcome(Guid? UserId, Error? Refusal = null, Guid? RefusedUserId = null)
{
    public static ExternalSignInOutcome Refused(User user, Error refusal) => new(null, refusal, user.Id);
}

public static class ExternalSignInHandler
{
    public static async Task<Result<ExternalSignInOutcome, Error>> Handle(
        ExternalSignIn command,
        UserManager<User> users,
        IAppDbContext db,
        IMailQueue mail,
        AccountSettings settings,
        IProvenAccount provenAccount,
        IOperationClock clock,
        CancellationToken ct)
    {
        var identity = command.Identity;
        if (identity.Provider == LoginProviders.Legacy)
        {
            return AccountErrors.ExternalLoginMissing;
        }

        var linked = await users.FindByLoginAsync(identity.Provider, identity.ProviderKey);
        if (linked is not null)
        {
            return (linked.SignInRefusal() ?? AdminLock(linked)) is { } refusal ? ExternalSignInOutcome.Refused(linked, refusal) : new ExternalSignInOutcome(linked.Id);
        }

        if (!identity.EmailVerified || !EmailAddress.IsValid(identity.Email))
        {
            return AccountErrors.EmailNotVerified;
        }

        var user = await users.FindByEmailAsync(identity.Email);
        if (user is null)
        {
            // GOOG2: a new person follows the Open sign-up rule of the normal registration, at the earliest point: when it is closed
            // there is no pending sign-in and no "Complete your account" page. A known account (above and below) is not asked.
            var open = await RegistrationCommunity.ResolveAsync(db, null, ct);
            return open.IsFailure ? open.Error : new ExternalSignInOutcome(UserId: null);
        }

        if (user.Status != AccountStatus.Active)
        {
            return ExternalSignInOutcome.Refused(user, user.SignInRefusal()!);
        }

        if (AdminLock(user) is { } locked)
        {
            return ExternalSignInOutcome.Refused(user, locked);
        }

        provenAccount.Prove(user.Id);
        (await users.AddLoginAsync(user, new UserLoginInfo(identity.Provider, identity.ProviderKey, identity.Provider)))
            .ThrowIfFailed("Linking the external login");

        // Someone registered this address without ever proving it, and the provider has just proven who owns it. The
        // unproven password goes, so whoever typed it cannot use the owner's account; the owner can set one by reset.
        if (!user.EmailConfirmed && user.PasswordHash is not null)
        {
            (await users.RemovePasswordAsync(user)).ThrowIfFailed("Removing the unconfirmed password");
        }

        var firstConfirmation = !user.EmailConfirmed;
        user.ConfirmEmail(clock.UtcNow);
        user.LoginWasLinked(identity.Provider, clock.UtcNow);
        user.TakeOver(identity.Provider, clock.UtcNow);
        mail.EnqueueValidated(user.Email, new LoginLinkedMail(user.UserName!, identity.ProviderDisplayName ?? identity.Provider));

        // REG1: the provider has just confirmed the address of an account that may belong to no community (a sign-up without one).
        if (firstConfirmation)
        {
            await PendingRegistrationAlerts.HandOnAsync(db, users, mail, settings, user, clock.UtcNow, ct);
        }

        return new ExternalSignInOutcome(user.Id);
    }

    // An admin's lock holds against Google too; Identity's own lockout (wrong passwords) does not: Google proves the owner.
    private static Error? AdminLock(User user) => user.IsLockedByAdmin ? AccountErrors.LockedByAdmin : null;
}

// The second step for a person new to iPath: the account is created from the provider's verified address, with the
// user name they chose. The names are the page's (prefilled from the provider, editable): an empty one is none and is refused like in
// the normal registration, it is not filled back in from the provider.
//
// GOOG3: where the normal registration files an application to the default community, so does this: the person names the terms versions
// the page showed (the general ones and the default community's, exactly as in RegisterAccount; the community has no link here, only the
// default one counts). With no usable default community (the switch "Open sign-up" is on) the account is made without an application and the
// versions are not asked.
public sealed record CompleteExternalRegistration(
    ExternalIdentity Identity,
    string? UserName,
    string? FirstName,
    string? FamilyName,
    int? GeneralTermsVersion = null,
    int? CommunityTermsVersion = null);

public static class CompleteExternalRegistrationHandler
{
    public static async Task<Result<Guid, Error>> Handle(
        CompleteExternalRegistration command,
        UserManager<User> users,
        IAppDbContext db,
        IMailQueue mail,
        AccountSettings settings,
        IProvenAccount provenAccount,
        IOperationClock clock,
        CancellationToken ct)
    {
        var identity = command.Identity;
        if (!identity.EmailVerified || !EmailAddress.IsValid(identity.Email))
        {
            return AccountErrors.EmailNotVerified;
        }

        // Both mean the first step would now link or sign in instead (a second tab, a race): start over there.
        if (await users.FindByLoginAsync(identity.Provider, identity.ProviderKey) is not null
            || await users.FindByEmailAsync(identity.Email) is not null)
        {
            return AccountErrors.EmailTaken;
        }

        // GOOG2: a pending sign-in from before the switch was turned off must not still create an account.
        var open = await RegistrationCommunity.ResolveAsync(db, null, ct);
        if (open.IsFailure)
        {
            return open.Error;
        }

        // GOOG3: a usable default community takes the application, with the terms the page showed (as RegisterAccount checks them).
        var target = open.Value;
        var terms = target is null ? null : await ApplicationTerms.CheckAsync(db, target.Id, command.GeneralTermsVersion, command.CommunityTermsVersion, ct);
        if (terms is { IsFailure: true })
        {
            return terms.Error;
        }

        var email = AccountRules.ValidEmail(identity.Email);
        if (email.IsFailure)
        {
            return email.Error;
        }

        var userName = AccountRules.ValidUserName(command.UserName);
        if (userName.IsFailure)
        {
            return userName.Error;
        }

        if (await EmailRules.IsAnotherAccountsUserNameAsync(users, email.Value))
        {
            return AccountErrors.EmailIsUserName;
        }

        var id = Guid.CreateVersion7(clock.UtcNow);
        var profile = UserProfile.Create(id, command.FirstName, command.FamilyName);
        if (profile.IsFailure)
        {
            return profile.Error;
        }

        provenAccount.Prove(id);
        var user = User.Register(id, userName.Value, email.Value, identity.Provider, emailVerified: true, clock.UtcNow);
        var created = await users.CreateAsync(user);
        if (!created.Succeeded)
        {
            return IdentityErrors.ToError(created);
        }

        (await users.AddLoginAsync(user, new UserLoginInfo(identity.Provider, identity.ProviderKey, identity.Provider)))
            .ThrowIfFailed("Adding the external login");
        (await users.AddToRoleAsync(user, Roles.User)).ThrowIfFailed("Adding the User role");
        db.UserProfiles.Add(profile.Value);

        var now = clock.UtcNow;
        if (target is null)
        {
            // REG1: this account has no community and no application, and its address is proven: it waits for an administrator.
            await PendingRegistrationAlerts.HandOnAsync(db, users, mail, settings, user, now, ct);
            return id;
        }

        // GOOG3: the application, and the terms recorded as for the normal registration. The provider has already proven the address, so the
        // application goes on at once (the "received" mail and the alert to the community's admins or contact, with their hourly cap). It
        // is an application now, so the account is no pending registration and the system admins get no alert of their own.
        var application = CommunityApplication.Submit(
            Guid.CreateVersion7(now),
            target.Id,
            id,
            null,
            command.GeneralTermsVersion,
            command.CommunityTermsVersion,
            now);
        db.CommunityApplications.Add(application);
        await ApplicationTerms.RecordAsync(db, user, isNew: true, terms!.Value, now, ct);
        await ApplicationAlerts.HandOnAsync(db, users, mail, settings, user, target, application, now, ct);
        return id;
    }
}
