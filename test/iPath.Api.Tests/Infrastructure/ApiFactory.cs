using System.Globalization;
using System.Text.Json;
using iPath.Api.Security;
using iPath.Application.Accounts;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Mail;
using iPath.Infrastructure.ApiTokens;
using iPath.Infrastructure.EmailImport;
using iPath.Infrastructure.Mail;
using iPath.Infrastructure.Persistence;
using iPath.Infrastructure.Notifications;
using iPath.Infrastructure.TaskAssignments;
using JasperFx.CommandLine;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Serilog.Core;
using Wolverine;

namespace iPath.Api.Tests.Infrastructure;

// One host per provider and test class. The "Testing" environment is not Development, so Wolverine runs in
// TypeLoadMode.Static on the committed generated code; HostTests.GeneratedCode_MatchesCommittedFiles proves that
// code is current.
public abstract class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string SenderAddress = "ipath@example.test";
    public const string PublicBaseUrl = "https://ipath.example.test/";

    // The profile fields this host requires; Specialisation is not among the defaults, so a test can tell that the
    // completeness check reads the configuration.
    public static readonly string[] RequiredProfileFields = ["FirstName", "FamilyName", "Specialisation"];

    // The job workers wait on the fake clock: a retry or a poll happens only when a test advances Time. As many
    // delays as appsettings.json has, so every index is overridden.
    public static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)];
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Heartbeat = Lease / 3;
    // Longer than the lease, so the heartbeat tests can run an attempt past its lease without reaching the timeout.
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromMinutes(30);

    // Two loops per job type in every test host, so claims race all the time, not only in the race test.
    public const int Workers = 2;

    public static readonly DateTimeOffset StartTime = new(2026, 1, 15, 9, 30, 0, TimeSpan.Zero);

    private readonly bool _ownsBackend;

    protected ApiFactory(TestBackend backend, bool ownsBackend)
    {
        Backend = backend;
        _ownsBackend = ownsBackend;
    }

    public TestBackend Backend { get; }

    // The production-environment host tests run the real Production setup; every other host is "Testing".
    protected virtual string EnvironmentName => "Testing";

    // A folder with a built UI to serve (the SPA tests); none by default.
    protected virtual string? WebRoot => null;

    // CGRACE1: a comment is a draft during its grace time and tells nobody. Ends the default grace time of everything posted so far on the fake clock and runs the
    // publication job once (the bell rows, the task completion); the number of comments it published.
    public Task<int> PublishCommentsAsync(CancellationToken ct)
    {
        Time.Advance(iPath.Application.Cases.CommentSettings.DefaultGraceTime);
        return Services.GetRequiredService<CommentPublicationJob>().RunOnceAsync(ct);
    }

    // Advanced only forward by tests, so a test reading GetUtcNow() before it acts knows the exact time.
    public FakeTimeProvider Time { get; init; } = new HookedTimeProvider(StartTime);

    public TestFaults Faults { get; } = new();

    public LogCapture Logs { get; } = new();

    public SendScripts Sends { get; } = new();

    // PUSH1: the fake sender of every host (a real push is never sent from a test).
    public FakePushSender Push { get; } = new();

    public CountingPasswordHasher Hasher => Services.GetRequiredService<CountingPasswordHasher>();

    // Identity's work factor in the test host: 1 iteration instead of 100,000, since a test needs a hash, not a slow one.
    // A test that reads the real format or cost (the volume tests) sets this.
    public bool RealPasswordHashing { get; init; }

    // ADMIN2FA1: the sensitive admin functions ask for a verified authenticator code. Off in the test host (the many tests of those functions act
    // as a plain admin session); the classes that test the guard, the enrolment and the verify call switch it on.
    public bool EnforceAdminTwoFactor { get; init; }

    public int RateLimitPermits { get; init; } = 100_000;

    public int PasswordForgotPermits { get; init; } = 100_000;

    public TimeSpan ForgotPasswordFloor { get; init; } = TimeSpan.Zero;

    // Per signed-in caller (adding a community member) and per client (the anonymous entry page); real limits only in
    // the tests of those limits.
    public int MemberLookupPermits { get; init; } = 100_000;

    public int MemberSearchPermits { get; init; } = 100_000;

    public int EntryPagePermits { get; init; } = 100_000;

    // N1a: in-app messages per sender.
    public int MessagePermits { get; init; } = 100_000;

    public int StreamOpenPermits { get; init; } = 100_000;

    public int MaxNotificationStreams { get; init; } = 500;

    // MOB1: pairing a device, per client address (the app) and per signed-in user (the code).
    public int PairingRedeemPermits { get; init; } = 100_000;

    public int PairingCreatePermits { get; init; } = 100_000;

    // FB1: feedback per user.
    public int FeedbackPermits { get; init; } = 100_000;

    // D1, the per-address sign-in limit: off in practice (every test of a class shares one client address); only the
    // throttle tests set real numbers.
    public int SignInSlowAfter { get; init; } = 100_000;

    public int SignInBlockAfter { get; init; } = 100_000;

    // The address of a proxy the host trusts for X-Forwarded-* headers; none by default.
    public string? TrustedProxy { get; init; }

    // A Google client id: the host then registers Google's real handler instead of the fake one.
    public string? GoogleClientId { get; init; }

    // GOOGLE1: the answers to "Check configuration" (no network in any host).
    public ScriptedSignInHttp SignInChecks { get; } = new();

    // The host's OpenIdConnect sign-in: on by default (the fake handler, with a fake configuration), so the provider's endpoints are
    // available; false leaves it unconfigured (the "provider not configured" case, the start answers 404).
    public bool OidcScheme { get; init; } = true;

    // GOOGLE1: the real Google and OpenID Connect handlers with no configuration at all: the providers exist only as far as the system settings (or the
    // Google client id / OIDC authority above) say. The default hosts get the fake handlers under a fake configuration instead.
    public bool RealExternalProviders { get; init; }

    // The OpenID Connect metadata of the real handler is a fixed one (no network); see OidcAuthority.
    private bool FakeGoogle => GoogleClientId is null && !RealExternalProviders;

    private bool FakeOidc => OidcAuthority is null && !RealExternalProviders && OidcScheme;

    // An OpenID Connect authority: the host then registers the real handler for the Oidc scheme instead of the fake
    // one. Its provider metadata is a fixed one for this address (no network); the start answers with a redirect to
    // https://idp.example.org/authorize, whatever the authority is.
    public string? OidcAuthority { get; init; }

    public bool OidcRequireHttpsMetadata { get; init; } = true;

    // The legacy go-live date: the takeover window ends six months later. None by default, so the cleanup leaves
    // imported accounts alone.
    public DateTimeOffset? LegacyGoLive { get; init; }

    // A port where nothing listens makes every SMTP connection fail.
    public int? SmtpPortOverride { get; init; }

    public Mailpit Mailpit => Backend.Mailpit;

    // The upload cap of the test hosts (CE1): small, so a test can go one byte over it.
    public const long MaxUploadBytes = 1024 * 1024;

    // Originals and thumbnails of this host, never the developer's own data folder.
    public string FilesRoot { get; } = Directory.CreateTempSubdirectory("ipath-files-").FullName;

    // Applied last, so a test class can add or override any setting (storage profiles, the legacy import).
    public IReadOnlyDictionary<string, string> ExtraSettings { get; init; } = new Dictionary<string, string>();

    // Applied after the test services, so it can replace any registration (the legacy image source).
    public Action<IServiceCollection>? ExtraServices { get; init; }

    public string? SkipReason => Backend.SkipReason;

    public virtual async ValueTask InitializeAsync()
    {
        // Program ends in RunJasperFxCommands, which would otherwise treat the test host's arguments as a command.
        JasperFxEnvironment.AutoStartHost = true;
        if (_ownsBackend)
        {
            await Backend.InitializeAsync();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_ownsBackend)
        {
            await Backend.DisposeAsync();
        }

        if (Directory.Exists(FilesRoot))
        {
            Directory.Delete(FilesRoot, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    public void SkipIfUnavailable() => Assert.SkipWhen(SkipReason is not null, SkipReason ?? string.Empty);

    public async Task<T> WithDbContextAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await query(db);
    }

    public async Task<TResponse> InvokeAsync<TResponse>(object message, CancellationToken ct)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<TResponse>(message, ct);
    }

    // Saves through the host's own AppDbContext, with its interceptors and job wake-up.
    public async Task SaveAsync(Action<AppDbContext> change, CancellationToken ct)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        change(db);
        await db.SaveChangesAsync(ct);
    }

    // A mail row as a worker would find it; the caller puts it into the state it needs before saving.
    public static MailMessage NewMail(string recipient, DateTimeOffset now) =>
        MailMessage.Queue(
            Guid.CreateVersion7(now),
            TestMailModel.TemplateName,
            MailLanguages.English,
            recipient,
            JsonSerializer.Serialize(new TestMailModel("Test Recipient", "stored")),
            now).Value;

    public async Task UpdateMailAsync(Guid id, Action<MailMessage> change, CancellationToken ct)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        change(await db.Set<MailMessage>().SingleAsync(m => m.Id == id, ct));
        await db.SaveChangesAsync(ct);
    }

    public async Task<Guid> SendTestMailAsync(string recipient, string message, CancellationToken ct)
    {
        var result = await InvokeAsync<Result<Guid, Error>>(new SendTestMail(recipient, "Test Recipient", message), ct);
        return result.Value;
    }

    public Task<MailMessage?> FindMailAsync(Guid id, CancellationToken ct) =>
        WithDbContextAsync(db => db.MailMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, ct));

    // Polls the mail row until the condition holds or the timeout passes, and returns the last state read.
    public async Task<MailMessage?> WaitForMailAsync(Guid id, Func<MailMessage, bool> condition, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = TimeProvider.System.GetUtcNow() + timeout;
        while (true)
        {
            var mail = await FindMailAsync(id, ct);
            if ((mail is not null && condition(mail)) || TimeProvider.System.GetUtcNow() > deadline)
            {
                return mail;
            }

            await Task.Delay(100, ct);
        }
    }

    // The web root is fixed when the application builder is created, before the test host's settings apply: put the built UI
    // into the environment object itself, which the services share.
    private void UseBuiltUi(IServiceCollection services)
    {
        if (WebRoot is not null
            && services.Last(d => d.ServiceType == typeof(IWebHostEnvironment)).ImplementationInstance is IWebHostEnvironment environment)
        {
            environment.WebRootPath = WebRoot;
            environment.WebRootFileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(WebRoot);
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var database = Backend.Database;
        builder.UseEnvironment(EnvironmentName);
        builder.UseSetting("Database:Provider", database.Provider.ToString());
        builder.UseSetting($"ConnectionStrings:{database.Provider}", database.ConnectionString);
        if (SkipReason is null)
        {
            builder.UseSetting("Mail:Host", Mailpit.Host);
            builder.UseSetting("Mail:Port", (SmtpPortOverride ?? Mailpit.SmtpHostPort).ToString(CultureInfo.InvariantCulture));
        }

        builder.UseSetting(ValueSetFixture.FolderKey, ValueSetFixture.Folder);
        builder.UseSetting("Mail:Security", "None");
        builder.UseSetting("Mail:Timeout", "00:00:10");
        builder.UseSetting("Mail:SenderAddress", SenderAddress);
        for (var i = 0; i < RetryDelays.Length; i++)
        {
            builder.UseSetting($"Jobs:Mail:RetryDelays:{i}", RetryDelays[i].ToString("c", CultureInfo.InvariantCulture));
        }

        builder.UseSetting("Jobs:Mail:PollInterval", PollInterval.ToString("c", CultureInfo.InvariantCulture));
        builder.UseSetting("Jobs:Mail:Lease", Lease.ToString("c", CultureInfo.InvariantCulture));
        builder.UseSetting("Jobs:Mail:Timeout", AttemptTimeout.ToString("c", CultureInfo.InvariantCulture));
        builder.UseSetting("Jobs:Mail:Workers", Workers.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("App:PublicBaseUrl", PublicBaseUrl);
        builder.UseSetting("Files:Root", FilesRoot);
        builder.UseSetting("Files:MaxUploadBytes", MaxUploadBytes.ToString(CultureInfo.InvariantCulture));
        for (var i = 0; i < RequiredProfileFields.Length; i++)
        {
            builder.UseSetting($"Profile:RequiredFields:{i}", RequiredProfileFields[i]);
        }

        // Every test of a class shares one client address; only the rate limit tests run with a real limit.
        builder.UseSetting("RateLimiting:Account:PermitLimit", RateLimitPermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:OwnEmail:PermitLimit", RateLimitPermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:PasswordForgot:PermitLimit", PasswordForgotPermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("Account:ForgotPasswordMinimumResponse", ForgotPasswordFloor.ToString("c", CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:MemberLookup:PermitLimit", MemberLookupPermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:MemberSearch:PermitLimit", MemberSearchPermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:EntryPage:PermitLimit", EntryPagePermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:Content:PermitLimit", EntryPagePermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:Content:SignedInPermitLimit", EntryPagePermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:Upload:PermitLimit", "100000");
        builder.UseSetting("RateLimiting:UploadChunks:PermitLimit", "100000");
        builder.UseSetting("RateLimiting:CaseAssist:PermitLimit", "100000");
        builder.UseSetting("RateLimiting:ValueSets:PermitLimit", "100000");
        builder.UseSetting("RateLimiting:Message:PermitLimit", MessagePermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:NotificationStream:PermitLimit", StreamOpenPermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("Notifications:MaxStreams", MaxNotificationStreams.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:PairingRedeem:PermitLimit", PairingRedeemPermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:PairingCreate:PermitLimit", PairingCreatePermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:PushToken:PermitLimit", "100000");

        // CR1: the room limits are real in the tests of those limits only (ExtraSettings); the fake clock never refills the sync bucket by itself.
        builder.UseSetting("RateLimiting:RoomCreate:PermitLimit", "100000");
        builder.UseSetting("RateLimiting:RoomJoin:PermitLimit", "100000");
        builder.UseSetting("RateLimiting:RoomStream:PermitLimit", "100000");
        builder.UseSetting("RateLimiting:RoomMember:PermitLimit", "100000");
        builder.UseSetting("RateLimiting:RoomSync:PermitLimit", "100000");
        builder.UseSetting("Rooms:MaxRooms", "1000");
        builder.UseSetting("Rooms:MaxStreams", "1000");
        builder.UseSetting("Rooms:SyncPerSecond", "1000");
        builder.UseSetting("Rooms:SyncBurst", "1000");
        builder.UseSetting("RateLimiting:Feedback:PermitLimit", FeedbackPermits.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("SignIn:AddressLimit:SlowAfter", SignInSlowAfter.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("SignIn:AddressLimit:BlockAfter", SignInBlockAfter.ToString(CultureInfo.InvariantCulture));
        if (TrustedProxy is not null)
        {
            builder.UseSetting("Hosting:TrustedProxies:0", TrustedProxy);
        }

        if (LegacyGoLive is { } goLive)
        {
            builder.UseSetting("LegacyImport:GoLive", goLive.ToString("O", CultureInfo.InvariantCulture));
        }

        if (GoogleClientId is not null)
        {
            builder.UseSetting("Authentication:Google:ClientId", GoogleClientId);
            builder.UseSetting("Authentication:Google:ClientSecret", "test-secret");
        }
        else if (FakeGoogle)
        {
            // The fake handler stands in for Google, the configuration makes the provider active.
            builder.UseSetting("Authentication:Google:ClientId", "fake-google-client");
            builder.UseSetting("Authentication:Google:ClientSecret", "fake-google-secret");
        }

        if (FakeOidc)
        {
            builder.UseSetting("Authentication:Oidc:Authority", "https://fake-idp.example.org");
            builder.UseSetting("Authentication:Oidc:ClientId", "fake-oidc-client");
            builder.UseSetting("Authentication:Oidc:ClientSecret", "fake-oidc-secret");
        }

        if (OidcAuthority is not null)
        {
            builder.UseSetting("Authentication:Oidc:Authority", OidcAuthority);
            builder.UseSetting("Authentication:Oidc:ClientId", "test-client-id");
            builder.UseSetting("Authentication:Oidc:ClientSecret", "test-secret");
            builder.UseSetting("Authentication:Oidc:RequireHttpsMetadata", OidcRequireHttpsMetadata.ToString(CultureInfo.InvariantCulture));
        }

        // Everything reaches the captured logs, so the log tests see whatever any level would write; the console
        // sink stays at warnings.
        builder.UseSetting("Serilog:WriteTo:0:Args:restrictedToMinimumLevel", "Warning");
        builder.UseSetting("Serilog:MinimumLevel:Default", "Verbose");
        foreach (var source in new[] { "Microsoft.AspNetCore", "Microsoft.EntityFrameworkCore", "Wolverine" })
        {
            builder.UseSetting($"Serilog:MinimumLevel:Override:{source}", "Verbose");
        }

        foreach (var (key, value) in ExtraSettings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            UseBuiltUi(services);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);

            // TASK1b: the hourly timeout timer would fire whenever a test advances the fake clock; the tests run the job (TaskTimeoutJob) by hand. One test puts the
            // timer back through ExtraServices.
            // CGRACE1: the same for the minute timer of the comment notifications (CommentPublicationJob).
            // EMAILIN1: and for the mail import timer (EmailImportHost); the tests run the runner by hand against a fake mail server.
            // TOKEN3: and for the minute flush of the API token use counters (ApiTokenUsageFlush); the tests flush by hand.
            foreach (var timer in services.Where(d => d.ServiceType == typeof(IHostedService) && (d.ImplementationType == typeof(TaskTimeoutHost) || d.ImplementationType == typeof(CommentPublicationHost) || d.ImplementationType == typeof(ApiTokenUsageHost) || d.ImplementationType == typeof(EmailImportHost))).ToList())
            {
                services.Remove(timer);
            }

            services.AddSingleton<IInterceptor>(new FaultInjectingSaveInterceptor(Faults));
            services.AddSingleton<IInterceptor>(new FaultInjectingTransactionInterceptor(Faults));
            services.AddSingleton<IInterceptor>(new FaultInjectingCommandInterceptor(Faults));
            if (!RealPasswordHashing)
            {
                services.Configure<PasswordHasherOptions>(options => options.IterationCount = 1);
            }

            if (!EnforceAdminTwoFactor)
            {
                services.RemoveAll<IAdminStepUp>();
                services.AddSingleton<IAdminStepUp, NoStepUp>();
            }

            services.AddSingleton<CountingPasswordHasher>();
            services.RemoveAll<IPasswordHasher<User>>();
            services.AddSingleton<IPasswordHasher<User>>(sp => sp.GetRequiredService<CountingPasswordHasher>());
            services.AddSingleton<ILogEventSink>(Logs);
            services.AddSingleton(Sends);
            services.AddSingleton<SmtpOutboundMail>();
            services.RemoveAll<IOutboundMail>();
            services.AddScoped<IOutboundMail, ScriptedOutboundMail>();
            services.AddSingleton<IStartupFilter, TestPeerStartupFilter>();
            services.AddHttpClient(ScriptedSignInHttp.ClientName).ConfigurePrimaryHttpMessageHandler(SignInChecks.Handler);

            // PUSH1: the fake sender takes the real one's place; the real client's handler refuses everything.
            services.RemoveAll<iPath.Application.Push.IPushSender>();
            services.AddSingleton<iPath.Application.Push.IPushSender>(Push);
            services.AddHttpClient(iPath.Infrastructure.Push.FcmPushSender.ClientName).ConfigurePrimaryHttpMessageHandler(() => new RefusingHandler());

            // The handlers are the real ones, registered by the app; the fake ones take their place (the scheme's handler type) where the host wants them.
            services.PostConfigure<AuthenticationOptions>(o =>
            {
                if (FakeGoogle)
                {
                    o.SchemeMap[LoginProviders.Google].HandlerType = typeof(FakeExternalHandler);
                }

                if (FakeOidc)
                {
                    o.SchemeMap[LoginProviders.Oidc].HandlerType = typeof(FakeExternalHandler);
                }
            });

            if (OidcAuthority is not null || RealExternalProviders)
            {
                services.PostConfigure<OpenIdConnectOptions>(LoginProviders.Oidc, o => o.ConfigurationManager =
                    new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration
                    {
                        Issuer = "https://idp.example.org",
                        AuthorizationEndpoint = "https://idp.example.org/authorize",
                        TokenEndpoint = "https://idp.example.org/token",
                    }));
            }

            ExtraServices?.Invoke(services);
        });
    }
}

// The test host's stand-in for the step-up guard: every call passes. The real guard is in force where EnforceAdminTwoFactor is set.
public sealed class NoStepUp : IAdminStepUp
{
    public Task<Result<Unit, Error>> RequireAsync(iPath.Application.Authorization.Actor actor, CancellationToken ct) =>
        Task.FromResult<Result<Unit, Error>>(Unit.Value);
}

public sealed class SqliteApiFactory : ApiFactory
{
    public SqliteApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
    {
    }

    internal SqliteApiFactory(TestBackend shared)
        : base(shared, ownsBackend: false)
    {
    }
}

public sealed class PostgresApiFactory : ApiFactory
{
    public PostgresApiFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true)
    {
    }

    internal PostgresApiFactory(TestBackend shared)
        : base(shared, ownsBackend: false)
    {
    }
}

// ADMIN2FA1: the host with the real step-up guard (the other hosts let every sensitive call pass).
public sealed class SqliteTwoFactorApiFactory : ApiFactory
{
    public SqliteTwoFactorApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        EnforceAdminTwoFactor = true;
}

public sealed class PostgresTwoFactorApiFactory : ApiFactory
{
    public PostgresTwoFactorApiFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true) =>
        EnforceAdminTwoFactor = true;
}

// For the classes that switch Mailpit's global chaos setting on: their own Mailpit, so no other class sees the refusals.
public sealed class SqliteChaosMailApiFactory()
    : ApiFactory(new TestBackend(new SqliteTestDatabase(), privateMailpit: true), ownsBackend: true);

public sealed class PostgresChaosMailApiFactory()
    : ApiFactory(new TestBackend(new PostgresTestDatabase(), privateMailpit: true), ownsBackend: true);

// The test server has no TCP peer. A request may name one in X-Test-Peer: the address the app sees as the connection's
// remote end, before any of its own middleware runs (as a proxy's or a client's address would be).
public sealed class TestPeerStartupFilter : IStartupFilter
{
    public const string Header = "X-Test-Peer";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out var peer))
            {
                context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(peer.ToString());
            }

            return nextMiddleware(context);
        });
        next(app);
    };
}
