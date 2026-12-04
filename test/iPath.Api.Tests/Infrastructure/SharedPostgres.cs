using DotNet.Testcontainers.Builders;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(iPath.Api.Tests.Infrastructure.SharedPostgresLifetime))]

namespace iPath.Api.Tests.Infrastructure;

// One Postgres container for the whole test run, started on first use; every fixture gets its own database on it
// (PostgresTestDatabase). Testcontainers' reaper removes the container if the run crashes.
public static class SharedPostgres
{
    // How many Postgres fixtures are alive at once. A fixture holds a slot from start to dispose.
    public const int MaxParallelFixtures = 6;

    public static readonly SemaphoreSlim Slots = new(MaxParallelFixtures);

    private static readonly SemaphoreSlim StartLock = new(1);
    private static PostgreSqlContainer? _container;
    private static string? _connectionString;
    private static DockerUnavailableException? _unavailable;

    public static async Task<string> ServerConnectionStringAsync()
    {
        if (_connectionString is not null)
        {
            return _connectionString;
        }

        await StartLock.WaitAsync();
        try
        {
            if (_unavailable is not null)
            {
                throw _unavailable;
            }

            if (_connectionString is null)
            {
                try
                {
                    _container = await TestBackend.StartWithFreshPortAsync(Create(), Create, CancellationToken.None);
                }
                catch (DockerUnavailableException ex)
                {
                    _unavailable = ex;
                    throw;
                }

                _connectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Pooling = false }.ConnectionString;
            }

            return _connectionString;
        }
        finally
        {
            StartLock.Release();
        }
    }

    public static async ValueTask StopAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            _container = null;
            _connectionString = null;
        }
    }

    // fsync off and many connections: a throwaway server for tests, shared by every fixture.
    private static PostgreSqlContainer Create() => new PostgreSqlBuilder("postgres:17-alpine")
        .WithCommand("-c", "max_connections=1000", "-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off")
        .Build();
}

public sealed class SharedPostgresLifetime : IAsyncDisposable
{
    public ValueTask DisposeAsync() => SharedPostgres.StopAsync();
}
