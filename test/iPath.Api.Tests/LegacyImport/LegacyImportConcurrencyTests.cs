using System.Net;
using iPath.Api.Tests.Infrastructure;
using iPath.Infrastructure.LegacyImport;

namespace iPath.Api.Tests.LegacyImport;

// A real re-run while users sign in (fix 1 and 2 of the A4 review). The import's Pause seam stops the run at a stage, and
// the owner of an imported account signs in for the first time right there.
public abstract class LegacyImportConcurrencyTests(ApiFactory factory, LegacyMySql legacy)
{
    private readonly ApiFactory _factory = Initialize(factory, legacy);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // BeforeTransaction: the takeover commits after the run's first plan; the plan made again inside the transaction must
    // see it and keep the account (the reviewer's experiment: the account came back with the legacy hash).
    // InTransaction: the takeover comes after the lock; it waits for the commit and then takes over the new account.
    // Either way the owner's new password is the account's password afterwards.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(LegacyImportStage.BeforeTransaction)]
    [InlineData(LegacyImportStage.InTransaction)]
    public async Task ReRun_OwnerTakesOverDuringTheRun_AccountEndsTakenOverWithItsPassword(LegacyImportStage stage)
    {
        var row = LegacyAccounts.Row("race");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        Task<HttpStatusCode>? login = null;

        var report = await _factory.ImportLegacyAsync(connection, Ct, pause: async s =>
        {
            if (s != stage)
            {
                return;
            }

            login = Task.Run(
                async () =>
                {
                    using var browser = _factory.CreateBrowser();
                    return (await browser.LoginAsync(row.Email, row.Password, Ct)).StatusCode;
                },
                Ct);
            if (stage == LegacyImportStage.BeforeTransaction)
            {
                (await login).Should().Be(HttpStatusCode.NoContent);
            }
            else
            {
                // Long enough for the login to reach its save; it must not get through before the run commits.
                await Task.WhenAny(login, Task.Delay(TimeSpan.FromSeconds(2), Ct));
                login.IsCompleted.Should().BeFalse("the run holds the imported accounts until it commits");
            }
        });

        (await login!).Should().Be(HttpStatusCode.NoContent);
        if (stage == LegacyImportStage.BeforeTransaction)
        {
            report.Should().BeEquivalentTo(new { Kept = 1, Imported = 0 });
        }

        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user!.PasswordHash.Should().NotBeNull();
        user.LegacyPasswordHash.Should().BeNull();
        user.TakenOverOn.Should().NotBeNull();
        using var again = _factory.CreateBrowser();
        (await again.LoginAsync(row.Email, row.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // Fix 2: the expensive wrapping is done before the write transaction opens; inside it, nothing is hashed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_WrappedHashes_AllComputedBeforeTheTransaction()
    {
        var rows = Enumerable.Range(0, 5).Select(i => LegacyAccounts.Row($"hashfirst{i}")).ToArray();
        var connection = await legacy.CreateDatabaseAsync(Ct, rows);
        var before = _factory.Hasher.Hashes;
        var atTransaction = -1;

        await _factory.ImportLegacyAsync(connection, Ct, pause: stage =>
        {
            if (stage == LegacyImportStage.InTransaction)
            {
                atTransaction = _factory.Hasher.Hashes;
            }

            return Task.CompletedTask;
        });

        atTransaction.Should().BeGreaterThanOrEqualTo(before + rows.Length);
        _factory.Hasher.Hashes.Should().Be(atTransaction, "no hash may be computed while the write transaction is open");
    }

    // Fix 9: the run's audit entry is saved in the import's transaction: if it cannot be written, nothing is.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_AuditEntryCannotBeSaved_NothingOfTheRunIsWritten()
    {
        var earlier = LegacyAccounts.Row("auditearlier");
        var connection = await _factory.ImportAsync(legacy, Ct, earlier);
        var earlierId = (await _factory.FindByLegacyIdAsync(earlier.Id, Ct))!.Id;
        var added = LegacyAccounts.Row("auditadded");
        await LegacyMySql.InsertAsync(connection, Ct, added);
        var runsBefore = (await _factory.ImportRunsAsync(Ct)).Count;
        _factory.Faults.FailImportAudit = true;

        var run = () => _factory.ImportLegacyAsync(connection, Ct);

        await run.Should().ThrowAsync<InvalidOperationException>();
        (await _factory.FindByLegacyIdAsync(added.Id, Ct)).Should().BeNull();
        (await _factory.FindByLegacyIdAsync(earlier.Id, Ct))!.Id.Should().Be(earlierId, "the delete was rolled back with the rest");
        (await _factory.ImportRunsAsync(Ct)).Should().HaveCount(runsBefore);
    }

    private static ApiFactory Initialize(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteLegacyImportConcurrencyTests(SqliteApiFactory factory, LegacyMySql legacy)
    : LegacyImportConcurrencyTests(factory, legacy), IClassFixture<SqliteApiFactory>;

public sealed class PostgresLegacyImportConcurrencyTests(PostgresApiFactory factory, LegacyMySql legacy)
    : LegacyImportConcurrencyTests(factory, legacy), IClassFixture<PostgresApiFactory>;
