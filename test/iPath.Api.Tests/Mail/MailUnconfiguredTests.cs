using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Mail;
using iPath.Domain.Jobs;
using Serilog.Events;

namespace iPath.Api.Tests.Mail;

// MAIL0: no Mail:SenderAddress means "mail not configured": the host starts, mail stays queued, nothing is sent.
public abstract class MailUnconfiguredTests(ApiFactory factory)
{
    private const string WarningText = "Mail is not configured (Mail:SenderAddress); outgoing mail stays queued";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static IReadOnlyDictionary<string, string> NoSender { get; } = new Dictionary<string, string> { ["Mail:SenderAddress"] = string.Empty };

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Startup_NoSenderAddress_HealthyWithExactlyOneWarning()
    {
        var response = await _factory.CreateClient().GetAsync("/health", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(Ct))!["status"].Should().Be("Healthy");
        _factory.Logs.Events
            .Where(e => e.Level == LogEventLevel.Warning && e.RenderMessage().Contains("Mail is not configured", StringComparison.Ordinal))
            .Select(e => e.RenderMessage())
            .Should().Equal(WarningText);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Worker_NoSenderAddress_MailStaysQueuedAndUntouched()
    {
        var recipient = Mailpit.Recipient("unconfigured");
        var id = await _factory.SendTestMailAsync(recipient, "stays", Ct);

        _factory.Time.Advance(ApiFactory.PollInterval * 2);
        _factory.Time.Advance(TimeSpan.FromHours(3));
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);

        var mail = (await _factory.FindMailAsync(id, Ct))!;
        mail.Should().BeEquivalentTo(new { Status = JobStatus.Queued, Attempts = 0, LastError = (string?)null, FinishedOn = (DateTimeOffset?)null });
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MailStatus_NoSenderAddress_ReportsNotConfigured()
    {
        var (developer, _) = await _factory.SignedInClientAsync("developer", Ct, Roles.Developer);

        var response = await developer.GetAsync("/api/mail/status", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<MailStatusInfo>(AdminUserTests.JsonOptions, Ct)).Should().Be(new MailStatusInfo(false));
    }

    // SETSRC1: the "in force" box says "not configured" and shows nothing of a server.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MailSettings_NoSenderAddress_EffectiveIsNotConfigured()
    {
        var (admin, _) = await _factory.SignedInClientAsync("unconfigured-admin", Ct, Roles.Admin);

        var settings = (await admin.GetFromJsonAsync<MailSettingsDto>("/api/admin/mail/settings", AdminUserTests.JsonOptions, Ct))!;

        settings.Effective.Should().Be(MailEffective.NotConfigured);
        settings.Source.Should().Be(MailSource.None);
        settings.ServerConfiguration.Should().BeNull();
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteNoSenderHost : IAsyncLifetime
{
    public SqliteApiFactory Factory { get; } = new() { ExtraSettings = MailUnconfiguredTests.NoSender };

    public async ValueTask InitializeAsync() => await Factory.InitializeAsync();

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
}

public sealed class PostgresNoSenderHost : IAsyncLifetime
{
    public PostgresApiFactory Factory { get; } = new() { ExtraSettings = MailUnconfiguredTests.NoSender };

    public async ValueTask InitializeAsync() => await Factory.InitializeAsync();

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
}

public sealed class SqliteMailUnconfiguredTests(SqliteNoSenderHost host) : MailUnconfiguredTests(host.Factory), IClassFixture<SqliteNoSenderHost>;

public sealed class PostgresMailUnconfiguredTests(PostgresNoSenderHost host) : MailUnconfiguredTests(host.Factory), IClassFixture<PostgresNoSenderHost>;
