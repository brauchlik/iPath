using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Mail;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Mail;

// SETSRC1: the read-only "in force" box of the mail settings. It comes from the sender's own decision (OutgoingMailSource), follows the source
// (server configuration, admin page, server configuration again) and never carries a secret. The server configuration of this host holds a fake password.
public abstract class MailEffectiveTests(ApiFactory factory)
{
    private const string ConfiguredPassword = "Fake-Env-Secret-4K2m!";
    private const string PagePassword = "Fake-Page-Secret-8R5t!";
    private const string ConfiguredUser = "env-user@example.test";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static IReadOnlyDictionary<string, string> WithPassword { get; } = new Dictionary<string, string>
    {
        ["Mail:Password"] = ConfiguredPassword,
        ["Mail:Username"] = ConfiguredUser,
    };

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Effective_ServerConfiguration_ThenPage_ThenServerConfiguration_NeverASecret()
    {
        var admin = (await _factory.SignedInClientAsync("effective", Ct, Roles.Admin)).Client;
        var bodies = new List<string>();
        try
        {
            var first = await admin.GetStringAsync("/api/admin/mail/settings", Ct);
            bodies.Add(first);
            var start = await ReadAsync(admin);
            start.Source.Should().Be(MailSource.Configuration);
            start.ServerConfiguration.Should().BeEquivalentTo(start.Effective);
            start.Effective.Should().BeEquivalentTo(new { Source = MailSource.Configuration, Host = _factory.Mailpit.Host, UserName = ConfiguredUser, FromAddress = ApiFactory.SenderAddress, PasswordSet = true });

            var saved = await admin.PutAsJsonAsync("/api/admin/mail/settings", new
            {
                version = start.Version,
                host = "smtp.page.example.org",
                port = 587,
                security = "StartTls",
                userName = "page-user",
                fromAddress = "page@example.org",
                fromName = (string?)null,
                replyTo = (string?)null,
                password = PagePassword,
                clearPassword = false,
            }, Ct);
            bodies.Add(await saved.Content.ReadAsStringAsync(Ct));
            saved.StatusCode.Should().Be(HttpStatusCode.OK, bodies[^1]);
            var page = (await saved.Content.ReadFromJsonAsync<MailSettingsDto>(AdminUserTests.JsonOptions, Ct))!;
            page.ServerConfiguration.Should().BeEquivalentTo(new { Source = MailSource.Configuration, Host = _factory.Mailpit.Host, UserName = ConfiguredUser, PasswordSet = true }, "what removing the page values falls back to");
            page.Effective.Should().BeEquivalentTo(new { Source = MailSource.Settings, Host = "smtp.page.example.org", Port = 587, Security = "StartTls", UserName = "page-user", FromAddress = "page@example.org", PasswordSet = true });
            bodies.Add(await admin.GetStringAsync("/api/admin/mail/settings", Ct));
            (await ReadAsync(admin)).Effective.Source.Should().Be(MailSource.Settings, "a read after the save agrees with the answer of the save");

            var removed = await admin.PutAsJsonAsync("/api/admin/mail/settings", new
            {
                version = page.Version,
                host = (string?)null,
                port = (int?)null,
                security = (string?)null,
                userName = (string?)null,
                fromAddress = (string?)null,
                fromName = (string?)null,
                replyTo = (string?)null,
                password = (string?)null,
                clearPassword = true,
            }, Ct);
            bodies.Add(await removed.Content.ReadAsStringAsync(Ct));
            removed.StatusCode.Should().Be(HttpStatusCode.OK, bodies[^1]);
            var back = await ReadAsync(admin);
            back.Effective.Should().BeEquivalentTo(new { Source = MailSource.Configuration, Host = _factory.Mailpit.Host, UserName = ConfiguredUser, PasswordSet = true });
            back.PasswordSet.Should().BeFalse("the removal dropped the stored page password, not only the host (the Effective password is the server's)");
            bodies.Add(await admin.GetStringAsync("/api/admin/mail/settings", Ct));

            bodies.Should().NotContain(b => b.Contains(ConfiguredPassword, StringComparison.Ordinal) || b.Contains(PagePassword, StringComparison.Ordinal), "no response carries a password, from the page or from the server");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    // M6 and the view: a page server whose stored password cannot be read means "not configured", never a fall back to the server configuration.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Effective_StoredPasswordCannotBeRead_NotConfigured_ServerConfigurationStillListedAsTheWayBack()
    {
        var admin = (await _factory.SignedInClientAsync("effective-lost", Ct, Roles.Admin)).Client;
        try
        {
            var start = await ReadAsync(admin);
            (await SaveAsync(admin, start.Version, _factory.Mailpit.Host, "lost@example.test", PagePassword)).StatusCode.Should().Be(HttpStatusCode.OK);
            await _factory.WithDbContextAsync(db => db.Database.IsNpgsql()
                ? db.Database.ExecuteSqlRawAsync("UPDATE system_settings SET settings = jsonb_set(settings::jsonb, '{{MailPasswordProtected}}', '\"damaged\"')", Ct)
                : db.Database.ExecuteSqlRawAsync("UPDATE SystemSettings SET Settings = json_set(Settings, '$.MailPasswordProtected', 'damaged')", Ct));

            var lost = await ReadAsync(admin);

            lost.Should().BeEquivalentTo(new { PasswordSet = true, PasswordUnreadable = true, Source = MailSource.None });
            lost.Effective.Should().Be(MailEffective.NotConfigured);
            lost.ServerConfiguration.Should().BeEquivalentTo(new { Source = MailSource.Configuration, Host = _factory.Mailpit.Host, PasswordSet = true });
            (await admin.GetStringAsync("/api/admin/mail/settings", Ct)).Should().NotContain(ConfiguredPassword).And.NotContain(PagePassword).And.NotContain("damaged");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    // The resolver ignores page values without a host: a stored password alone changes nothing about the source (and the server's password stays out of the body).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Effective_PasswordStoredButNoHost_StaysTheServerConfiguration()
    {
        var admin = (await _factory.SignedInClientAsync("effective-nohost", Ct, Roles.Admin)).Client;
        try
        {
            var saved = await SaveAsync(admin, (await ReadAsync(admin)).Version, null, null, PagePassword);
            var body = await saved.Content.ReadAsStringAsync(Ct);
            saved.StatusCode.Should().Be(HttpStatusCode.OK, body);

            var read = await ReadAsync(admin);

            read.Should().BeEquivalentTo(new { Host = (string?)null, PasswordSet = true, Source = MailSource.Configuration });
            read.Effective.Should().BeEquivalentTo(new { Source = MailSource.Configuration, Host = _factory.Mailpit.Host, UserName = ConfiguredUser, PasswordSet = true });
            var all = body + await admin.GetStringAsync("/api/admin/mail/settings", Ct);
            all.Should().NotContain(ConfiguredPassword).And.NotContain(PagePassword);
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Effective_OnlyTheSystemAdminReadsIt()
    {
        var (consultant, _) = await _factory.SignedInClientAsync("effective-no", Ct);

        (await consultant.GetAsync("/api/admin/mail/settings", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _factory.CreateClient().GetAsync("/api/admin/mail/settings", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private Task<HttpResponseMessage> SaveAsync(HttpClient admin, string version, string? host, string? from, string? password) =>
        admin.PutAsJsonAsync("/api/admin/mail/settings", new
        {
            version,
            host,
            port = host is null ? (int?)null : _factory.Mailpit.SmtpHostPort,
            security = host is null ? (string?)null : "None",
            userName = (string?)null,
            fromAddress = from,
            fromName = (string?)null,
            replyTo = (string?)null,
            password,
            clearPassword = false,
        }, Ct);

    // Back to what the shared host started with: nothing stored.
    private async Task ResetAsync(HttpClient admin)
    {
        var row = await ReadAsync(admin);
        if (row.Host is not null || row.PasswordSet)
        {
            await admin.PutAsJsonAsync("/api/admin/mail/settings", new { version = row.Version, host = (string?)null, port = (int?)null, security = (string?)null, userName = (string?)null, fromAddress = (string?)null, fromName = (string?)null, replyTo = (string?)null, password = (string?)null, clearPassword = true }, Ct);
        }
    }

    private static async Task<MailSettingsDto> ReadAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<MailSettingsDto>("/api/admin/mail/settings", AdminUserTests.JsonOptions, Ct))!;

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteEffectiveMailHost : IAsyncLifetime
{
    public SqliteApiFactory Factory { get; } = new() { ExtraSettings = MailEffectiveTests.WithPassword };

    public async ValueTask InitializeAsync() => await Factory.InitializeAsync();

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
}

public sealed class PostgresEffectiveMailHost : IAsyncLifetime
{
    public PostgresApiFactory Factory { get; } = new() { ExtraSettings = MailEffectiveTests.WithPassword };

    public async ValueTask InitializeAsync() => await Factory.InitializeAsync();

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
}

public sealed class SqliteMailEffectiveTests(SqliteEffectiveMailHost host) : MailEffectiveTests(host.Factory), IClassFixture<SqliteEffectiveMailHost>;

public sealed class PostgresMailEffectiveTests(PostgresEffectiveMailHost host) : MailEffectiveTests(host.Factory), IClassFixture<PostgresEffectiveMailHost>;
