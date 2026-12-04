using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Admin;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Identity;

public enum RoleBootstrapOutcome
{
    Granted,
    AlreadyInRole,
    UnknownRole,
    UnknownAccount,

    // The account cannot sign in (banned, disabled, unconfirmed address, admin lock): granted only with Force.
    CannotSignIn,

    // The account was changed by someone else on every attempt.
    ConcurrentChange,
}

// Force: grant even to an account that cannot sign in. BeforeSave: a test seam, awaited before each save, so a test can
// change the account at exactly that moment.
public sealed record RoleBootstrapRequest(string? Email, string? Role, string Operator, bool Force = false, Func<Task>? BeforeSave = null);

// The host's grant-role command: the very first system admin of a fresh installation has nobody to appoint them, so the
// operator grants the role from the server's shell. Maintenance code, not a use case: no request, no signed-in actor.
// The audit entry is the system's (no request), and names the CLI and the operator, as the import does.
public sealed class RoleBootstrap(
    AppDbContext db,
    UserManager<User> users,
    IOperationClock clock,
    ILogger<RoleBootstrap> logger)
{
    public const string Via = "CLI";
    public const int Attempts = 3;

    public async Task<RoleBootstrapOutcome> GrantAsync(RoleBootstrapRequest request, CancellationToken ct)
    {
        if (AdminGuard.ManagedRole(request.Role) is not { } role)
        {
            return RoleBootstrapOutcome.UnknownRole;
        }

        // The account can change while this runs (a login counting a wrong password): read it again and decide again.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await TryGrantAsync(request, role, ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
                if (attempt == Attempts)
                {
                    return RoleBootstrapOutcome.ConcurrentChange;
                }
            }
        }
    }

    private async Task<RoleBootstrapOutcome> TryGrantAsync(RoleBootstrapRequest request, string role, CancellationToken ct)
    {
        var user = string.IsNullOrWhiteSpace(request.Email) ? null : await users.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            return RoleBootstrapOutcome.UnknownAccount;
        }

        if (await users.IsInRoleAsync(user, role))
        {
            return RoleBootstrapOutcome.AlreadyInRole;
        }

        if (!request.Force && (user.SignInRefusal() is not null || user.IsLockedByAdmin))
        {
            return RoleBootstrapOutcome.CannotSignIn;
        }

        var added = await users.AddToRoleAsync(user, role);
        if (!added.Succeeded)
        {
            throw new InvalidOperationException($"Granting the role failed: {string.Join(", ", added.Errors.Select(e => e.Code))}.");
        }

        user.RoleWasGranted(role, clock.UtcNow, Via, request.Operator);

        // The decision above was made on this version of the account: the save checks (and rotates) its concurrency
        // stamp, so a change in between (a ban) fails the save and the next attempt decides again.
        db.Entry(user).Property(u => u.ConcurrencyStamp).IsModified = true;
        if (request.BeforeSave is { } beforeSave)
        {
            await beforeSave();
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Role {Role} granted from the command line to account {UserId}", role, user.Id);
        return RoleBootstrapOutcome.Granted;
    }
}
