using Docker.DotNet;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace iPath.Api.Tests.Infrastructure;

// The services a test host runs against: a database and a Mailpit SMTP server. Several hosts can share one
// backend one after another (the restart tests). The Mailpit is the run's shared one unless the backend asks for its own:
// the server's chaos setting is global, so a class that switches it on must not share.
public sealed class TestBackend(TestDatabase database, bool privateMailpit = false) : IAsyncLifetime
{
    private Mailpit? _mailpit;

    public TestDatabase Database { get; } = database;

    public Mailpit Mailpit => _mailpit ?? throw new InvalidOperationException("The backend has not been started.");

    public string? SkipReason { get; private set; }

    public async ValueTask InitializeAsync()
    {
        try
        {
            await Database.StartAsync();
            if (privateMailpit)
            {
                _mailpit = new Mailpit();
                await _mailpit.StartAsync(CancellationToken.None);
            }
            else
            {
                _mailpit = await SharedMailpit.GetAsync();
            }
        }
        catch (DockerUnavailableException ex)
        {
            // Only an unreachable Docker daemon skips; any other failure must fail the tests.
            SkipReason = $"Docker is not reachable, tests skipped: {ex.Message}";
        }
    }

    // Containers start a few at a time: many at once overload the Podman machine (port forwards that are not ready,
    // resets, timeouts). The Postgres limit is SharedPostgres.MaxParallelFixtures.
    public const int MaxParallelContainerStarts = 3;

    private static readonly SemaphoreSlim StartGate = new(MaxParallelContainerStarts);

    // Podman (rootless) can give a container a host port that is still taken when many containers start at once
    // ("rootlessport listen ... address already in use"). Starting the same container again keeps that port (seen in
    // A6: all three attempts failed on one port), so each retry removes the container and creates a new one. Any other
    // start failure (reset, timeout, port forward not ready) gets two retries with a short backoff; an unreachable
    // daemon or a cancellation fails at once.
    public static async Task<TContainer> StartWithFreshPortAsync<TContainer>(TContainer container, Func<TContainer> create, CancellationToken ct)
        where TContainer : IContainer
    {
        await StartGate.WaitAsync(ct);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await container.StartAsync(ct);
                    return container;
                }
                catch (Exception ex) when (ex is not (DockerUnavailableException or OperationCanceledException)
                    && attempt < (IsPortConflict(ex) ? 5 : 3))
                {
                    try
                    {
                        await container.DisposeAsync();
                    }
                    catch (Exception)
                    {
                        // The reaper removes a container that could not be removed here.
                    }

                    container = create();
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
                }
            }
        }
        finally
        {
            StartGate.Release();
        }
    }

    // The first connection through a fresh port forward can fail although the container reported ready.
    public static async Task<T> RetryAsync<T>(Func<Task<T>> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
            }
        }
    }

    private static bool IsPortConflict(Exception ex) =>
        ex is DockerApiException && ex.Message.Contains("address already in use", StringComparison.Ordinal);

    public async ValueTask DisposeAsync()
    {
        if (privateMailpit && _mailpit is not null)
        {
            await _mailpit.DisposeAsync();
        }

        await Database.DisposeAsync();
    }
}

public abstract class TestDatabase : IAsyncDisposable
{
    public abstract DatabaseProvider Provider { get; }

    public abstract string ConnectionString { get; }

    public abstract Task StartAsync();

    public abstract ValueTask DisposeAsync();
}

// File-backed: the restart tests open the same database from a second host, and WAL mode needs a file.
public sealed class SqliteTestDatabase : TestDatabase
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ipath-tests-{Guid.NewGuid():N}.db");

    public override DatabaseProvider Provider => DatabaseProvider.Sqlite;

    public override string ConnectionString => $"Data Source={_path}";

    public override Task StartAsync() => Task.CompletedTask;

    public override ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, $"{_path}-wal", $"{_path}-shm" })
        {
            File.Delete(file);
        }

        return ValueTask.CompletedTask;
    }
}

// A database on the run's one shared Postgres container (SharedPostgres): created on start, dropped on dispose.
public sealed class PostgresTestDatabase : TestDatabase
{
    private readonly string _name = $"t_{Guid.NewGuid():N}";
    private string? _connectionString;
    private bool _holdsSlot;

    public override DatabaseProvider Provider => DatabaseProvider.Postgres;

    public override string ConnectionString => _connectionString ?? throw new InvalidOperationException("The database has not been started.");

    public override async Task StartAsync()
    {
        await SharedPostgres.Slots.WaitAsync();
        _holdsSlot = true;
        try
        {
            var server = await SharedPostgres.ServerConnectionStringAsync();
            await using (var connection = await TestBackend.RetryAsync(() => OpenAsync(server)))
            {
                await using var create = new NpgsqlCommand($"CREATE DATABASE {_name}", connection);
                await create.ExecuteNonQueryAsync();
            }

            _connectionString = new NpgsqlConnectionStringBuilder(server) { Database = _name, Pooling = true }.ConnectionString;
        }
        catch
        {
            ReleaseSlot();
            throw;
        }
    }

    public override async ValueTask DisposeAsync()
    {
        if (_connectionString is not null)
        {
            try
            {
                foreach (var used in new[] { _connectionString, DatabaseProviderOptions.WithoutJit(_connectionString) })
                {
                    await using var pooled = new NpgsqlConnection(used);
                    NpgsqlConnection.ClearPool(pooled);
                }

                await using var server = await OpenAsync(await SharedPostgres.ServerConnectionStringAsync());
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)", server);
                await drop.ExecuteNonQueryAsync();
            }
            catch (Exception)
            {
                // The container goes at the end of the run, and the database with it.
            }
        }

        ReleaseSlot();
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private void ReleaseSlot()
    {
        if (_holdsSlot)
        {
            _holdsSlot = false;
            SharedPostgres.Slots.Release();
        }
    }
}
