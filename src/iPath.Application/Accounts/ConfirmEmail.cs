using iPath.Application.Abstractions;
using iPath.Application.Communities;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Accounts;

public sealed record ConfirmEmail(Guid UserId, string? Token);

public static class ConfirmEmailHandler
{
    // A banned account gets the same answer as an unknown one. The first confirmation hands a pending application (from
    // the registration) on: the "received" mail to the applicant and the admin alert; an account that thereby waits for an administrator (no
    // community, no application) raises the "new registration" alert instead. Confirming again sends nothing.
    public static async Task<Result<Unit, Error>> Handle(
        ConfirmEmail command,
        UserManager<User> users,
        IProvenAccount provenAccount,
        IAppDbContext db,
        IMailQueue mail,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(command.Token))
        {
            return AccountErrors.InvalidToken;
        }

        var user = await users.FindByIdAsync(command.UserId.ToString());
        if (user is null || user.Status == AccountStatus.Banned)
        {
            return AccountErrors.InvalidToken;
        }

        var valid = await users.VerifyUserTokenAsync(
            user,
            users.Options.Tokens.EmailConfirmationTokenProvider,
            UserManager<User>.ConfirmEmailTokenPurpose,
            command.Token);
        if (!valid)
        {
            return AccountErrors.InvalidToken;
        }

        provenAccount.Prove(user.Id);
        var firstConfirmation = !user.EmailConfirmed;
        user.ConfirmEmail(clock.UtcNow);
        (await users.UpdateAsync(user)).ThrowIfFailed("Confirming the email");
        if (firstConfirmation)
        {
            await ApplicationAlerts.HandOnPendingAsync(db, users, mail, settings, user, clock.UtcNow, ct);

            // REG1: a sign-up without a community (or one an admin has not placed yet) is now waiting for an administrator.
            await PendingRegistrationAlerts.HandOnAsync(db, users, mail, settings, user, clock.UtcNow, ct);
        }

        return Unit.Value;
    }
}

// The communities whose pending applications a confirmation of this account hands on, so the confirm endpoint can take
// their turns (the alert's hourly cap is decided under the community's turn). Empty for an unknown account.
public sealed record GetPendingApplicationCommunities(Guid UserId) : IQuery<Result<IReadOnlyList<Guid>, Error>>;

public static class GetPendingApplicationCommunitiesHandler
{
    public static async Task<Result<IReadOnlyList<Guid>, Error>> Handle(GetPendingApplicationCommunities query, IAppDbContext db, CancellationToken ct) =>
        await db.CommunityApplications
            .Where(a => a.UserId == query.UserId && a.Status == ApplicationStatus.Pending)
            .Select(a => a.CommunityId)
            .OrderBy(id => id)
            .ToListAsync(ct);
}

public sealed record ResendConfirmation(string? Email);

public static class ResendConfirmationHandler
{
    // The same answer whether or not the address belongs to an account that still needs confirming.
    public static async Task<Result<Unit, Error>> Handle(
        ResendConfirmation command,
        UserManager<User> users,
        IMailQueue mail,
        IAppDbContext db,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var email = AccountRules.ValidEmail(command.Email);
        if (email.IsFailure)
        {
            return email.Error;
        }

        var user = await users.FindByEmailAsync(email.Value);
        if (user is null
            || user.EmailConfirmed
            || user.Status != AccountStatus.Active
            || !await AccountMailLimit.AllowsAsync(db, user.Email!, clock.UtcNow, ct))
        {
            return Unit.Value;
        }

        var token = await users.GenerateEmailConfirmationTokenAsync(user);

        // An address the mail queue refuses (possible for an imported account) gets no mail; the answer stays the same.
        _ = mail.Enqueue(user.Email, new ConfirmAddressMail(user.UserName!, settings.ConfirmEmailLink(user.Id, token)));
        return Unit.Value;
    }
}
