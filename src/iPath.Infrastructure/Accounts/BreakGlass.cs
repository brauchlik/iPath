using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using iPath.Application.UploadLinks;
using iPath.Domain.UploadLinks;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.ApiTokens;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Accounts;

public enum BreakGlassOutcome
{
    Done,
    NothingToDo,
    UnknownAccount,
    WeakPassword,
    ConcurrentChange,
}

// Broken: the password rules a refused password breaks (WeakPassword only).
public sealed record BreakGlassResult(BreakGlassOutcome Outcome, IReadOnlyList<string> Broken)
{
    public static BreakGlassResult Of(BreakGlassOutcome outcome) => new(outcome, []);
}

// D1: the break-glass commands of the host (admin unlock / unban / reset-password) for an operator with shell access on
// the server: the same configuration and database, no network endpoint, shell access is the authorization. Like
// RoleBootstrap, maintenance code: no request, no signed-in actor; every change is the system's in the audit, naming
// the CLI and the operator. The account is found by email first, then user name (LoginIdentifier).
public sealed class BreakGlass(
    AppDbContext db,
    UserManager<User> users,
    IMailQueue mail,
    IOperationClock clock,
    ILogger<BreakGlass> logger)
{
    public const string Via = "CLI";
    private const int Attempts = 3;

    // Lifts the account's lockout (Identity's and an admin lock) and resets its failure count, and clears every
    // per-address block: the operator cannot tell which network the owner signs in from. Always audited (the address
    // clear), so the run leaves a trace even when the account was not locked.
    public Task<BreakGlassResult> UnlockAsync(string? identifier, string @operator, CancellationToken ct) =>
        RetryAsync(
            async () =>
            {
                if (await LoginIdentifier.FindAsync(users, identifier) is not { } user)
                {
                    return BreakGlassResult.Of(BreakGlassOutcome.UnknownAccount);
                }

                user.UnlockByAdmin(clock.UtcNow, Via, @operator);
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var cleared = await db.SignInFailures.ExecuteDeleteAsync(ct);
                db.Record(new SignInBlocksCleared(user.Id, cleared, clock.UtcNow, Via, @operator));
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                logger.LogInformation("Account {UserId} unlocked from the command line; {Count} address failures cleared", user.Id, cleared);
                return BreakGlassResult.Of(BreakGlassOutcome.Done);
            },
            ct);

    public Task<BreakGlassResult> UnbanAsync(string? identifier, string @operator, CancellationToken ct) =>
        RetryAsync(
            async () =>
            {
                if (await LoginIdentifier.FindAsync(users, identifier) is not { } user)
                {
                    return BreakGlassResult.Of(BreakGlassOutcome.UnknownAccount);
                }

                if (user.Status != AccountStatus.Banned)
                {
                    return BreakGlassResult.Of(BreakGlassOutcome.NothingToDo);
                }

                user.Unban(null, clock.UtcNow, Via, @operator);
                await db.SaveChangesAsync(ct);
                logger.LogInformation("Account {UserId} unbanned from the command line", user.Id);
                return BreakGlassResult.Of(BreakGlassOutcome.Done);
            },
            ct);

    // The password rules apply. The new password ends every session (security stamp) and must be replaced at the next
    // sign-in (User.MustChangePassword); like a reset by mail it lifts Identity's lockout and failure count (an admin lock
    // and a ban stay). The password itself is never logged or returned.
    public Task<BreakGlassResult> ResetPasswordAsync(string? identifier, string password, string @operator, CancellationToken ct) =>
        RetryAsync(
            async () =>
            {
                if (await LoginIdentifier.FindAsync(users, identifier) is not { } user)
                {
                    return BreakGlassResult.Of(BreakGlassOutcome.UnknownAccount);
                }

                var broken = await PasswordRules.BrokenAsync(users, user, password);
                if (broken.Count > 0)
                {
                    return new BreakGlassResult(BreakGlassOutcome.WeakPassword, broken);
                }

                await PasswordSetter.SetAsync(users, user, password);
                user.PasswordWasChanged(PasswordChangeKind.ServerCliReset, clock.UtcNow, Via, @operator);
                await DeviceRemoval.RemoveAllAsync(db, user.Id, clock.UtcNow, ct);
                await ApiTokenRevocation.RevokeAllAsync(db, user.Id, ApiTokenRevokeReasons.Recovery, ApiTokenRevokeReasons.Recovery, ActingUser.System, clock.UtcNow, ct);
                await UploadLinkRevocation.RevokeCreatedByAsync(db, user.Id, UploadLinkRevokeReasons.Recovery, ActingUser.System, clock.UtcNow, ct);
                _ = mail.Enqueue(user.Email, new PasswordChangedMail(user.UserName!, PasswordChangeKind.ServerCliReset));
                await db.SaveChangesAsync(ct);
                logger.LogInformation("Password of account {UserId} set from the command line", user.Id);
                return BreakGlassResult.Of(BreakGlassOutcome.Done);
            },
            ct);

    // ADMIN2FA1: clears the authenticator secret and the recovery codes of an admin who lost the phone (and any set-up not yet confirmed). The account's
    // verified sessions end by themselves: the guard finds 2FA not set up. Audited as TwoFactorDisabled naming the CLI and the operator; the owner is mailed.
    public Task<BreakGlassResult> ResetTwoFactorAsync(string? identifier, string @operator, CancellationToken ct) =>
        RetryAsync(
            async () =>
            {
                if (await LoginIdentifier.FindAsync(users, identifier) is not { } user)
                {
                    return BreakGlassResult.Of(BreakGlassOutcome.UnknownAccount);
                }

                var row = await db.UserTwoFactors.SingleOrDefaultAsync(r => r.Id == user.Id, ct);
                if (row is null || (!row.IsEnabled && row.PendingSecret is null))
                {
                    return BreakGlassResult.Of(BreakGlassOutcome.NothingToDo);
                }

                var wasEnabled = row.IsEnabled;
                row.Disable(clock.UtcNow, Via, @operator);
                if (wasEnabled)
                {
                    _ = mail.Enqueue(user.Email, new TwoFactorChangedMail(user.UserName!, false));
                }

                await db.SaveChangesAsync(ct);
                logger.LogInformation("Two-factor authentication of account {UserId} cleared from the command line", user.Id);
                return BreakGlassResult.Of(BreakGlassOutcome.Done);
            },
            ct);

    // The account can change while this runs (a login counting a wrong password): read it again and decide again.
    private async Task<BreakGlassResult> RetryAsync(Func<Task<BreakGlassResult>> run, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await run();
            }
            catch (DbUpdateConcurrencyException) when (attempt < Attempts)
            {
                db.ChangeTracker.Clear();
            }
            catch (DbUpdateConcurrencyException)
            {
                return BreakGlassResult.Of(BreakGlassOutcome.ConcurrentChange);
            }
        }
    }
}
