using System.Runtime.InteropServices;
using System.Security.Cryptography;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Identity;

public enum AdminCreationOutcome
{
    Created,
    AdminExists,
    InvalidEmail,
    InvalidUserName,
    EmailTaken,
    UserNameTaken,
    WeakPassword,
    ConcurrentChange,
}

public sealed record AdminCreationResult(AdminCreationOutcome Outcome, IReadOnlyList<string> Broken, string? GeneratedPassword = null)
{
    public static AdminCreationResult Of(AdminCreationOutcome outcome) => new(outcome, []);
}

// Password: null generates one (returned once, never stored or logged).
public sealed record AdminCreationRequest(string? Email, string? UserName, string? Password, string Operator, bool Force);

// The host's create-admin command: the first system admin of a fresh Production database, which has no seeded account.
// Maintenance code like RoleBootstrap and BreakGlass: no request, no signed-in actor, no mail. Reuses their plumbing:
// the password rules, the role grant and the must-change flag of the server-CLI reset, so the audit shows the account
// registered and confirmed, the role granted and the password set, all as the system's, "CLI", with the operator.
public sealed class AdminCreation(
    AppDbContext db,
    UserManager<User> users,
    IOperationClock clock,
    ILogger<AdminCreation> logger)
{
    public const string DefaultCommunityName = "Default Community";
    public const string DefaultCommunitySlug = "default-community";

    private const int GeneratedLength = 20;
    private const string Lower = "abcdefghijkmnopqrstuvwxyz";
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Digits = "23456789";
    private const string Symbols = "-_.!#";

    public async Task<AdminCreationResult> CreateAsync(AdminCreationRequest request, CancellationToken ct)
    {
        var email = AccountRules.ValidEmail(request.Email);
        if (email.IsFailure)
        {
            return AdminCreationResult.Of(AdminCreationOutcome.InvalidEmail);
        }

        var userName = AccountRules.ValidUserName(request.UserName);
        if (userName.IsFailure)
        {
            return AdminCreationResult.Of(AdminCreationOutcome.InvalidUserName);
        }

        var existingAdmins = (await users.GetUsersInRoleAsync(Roles.Admin)).Count;
        if (!request.Force && existingAdmins > 0)
        {
            return AdminCreationResult.Of(AdminCreationOutcome.AdminExists);
        }

        if (await users.FindByEmailAsync(email.Value) is not null)
        {
            return AdminCreationResult.Of(AdminCreationOutcome.EmailTaken);
        }

        if (await users.FindByNameAsync(userName.Value) is not null)
        {
            return AdminCreationResult.Of(AdminCreationOutcome.UserNameTaken);
        }

        var now = clock.UtcNow;
        var user = User.Register(Guid.CreateVersion7(now), userName.Value, email.Value, RegistrationMethods.EmailAndPassword, emailVerified: false, now);
        user.ConfirmEmail(now);

        string password;
        string? generated = null;
        if (request.Password is null)
        {
            generated = password = await GenerateAsync(user);
        }
        else
        {
            password = request.Password;
            if (await PasswordRules.BrokenAsync(users, user, password) is { Count: > 0 } broken)
            {
                return new AdminCreationResult(AdminCreationOutcome.WeakPassword, broken);
            }
        }

        try
        {
            Succeeded(await users.CreateAsync(user, password), "Creating the admin account");
            Succeeded(await users.AddToRoleAsync(user, Roles.User), "Adding the User role");
            Succeeded(await users.AddToRoleAsync(user, Roles.Admin), "Adding the Admin role");
            user.RoleWasGranted(Roles.Admin, now, RoleBootstrap.Via, request.Operator);
            if (existingAdmins > 0)
            {
                user.AdminWasCreatedWithForce(existingAdmins, RoleBootstrap.Via, request.Operator, now);
            }

            user.PasswordWasChanged(PasswordChangeKind.ServerCliReset, now, RoleBootstrap.Via, request.Operator);
            await JoinDefaultCommunityAsync(user.Id, now, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return AdminCreationResult.Of(AdminCreationOutcome.ConcurrentChange);
        }

        logger.LogInformation("System admin {UserId} created from the command line", user.Id);
        return new AdminCreationResult(AdminCreationOutcome.Created, [], generated);
    }

    // A fresh install has no community: the first admin gets "Default Community" as the default and manages it. Where a
    // community exists already nothing is created and no default changes; a default community only gains the admin as a member.
    private async Task JoinDefaultCommunityAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var settings = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (!await db.Communities.AnyAsync(ct))
        {
            var created = Community.Create(Guid.CreateVersion7(now), new CommunityValues(DefaultCommunityName, null, DefaultCommunitySlug, null, false), now);
            if (created.IsFailure)
            {
                throw new InvalidOperationException($"The default community cannot be created ({created.Error.Code}).");
            }

            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            db.Communities.Add(created.Value);
            settings.SetDefaultCommunity(created.Value.Id, now);
            db.CommunityMemberships.Add(CommunityMembership.Add(Guid.CreateVersion7(now), created.Value.Id, userId, CommunityRole.Admin, now));
            return;
        }

        if (settings?.DefaultCommunityId is { } defaultId && await db.Communities.AnyAsync(c => c.Id == defaultId, ct))
        {
            db.CommunityMemberships.Add(CommunityMembership.Add(Guid.CreateVersion7(now), defaultId, userId, CommunityRole.Member, now));
        }
    }

    private async Task<string> GenerateAsync(User user)
    {
        var all = Lower + Upper + Digits + Symbols;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var chars = new List<char> { Pick(Lower), Pick(Upper), Pick(Digits), Pick(Symbols) };
            while (chars.Count < GeneratedLength)
            {
                chars.Add(Pick(all));
            }

            RandomNumberGenerator.Shuffle(CollectionsMarshal.AsSpan(chars));
            var candidate = new string([.. chars]);
            if ((await PasswordRules.BrokenAsync(users, user, candidate)).Count == 0)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No generated password meets the configured password rules.");
    }

    private static char Pick(string alphabet) => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];

    private static void Succeeded(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"{operation} failed: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
        }
    }
}
