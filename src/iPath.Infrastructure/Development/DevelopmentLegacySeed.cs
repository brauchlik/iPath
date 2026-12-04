using System.Globalization;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Development;

// seed-dev --legacy-users N: synthetic accounts as the legacy user import leaves them (imported, not taken over, a
// wrapped legacy password that breaks today's rules, the general terms still to accept), each a member of the default
// community, so the first sign-in walks the whole first day: the new password, the terms, Home with the groups. The
// user name has the shape of an address, as 117 legacy names do. All made up; numbered on from the ones that exist.
public sealed class DevelopmentLegacySeed(
    AppDbContext db,
    UserManager<User> users,
    IPasswordHasher<User> hasher,
    IOperationClock clock,
    ILogger<DevelopmentLegacySeed> logger)
{
    public const string Password = "simple1";
    public const string EmailDomain = "legacy.localhost";
    public const string UserNameDomain = "old-ipath.localhost";
    public const int MaxCount = 100;

    // The legacy reference of a sample account; real legacy ids are numbers.
    public const string KeyPrefix = "dev-";

    public static string Email(int number) => $"legacy-{number}@{EmailDomain}";

    public static string UserName(int number) => $"legacy.{number}@{UserNameDomain}";

    public async Task<DevelopmentSeedReport> RunAsync(int count, CancellationToken ct)
    {
        if (count is < 1 or > MaxCount)
        {
            return DevelopmentSeedReport.Failed($"--legacy-users takes 1 to {MaxCount}; nothing changed.");
        }

        var communityId = (await db.SystemSettings.SingleOrDefaultAsync(ct))?.DefaultCommunityId;
        if (communityId is null)
        {
            return DevelopmentSeedReport.Failed("Legacy sample accounts need the default community; nothing changed.");
        }

        // A database with real imported people (a trial import) gets no synthetic look-alikes mixed in.
        var realImports = await db.Users.AnyAsync(
            u => u.ImportedOn != null
                && !db.UserLogins.Any(l => l.UserId == u.Id && l.LoginProvider == LoginProviders.Legacy && l.ProviderKey.StartsWith(KeyPrefix)),
            ct);
        if (realImports)
        {
            return DevelopmentSeedReport.Failed(
                "This database holds imported legacy accounts that are not legacy sample accounts (real data from a legacy import); --legacy-users refuses to mix synthetic ones in. Nothing changed.");
        }

        var suffix = $"@{EmailDomain}".ToUpperInvariant();
        var existing = await db.Users.CountAsync(u => u.NormalizedEmail!.EndsWith(suffix), ct);
        var now = clock.UtcNow;
        var wrapped = LegacyPassword.Wrap(hasher, LegacyPassword.Md5Hex(Password));
        var created = new List<string>();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        for (var number = existing + 1; number <= existing + count; number++)
        {
            var user = User.Import(Guid.CreateVersion7(now), UserName(number), Email(number), true, AccountStatus.Active, null, wrapped, now);
            Succeeded(await users.CreateAsync(user), "Creating a legacy sample account");
            Succeeded(await users.AddToRoleAsync(user, Roles.User), "Adding the User role");
            Succeeded(
                await users.AddLoginAsync(user, new UserLoginInfo(LoginProviders.Legacy, $"{KeyPrefix}{number.ToString(CultureInfo.InvariantCulture)}", LoginProviders.LegacyDisplayName)),
                "Adding the legacy reference");
            db.UserProfiles.Add(UserProfile.Create(user.Id, "Legacy", $"Sample {number.ToString(CultureInfo.InvariantCulture)}").Value);
            db.CommunityMemberships.Add(CommunityMembership.Add(Guid.CreateVersion7(now), communityId.Value, user.Id, CommunityRole.Member, now));
            created.Add($"Legacy sample account {user.UserName} <{user.Email}>: imported, weak legacy password, terms to accept, member of the default community.");
        }

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return DevelopmentSeedReport.Failed("Another seed run (or another change) was faster; no legacy sample accounts created. Run seed-dev again.");
        }

        logger.LogInformation("Development seed created {Count} legacy sample accounts", created.Count);
        return new DevelopmentSeedReport(created, []);
    }

    private static void Succeeded(IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"{operation} failed: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
        }
    }
}
