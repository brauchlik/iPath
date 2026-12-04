using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Domain.Audit;
using iPath.Infrastructure.LegacyImport;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Infrastructure;

// Imported accounts as the tests need them: synthetic legacy rows, the import run through the host's own service.
public static class LegacyAccounts
{
    // Meets today's rules, so the first login takes it over at once.
    public const string StrongPassword = "Legacy-strong-1";

    // Breaks today's rules (too short, no upper case, no digit): the first login asks for a new password.
    public const string WeakPassword = "secret";

    public static LegacyRow Row(string prefix, string password = StrongPassword) =>
        new(LegacyMySql.NextId(), Mailpit.Recipient(prefix), TestAccounts.NewUserName(prefix), password);

    public static async Task<LegacyImportReport> ImportLegacyAsync(
        this ApiFactory factory,
        string connectionString,
        CancellationToken ct,
        bool dryRun = false,
        Func<LegacyImportStage, Task>? pause = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LegacyUserImport>()
            .RunAsync(new LegacyImportRequest(dryRun, "test-operator", connectionString, pause), ct);
    }

    // A legacy database with the rows, imported for real.
    public static async Task<string> ImportAsync(this ApiFactory factory, LegacyMySql legacy, CancellationToken ct, params LegacyRow[] rows)
    {
        var connectionString = await legacy.CreateDatabaseAsync(ct, rows);
        (await factory.ImportLegacyAsync(connectionString, ct)).Outcome.Should().Be(LegacyImportOutcome.Imported);
        return connectionString;
    }

    public static Task<User?> FindByLegacyIdAsync(this ApiFactory factory, int legacyId, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.Users.AsNoTracking()
            .Where(u => db.UserLogins.Any(l => l.UserId == u.Id && l.LoginProvider == LoginProviders.Legacy && l.ProviderKey == legacyId.ToString()))
            .SingleOrDefaultAsync(ct));

    public static Task<List<IdentityUserLogin<Guid>>> LoginsOfAsync(this ApiFactory factory, Guid userId, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.UserLogins.AsNoTracking().Where(l => l.UserId == userId).ToListAsync(ct));

    public static Task<List<AuditLogEntry>> ImportRunsAsync(this ApiFactory factory, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.LegacyImportObjectType)
            .OrderBy(e => e.Id)
            .ToListAsync(ct));

    public static Task<List<AuditLogEntry>> AuditOfAsync(this ApiFactory factory, Guid userId, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.UserObjectType && e.ObjectId == userId.ToString())
            .OrderBy(e => e.Id)
            .ToListAsync(ct));
}
