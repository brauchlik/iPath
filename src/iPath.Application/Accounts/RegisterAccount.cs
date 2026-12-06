using iPath.Application.Abstractions;
using iPath.Application.Communities;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// Self-registration is an account plus an application (A6; REG1: only the account, when there is no community and the system's
// "Open sign-up" switch is on): the account, its profile and the confirm-address mail as in
// A3, and in the same transaction a pending application to the community (Community: its slug; null means the default
// community of the front page) with the accepted terms. The terms versions are the ones the UI showed. The "received"
// mail and the admin alert wait for the confirmed address (ConfirmEmail): the address may be someone else's.
public sealed record RegisterAccount(
    string? Email,
    string? Password,
    string? UserName,
    string? FirstName,
    string? FamilyName,
    string? Community = null,
    string? Message = null,
    int? GeneralTermsVersion = null,
    int? CommunityTermsVersion = null);

public static class RegisterAccountHandler
{
    // A registered address gets the same answer as a new one, after the same checks; its owner is told by mail instead
    // (within the per-address mail limit; a banned owner gets nothing), and no application is made. User names are
    // public, so a taken one is said. The community and the terms are checked before the address, so they answer the
    // same for both.
    public static async Task<Result<Unit, Error>> Handle(
        RegisterAccount command,
        UserManager<User> users,
        IAppDbContext db,
        IMailQueue mail,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var email = AccountRules.ValidEmail(command.Email);
        if (email.IsFailure)
        {
            return email.Error;
        }

        var userName = AccountRules.ValidUserName(command.UserName);
        if (userName.IsFailure)
        {
            return userName.Error;
        }

        if (string.IsNullOrEmpty(command.Password))
        {
            return AccountErrors.PasswordRequired;
        }

        var message = CommunityApplication.ValidMessage(command.Message);
        if (message.IsFailure)
        {
            return message.Error;
        }

        var id = Guid.CreateVersion7(clock.UtcNow);
        var profile = UserProfile.Create(id, command.FirstName, command.FamilyName);
        if (profile.IsFailure)
        {
            return profile.Error;
        }

        var user = User.Register(id, userName.Value, email.Value, RegistrationMethods.EmailAndPassword, emailVerified: false, clock.UtcNow);
        var passwordRules = await PasswordRules.BrokenAsync(users, user, command.Password);
        if (passwordRules.Count > 0)
        {
            return AccountErrors.WeakPassword(passwordRules);
        }

        if (await users.FindByNameAsync(userName.Value) is not null)
        {
            return AccountErrors.UserNameTaken;
        }

        if (await EmailRules.IsAnotherAccountsUserNameAsync(users, email.Value))
        {
            return AccountErrors.EmailIsUserName;
        }

        var community = await RegistrationCommunity.ResolveAsync(db, command.Community, ct);
        if (community.IsFailure)
        {
            return community.Error;
        }

        var terms = await ApplicationTerms.CheckAsync(db, community.Value?.Id, command.GeneralTermsVersion, command.CommunityTermsVersion, ct);
        if (terms.IsFailure)
        {
            return terms.Error;
        }

        if (await users.FindByEmailAsync(email.Value) is { } owner)
        {
            // A new account's password is hashed; this answer takes as long.
            _ = users.PasswordHasher.HashPassword(user, command.Password);
            if (owner.Status != AccountStatus.Banned && await AccountMailLimit.AllowsAsync(db, owner.Email!, clock.UtcNow, ct))
            {
                mail.EnqueueValidated(owner.Email, new RegistrationAttemptMail(owner.UserName!));
            }

            return Unit.Value;
        }

        var created = await users.CreateAsync(user, command.Password);
        if (!created.Succeeded)
        {
            return IdentityErrors.ToError(created);
        }

        (await users.AddToRoleAsync(user, Roles.User)).ThrowIfFailed("Adding the User role");
        db.UserProfiles.Add(profile.Value);
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        mail.EnqueueValidated(email.Value, new ConfirmAddressMail(userName.Value, settings.ConfirmEmailLink(id, token)));

        var now = clock.UtcNow;

        // REG1: no community (open sign-up): the account stays without an application; the admins add it to a community. It
        // turns up as a pending registration once its address is confirmed (ConfirmEmail).
        if (community.Value is { } target)
        {
            var application = CommunityApplication.Submit(
                Guid.CreateVersion7(now),
                target.Id,
                id,
                message.Value,
                command.GeneralTermsVersion,
                command.CommunityTermsVersion,
                now);
            db.CommunityApplications.Add(application);
        }

        await ApplicationTerms.RecordAsync(db, user, isNew: true, terms.Value, now, ct);
        return Unit.Value;
    }
}
