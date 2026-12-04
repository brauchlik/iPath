using System.Net.Sockets;
using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Serilog.Events;

namespace iPath.Api.Tests.Mail;

// JOBPG1: a database that is only briefly unavailable (a dropped connection, a timeout, a deadlock, a server that is not
// accepting connections) never fails a queued job. The failure is injected where the worker claims, loads or marks the job
// (the exception a Postgres provider would throw), through the host; the job stays queued with its inputs, no attempt is
// counted, and a later round runs it. Errors that fail the same way on a retry still fail the job.
public abstract class JobWorkerTransientTests(ApiFactory factory)
{
    private const string Marker = "secret-marker-6f1c";
    private const string BusyOrUnavailable = "The database was busy or unavailable for";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Three groups (DbExceptions.IsTransientPostgres): the provider's own flag (the connection class, 40001, 40P01, 53300, the
    // shutdowns, a lost connection), the provider-only codes of a state we never name (55P03 lock timeout, 53100 disk full,
    // 58030 I/O error: they go red when the provider's flag is no longer the base), and ours: 57014 (a server-side cancel or
    // statement timeout) and a bare TimeoutException.
    public static TheoryData<string> TransientFailures =>
    [
        "08006", "40001", "40P01", "53300", "57P01", "57P03",
        "55P03", "53100", "58030",
        "57014", "wrapped-57014", "bare-timeout",
        "io", "socket", "timeout", "wrapped-40001", "wrapped-socket",
    ];

    // 08P01 (protocol violation) can be deterministic, so it is retried by nobody.
    public static TheoryData<string> PermanentFailures => ["23505", "22001", "42P01", "28P01", "42501", "23503", "08P01"];

    internal static Exception Make(string kind) => kind switch
    {
        "io" => new NpgsqlException(Marker, new IOException(Marker)),
        "socket" => new NpgsqlException(Marker, new SocketException()),
        "timeout" => new NpgsqlException(Marker, new TimeoutException(Marker)),
        "bare-timeout" => new TimeoutException(Marker),
        "wrapped-40001" => new DbUpdateException(Marker, Postgres("40001")),
        "wrapped-57014" => new DbUpdateException(Marker, Postgres("57014")),
        "wrapped-socket" => new DbUpdateException(Marker, new NpgsqlException(Marker, new SocketException())),
        _ => Postgres(kind),
    };

    internal static PostgresException Postgres(string sqlState) => new(Marker, "ERROR", "ERROR", sqlState);

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(TransientFailures))]
    public async Task Claim_FailsTransiently_JobStaysQueuedWithItsInputsAndRunsAtTheNextPoll(string kind)
    {
        var recipient = Mailpit.Recipient("transient");
        using var armed = _factory.Faults.ArmClaimFault(recipient, () => Make(kind));
        var logsBefore = _factory.Logs.Events.Count;

        var id = await _factory.SendTestMailAsync(recipient, "transient", Ct);
        (await _factory.Logs.WaitForAsync(logsBefore, IsBusyWarning, Ct)).Should().NotBeEmpty("the failure is logged as a warning");

        var queued = await _factory.FindMailAsync(id, Ct);
        queued.Should().BeEquivalentTo(new { Status = JobStatus.Queued, Attempts = 0, LastError = (string?)null });
        queued!.Model.Should().NotBeEmpty("a transient failure does not drop the job's inputs");

        // No tight retry loop: with no clock movement, each worker tries the claim once and then waits for its next wake-up or poll.
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        _factory.Logs.Events.Skip(logsBefore).Count(IsBusyWarning).Should().BeLessThanOrEqualTo(ApiFactory.Workers);

        armed.Dispose();
        (await PollUntilFinishedAsync(id)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 });
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();

        // A worker that let the exception escape would be logged by the host (critical); the other worker could hide it here.
        _factory.Logs.Events.Skip(logsBefore).Should().NotContain(e => e.Level >= LogEventLevel.Error, "a transient failure is a warning");
    }

    // Both workers of the queue meet the failure at every poll and go on polling: a worker that let the exception escape would
    // be dead, and the other worker alone hides that in a single case.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Claim_FailsTransientlyAtEveryPoll_BothWorkersKeepPolling()
    {
        var recipient = Mailpit.Recipient("bothpoll");
        using var armed = _factory.Faults.ArmClaimFault(recipient, () => Make("08006"));
        var logsBefore = _factory.Logs.Events.Count;

        var id = await _factory.SendTestMailAsync(recipient, "bothpoll", Ct);
        var first = await _factory.Logs.WaitForAsync(logsBefore, IsBusyWarning, Ct);
        first.Should().NotBeEmpty();

        var target = first.Count + ApiFactory.Workers;
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(30);
        while (_factory.Logs.Events.Skip(logsBefore).Count(IsBusyWarning) < target && TimeProvider.System.GetUtcNow() < deadline)
        {
            _factory.Time.Advance(ApiFactory.PollInterval);
            await Task.Delay(200, Ct);
        }

        _factory.Logs.Events.Skip(logsBefore).Count(IsBusyWarning).Should().BeGreaterThanOrEqualTo(target, "every worker polls again after its failure");
        armed.Dispose();
        (await PollUntilFinishedAsync(id)).Status.Should().Be(JobStatus.Succeeded);
    }

    // The ambiguous case: the claim reached the database and was committed, the answer was lost. The row is Processing with the
    // attempt counted and nothing heartbeats it; once the lease has run out it is released without counting and runs once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Claim_SavedButTheAnswerIsLost_JobWaitsForItsLeaseThenRunsOnce()
    {
        var recipient = Mailpit.Recipient("lost");
        using var armed = _factory.Faults.ArmClaimAnswerLost(recipient, () => new DbUpdateException(Marker, new NpgsqlException(Marker, new IOException(Marker))));
        var logsBefore = _factory.Logs.Events.Count;

        var id = await _factory.SendTestMailAsync(recipient, "lost", Ct);
        (await _factory.Logs.WaitForAsync(logsBefore, IsBusyWarning, Ct)).Should().NotBeEmpty();

        var claimed = await _factory.FindMailAsync(id, Ct);
        claimed.Should().BeEquivalentTo(new { Status = JobStatus.Processing, Attempts = 1 });
        claimed!.Model.Should().NotBeEmpty();

        _factory.Time.Advance(ApiFactory.Lease + ApiFactory.PollInterval);
        (await PollUntilFinishedAsync(id)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 });
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(PermanentFailures))]
    public async Task Claim_FailsPermanently_JobFailsWithSafeText(string sqlState)
    {
        var recipient = Mailpit.Recipient("permanent");
        using var armed = _factory.Faults.ArmClaimFault(recipient, () => Postgres(sqlState));

        var id = await _factory.SendTestMailAsync(recipient, "permanent", Ct);

        (await WaitUntilFinishedAsync(id)).Should().BeEquivalentTo(new
        {
            Status = JobStatus.Failed,
            LastError = "The job could not be run: PostgresException",
            Model = string.Empty,
        });
    }

    // The log line names the exception type, never its message (a provider message can carry host names or SQL).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Claim_FailsTransiently_LogCarriesTheTypeNameAndNotTheMessage()
    {
        var recipient = Mailpit.Recipient("transientlog");
        using var armed = _factory.Faults.ArmClaimFault(recipient, () => new DbUpdateException(Marker, Postgres("57P03")));
        var logsBefore = _factory.Logs.Events.Count;

        var id = await _factory.SendTestMailAsync(recipient, "transientlog", Ct);
        var warning = (await _factory.Logs.WaitForAsync(logsBefore, IsBusyWarning, Ct)).First();

        warning.Level.Should().Be(LogEventLevel.Warning);
        warning.Exception.Should().BeNull();
        warning.RenderMessage().Should().Contain(id.ToString()).And.Contain(nameof(PostgresException));
        _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).Should().NotContain(text => text.Contains(Marker, StringComparison.Ordinal));

        armed.Dispose();
        (await PollUntilFinishedAsync(id)).Status.Should().Be(JobStatus.Succeeded);
    }

    // The claim is saved, then the attempt's own load of the row fails: the handler never started, so the attempt is
    // released without being counted and the job runs once, whatever the number of retry delays.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Load_FailsTransientlyAfterTheClaim_AttemptReleasedUncountedAndJobRunsOnce()
    {
        var recipient = Mailpit.Recipient("transientload");
        _factory.Faults.ArmLoadFaultAfterClaim(recipient, () => new NpgsqlException(Marker, new IOException(Marker)));
        var logsBefore = _factory.Logs.Events.Count;

        var id = await _factory.SendTestMailAsync(recipient, "transientload", Ct);
        await _factory.Logs.WaitForAsync(logsBefore, e => e.MessageTemplate.Text.Contains("before its attempt started", StringComparison.Ordinal), Ct);

        (await PollUntilFinishedAsync(id)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1, LastError = (string?)null });
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    // The job cannot be claimed for a permanent reason and the UPDATE that would mark it failed meets a dropped connection:
    // the job is not failed and not skipped until the restart; it stays queued and is tried again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Marking_FailsTransiently_JobStaysQueuedAndIsNotSkipped()
    {
        var recipient = Mailpit.Recipient("transientmark");
        using var armed = _factory.Faults.ArmClaimFault(recipient, () => new InvalidOperationException(Marker));
        using var marking = _factory.Faults.ArmMarkingFault(() => new NpgsqlException(Marker, new SocketException()));
        var logsBefore = _factory.Logs.Events.Count;

        var id = await _factory.SendTestMailAsync(recipient, "transientmark", Ct);
        await _factory.Logs.WaitForAsync(logsBefore, e => e.MessageTemplate.Text.Contains("did not work", StringComparison.Ordinal), Ct);

        var queued = await _factory.FindMailAsync(id, Ct);
        queued.Should().BeEquivalentTo(new { Status = JobStatus.Queued, Attempts = 0 });
        queued!.Model.Should().NotBeEmpty();

        marking.Dispose();
        armed.Dispose();
        (await PollUntilFinishedAsync(id)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 });
    }

    // Every warning of the transient paths names the type of the exception and never carries its message (a provider message can
    // hold host names or SQL): the claim, the attempt's load, the marking, the loop's own query and the release at start-up.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("claim")]
    [InlineData("load")]
    [InlineData("marking")]
    [InlineData("loop")]
    [InlineData("startup")]
    public async Task Warning_AtEverySite_CarriesTheTypeNameAndNotTheMessage(string site)
    {
        if (site == "startup")
        {
            await using var host = NewHost();
            using var fault = host.Faults.ArmQueryFault(IsStartupQuery, () => Make("io"));
            await host.InitializeAsync();
            host.SkipIfUnavailable();
            _ = host.Services;

            await AssertSafeWarningAsync(host.Logs, 0, e => e.MessageTemplate.Text.StartsWith("Releasing interrupted", StringComparison.Ordinal));
            return;
        }

        var recipient = Mailpit.Recipient("site");
        var logsBefore = _factory.Logs.Events.Count;
        var disarm = new List<IDisposable>();
        Func<LogEvent, bool> warning;
        switch (site)
        {
            case "claim":
                disarm.Add(_factory.Faults.ArmClaimFault(recipient, () => Make("io")));
                warning = e => IsBusyWarning(e) && !e.MessageTemplate.Text.Contains("before its attempt started", StringComparison.Ordinal);
                break;
            case "load":
                _factory.Faults.ArmLoadFaultAfterClaim(recipient, () => Make("io"));
                warning = e => e.MessageTemplate.Text.Contains("before its attempt started", StringComparison.Ordinal);
                break;
            case "marking":
                disarm.Add(_factory.Faults.ArmClaimFault(recipient, () => new InvalidOperationException(Marker)));
                disarm.Add(_factory.Faults.ArmMarkingFault(() => Make("io")));
                warning = e => e.MessageTemplate.Text.Contains("did not work", StringComparison.Ordinal);
                break;
            default:
                disarm.Add(_factory.Faults.ArmQueryFault(IsCandidateQuery, () => Make("io")));
                warning = e => e.MessageTemplate.Text.StartsWith("The database was not available", StringComparison.Ordinal);
                break;
        }

        try
        {
            var id = await _factory.SendTestMailAsync(recipient, "site", Ct);
            await AssertSafeWarningAsync(_factory.Logs, logsBefore, warning);
            disarm.ForEach(d => d.Dispose());
            (await PollUntilFinishedAsync(id)).Status.Should().Be(JobStatus.Succeeded);
        }
        finally
        {
            disarm.ForEach(d => d.Dispose());
        }
    }

    private static async Task AssertSafeWarningAsync(LogCapture logs, int logsBefore, Func<LogEvent, bool> warning)
    {
        var found = await logs.WaitForAsync(logsBefore, warning, Ct);
        found.Should().NotBeEmpty("the failure is logged");
        found[0].Level.Should().Be(LogEventLevel.Warning);
        found[0].Exception.Should().BeNull();
        found[0].RenderMessage().Should().Contain(nameof(IOException), "the root exception's type name is logged");

        // The worker's own log lines; Entity Framework logs the failing query with its exception, which is not the worker's doing.
        var worker = logs.Events.Skip(logsBefore).Where(e => e.Properties.TryGetValue("SourceContext", out var source) && source.ToString().Contains("JobWorker", StringComparison.Ordinal)).ToList();
        worker.Should().NotBeEmpty();
        worker.Select(LogCapture.FullText).Should().NotContain(text => text.Contains(Marker, StringComparison.Ordinal));
    }

    // The loop's candidate query (it orders the due jobs) and the release at start (the jobs left processing), of the mail queue.
    private static bool IsCandidateQuery(string sql) => IsMailQuery(sql) && sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase);

    private static bool IsStartupQuery(string sql) => IsMailQuery(sql) && !sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase);

    private static bool IsMailQuery(string sql) => sql.Contains("mail", StringComparison.OrdinalIgnoreCase);

    protected abstract ApiFactory NewHost();

    private static bool IsBusyWarning(LogEvent e) => e.MessageTemplate.Text.StartsWith(BusyOrUnavailable, StringComparison.Ordinal);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private async Task<MailMessage> WaitUntilFinishedAsync(Guid id) =>
        (await _factory.WaitForMailAsync(id, m => m.Status is JobStatus.Succeeded or JobStatus.Failed, Timeout, Ct))!;

    // The clock moves one poll interval at a time until the job has finished (the workers park their poll wait only after
    // a round), within the overall timeout.
    private async Task<MailMessage> PollUntilFinishedAsync(Guid id)
    {
        var deadline = TimeProvider.System.GetUtcNow() + Timeout;
        while (true)
        {
            _factory.Time.Advance(ApiFactory.PollInterval);
            var mail = await _factory.WaitForMailAsync(id, m => m.Status is JobStatus.Succeeded or JobStatus.Failed, TimeSpan.FromSeconds(2), Ct);
            mail.Should().NotBeNull();
            if (mail!.Status is JobStatus.Succeeded or JobStatus.Failed || TimeProvider.System.GetUtcNow() > deadline)
            {
                return mail;
            }
        }
    }
}

// DbExceptions.IsTransient on its own: a cancellation is never transient.
public sealed class TransientClassificationTests
{
    // Every failure the worker tests inject is, or is not, transient on its own (fast: no host).
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(TransientKinds))]
    public void TransientFailure_IsTransient(string kind) =>
        DbExceptions.IsTransient(JobWorkerTransientTests.Make(kind)).Should().BeTrue();

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(PermanentKinds))]
    public void PermanentFailure_IsNotTransient(string sqlState) =>
        DbExceptions.IsTransient(JobWorkerTransientTests.Make(sqlState)).Should().BeFalse();

    public static TheoryData<string> TransientKinds => JobWorkerTransientTests.TransientFailures;

    public static TheoryData<string> PermanentKinds => JobWorkerTransientTests.PermanentFailures;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("57014")]
    [InlineData("40001")]
    [InlineData("08006")]
    public void ServerFailure_PlainIsTransientButWrappedInACancellationIsNot(string sqlState)
    {
        var inner = new PostgresException("m", "ERROR", "ERROR", sqlState);

        DbExceptions.IsTransient(inner).Should().BeTrue();
        DbExceptions.IsTransient(new OperationCanceledException("m", inner)).Should().BeFalse("our own cancel (the host stops) wraps a 57014");
        DbExceptions.IsTransient(new DbUpdateException("m", new OperationCanceledException("m", inner))).Should().BeFalse();
        DbExceptions.IsTransient(new OperationCanceledException()).Should().BeFalse();
    }
}

public sealed class SqliteJobWorkerTransientTests(SqliteApiFactory factory) : JobWorkerTransientTests(factory), IClassFixture<SqliteApiFactory>
{
    protected override ApiFactory NewHost() => new SqliteApiFactory();
}

public sealed class PostgresJobWorkerTransientTests(PostgresApiFactory factory) : JobWorkerTransientTests(factory), IClassFixture<PostgresApiFactory>
{
    protected override ApiFactory NewHost() => new PostgresApiFactory();
}
