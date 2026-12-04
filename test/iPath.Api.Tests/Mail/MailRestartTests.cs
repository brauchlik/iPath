using System.Net;
using System.Net.Sockets;
using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Mail;

// Two hosts, one after the other, on the same database and Mailpit. The second host's fake clock is never advanced,
// so whatever it sends, it sends from what its workers do at startup.
public abstract class MailRestartTests(TestBackend backend)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, int? smtpPort);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task QueuedMail_HostRestarts_SentAtStartup()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        var recipient = Mailpit.Recipient("restart");
        Guid id;

        await using (var first = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime), UnusedPort()))
        {
            await first.InitializeAsync();
            id = await first.SendTestMailAsync(recipient, "after restart", Ct);
            var failed = await first.WaitForMailAsync(id, m => m.Attempts >= 1 && m.Status != JobStatus.Processing, Timeout, Ct);
            failed!.Status.Should().Be(JobStatus.Queued, "the first host cannot reach the SMTP server, so the mail waits for a retry");
            failed.LastError.Should().Be("SocketException", "a raw exception keeps its type name only");
        }

        await using var second = CreateHost(backend, LaterClock(ApiFactory.RetryDelays[0]), smtpPort: null);
        await second.InitializeAsync();
        _ = second.Services;

        var mail = await second.WaitForMailAsync(id, m => m.Status == JobStatus.Succeeded, Timeout, Ct);
        mail.Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 2 });
        (await backend.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    // One instance: whatever is Processing at startup belongs to a dead process. The second host's clock is still
    // inside the lease, so only the startup release can free the job; the interrupted attempt does not count.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ProcessingMail_HostCrashedDuringAttempt_ReleasedAtStartupAndSent()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        var recipient = Mailpit.Recipient("crash");
        Guid id;

        // The row as a worker leaves it when the process dies mid-attempt: claimed, leased, never settled.
        await using (var first = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime), smtpPort: null))
        {
            await first.InitializeAsync();
            var now = first.Time.GetUtcNow();
            var mail = ApiFactory.NewMail(recipient, now);
            mail.Start(now, ApiFactory.Lease);
            await first.SaveAsync(db => db.Add(mail), Ct);
            id = mail.Id;
        }

        await using var second = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime + TimeSpan.FromMinutes(1)), smtpPort: null);
        await second.InitializeAsync();
        _ = second.Services;

        var sent = await second.WaitForMailAsync(id, m => m.Status == JobStatus.Succeeded, Timeout, Ct);
        sent.Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1, LastError = (string?)null });
        (await backend.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    // The host stops while a send is running: the attempt is cancelled and re-queued without counting, so a deploy
    // never uses up an attempt. The next host sends it as its first counted attempt.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendingMail_HostStops_InterruptedWithoutCountingAndSentByNextHost()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        var recipient = Mailpit.Recipient("shutdown");
        Guid id;
        SendGate gate;

        await using (var first = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime), smtpPort: null))
        {
            await first.InitializeAsync();
            gate = first.Sends.Block(recipient);
            id = await first.SendTestMailAsync(recipient, "shutdown", Ct);
            await gate.Entered.WaitAsync(Timeout, Ct);
        }

        (await gate.Ended.WaitAsync(Timeout, Ct)).Should().BeTrue("stopping the host cancels the running attempt");

        // Later than the first retry delay, so a counted failure would be due too and show up as a second attempt.
        await using var second = CreateHost(backend, LaterClock(ApiFactory.RetryDelays[0]), smtpPort: null);
        await second.InitializeAsync();
        _ = second.Services;

        var sent = await second.WaitForMailAsync(id, m => m.Status == JobStatus.Succeeded, Timeout, Ct);
        sent.Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1, LastError = (string?)null });
        (await backend.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    private static FakeTimeProvider LaterClock(TimeSpan after) => new(ApiFactory.StartTime + after + TimeSpan.FromMinutes(1));

    // Bound and released at once: nothing listens there afterwards, so connecting is refused.
    private static int UnusedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

public sealed class SqliteBackend() : BackendFixture(new SqliteTestDatabase());

public sealed class PostgresBackend() : BackendFixture(new PostgresTestDatabase());

public abstract class BackendFixture(TestDatabase database) : IAsyncLifetime
{
    public TestBackend Backend { get; } = new(database);

    public ValueTask InitializeAsync() => Backend.InitializeAsync();

    public ValueTask DisposeAsync() => Backend.DisposeAsync();
}

public sealed class SqliteMailRestartTests(SqliteBackend fixture)
    : MailRestartTests(fixture.Backend), IClassFixture<SqliteBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, int? smtpPort) =>
        new SqliteApiFactory(backend) { Time = time, SmtpPortOverride = smtpPort };
}

public sealed class PostgresMailRestartTests(PostgresBackend fixture)
    : MailRestartTests(fixture.Backend), IClassFixture<PostgresBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, int? smtpPort) =>
        new PostgresApiFactory(backend) { Time = time, SmtpPortOverride = smtpPort };
}
