using DotNet.Testcontainers.Builders;

[assembly: AssemblyFixture(typeof(iPath.Api.Tests.Infrastructure.SharedMailpitLifetime))]

namespace iPath.Api.Tests.Infrastructure;

// One Mailpit container for the whole test run, started when the first host needs it; every test finds its mail by a
// unique recipient (Mailpit.Recipient). Testcontainers' reaper removes the container if the run crashes.
public static class SharedMailpit
{
    private static readonly SemaphoreSlim StartLock = new(1);
    private static Mailpit? _instance;
    private static DockerUnavailableException? _unavailable;

    public static async Task<Mailpit> GetAsync()
    {
        if (_instance is { } started)
        {
            return started;
        }

        await StartLock.WaitAsync();
        try
        {
            if (_unavailable is not null)
            {
                throw _unavailable;
            }

            if (_instance is null)
            {
                var mailpit = new Mailpit();
                try
                {
                    await mailpit.StartAsync(CancellationToken.None);
                }
                catch (DockerUnavailableException ex)
                {
                    _unavailable = ex;
                    await mailpit.DisposeAsync();
                    throw;
                }

                _instance = mailpit;
            }

            return _instance;
        }
        finally
        {
            StartLock.Release();
        }
    }

    public static async ValueTask StopAsync()
    {
        if (_instance is not null)
        {
            await _instance.DisposeAsync();
            _instance = null;
        }
    }
}

public sealed class SharedMailpitLifetime : IAsyncDisposable
{
    public ValueTask DisposeAsync() => SharedMailpit.StopAsync();
}
