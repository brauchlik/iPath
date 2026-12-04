namespace iPath.Api.Tests.Infrastructure;

// Hard limits (milliseconds) for the tests that wait on background work (job worker, daily cleanup, fake clock): a
// hang fails the test instead of blocking the run.
public static class TestTimeouts
{
    public const int Flow = 120_000;

    // ~6,800 rows twice, PBKDF2 per row.
    public const int Volume = 600_000;
}
