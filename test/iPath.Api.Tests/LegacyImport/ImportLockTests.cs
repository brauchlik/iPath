using iPath.Infrastructure.Files;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace iPath.Api.Tests.LegacyImport;

// FX2: one import at a time per database. The Postgres lock is exercised against the container in LegacyContentImportTests
// (both providers); here the Sqlite file lock and the identity the Postgres lock is keyed on.
public sealed class ImportLockTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ipath-lock-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Acquire_Sqlite_SameDatabaseTwice_SecondIsNotAvailableUntilTheFirstIsReleased()
    {
        var settings = Sqlite("one.db");

        await using (var first = await ImportLock.TryAcquireAsync(settings, Ct))
        {
            first.Should().NotBeNull();
            (await ImportLock.TryAcquireAsync(settings, Ct)).Should().BeNull();
        }

        await using var again = await ImportLock.TryAcquireAsync(settings, Ct);
        again.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Acquire_Sqlite_DifferentDatabases_DoNotConflict()
    {
        await using var first = await ImportLock.TryAcquireAsync(Sqlite("one.db"), Ct);
        await using var second = await ImportLock.TryAcquireAsync(Sqlite("two.db"), Ct);

        first.Should().NotBeNull();
        second.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Acquire_Sqlite_LockFileThatCannotBeOpened_IsNotAvailableAndNotAnException()
    {
        var settings = Sqlite("blocked.db");
        Directory.CreateDirectory(ImportLock.SqliteLockPath(settings.ConnectionString));

        (await ImportLock.TryAcquireAsync(settings, Ct)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Acquire_Sqlite_FolderThatDoesNotExist_IsNotAvailableAndNotAnException()
    {
        var settings = new DatabaseSettings(DatabaseProvider.Sqlite, new SqliteConnectionStringBuilder { DataSource = Path.Combine(_folder, "missing", "x.db") }.ToString(), true);

        (await ImportLock.TryAcquireAsync(settings, Ct)).Should().BeNull();
    }


    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Acquire_Sqlite_TwoSpellingsOfTheSamePath_Conflict()
    {
        await using var first = await ImportLock.TryAcquireAsync(Sqlite("one.db"), Ct);
        var spelled = new DatabaseSettings(DatabaseProvider.Sqlite, new SqliteConnectionStringBuilder { DataSource = Path.Combine(_folder, ".", "sub", "..", "one.db") }.ToString(), true);

        first.Should().NotBeNull();
        (await ImportLock.TryAcquireAsync(spelled, Ct)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Acquire_Postgres_DatabaseThatCannotBeReached_IsNotAvailableAndNotAnException()
    {
        var settings = new DatabaseSettings(DatabaseProvider.Postgres, "Host=127.0.0.1;Port=1;Database=x;Username=u;Password=p;Timeout=3;Pooling=false", true);

        (await ImportLock.TryAcquireAsync(settings, Ct)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reserve_CancelledWhileWaiting_ThrowsCancellationAndLeavesTheBudgetIntact()
    {
        var budget = new OriginalBufferBudget(2);
        var held = await budget.ReserveAsync(2 * OriginalBufferBudget.UnitBytes, Ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = budget.ReserveAsync(OriginalBufferBudget.UnitBytes, cancel.Token);
        await Task.Delay(100, Ct);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        budget.Release(held);
        (await budget.ReserveAsync(2 * OriginalBufferBudget.UnitBytes, Ct)).Should().Be(2);
    }

    private DatabaseSettings Sqlite(string name) =>
        new(DatabaseProvider.Sqlite, new SqliteConnectionStringBuilder { DataSource = Path.Combine(_folder, name) }.ToString(), true);
}
