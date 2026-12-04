using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using iPath.Api.Security;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Api.Tests.Accounts;

// A7/PW1: the password rules come from "Identity:Password" over today's defaults, the UI reads them from the API, every
// rule is configurable and only a length below 8 needs both development guards.
public abstract class PasswordRulesTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetPasswordRules_Defaults_TodaysRulesAnonymously()
    {
        using var browser = _factory.CreateBrowser();

        var rules = await browser.GetFromJsonAsync<List<PasswordRuleDto>>("/api/account/password-rules", Ct);

        rules.Should().Equal(new PasswordRuleDto("length", 10), new("upper"), new("lower"), new("digit"), new("symbol"));
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqlitePasswordRulesTests(SqliteApiFactory factory) : PasswordRulesTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresPasswordRulesTests(PostgresApiFactory factory) : PasswordRulesTests(factory), IClassFixture<PostgresApiFactory>;

// Hosts with their own rules. The provider makes no difference to the options, so Sqlite only.
public sealed class ConfiguredPasswordRulesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Host_StrongerRulesConfigured_ServedAndEnforced()
    {
        await using var factory = new RulesApiFactory(new Dictionary<string, string>
        {
            ["Identity:Password:RequiredLength"] = "14",
            ["Identity:Password:RequiredUniqueChars"] = "6",
        });
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();
        using var browser = factory.CreateBrowser();

        var rules = await browser.GetFromJsonAsync<List<PasswordRuleDto>>("/api/account/password-rules", Ct);
        await factory.OpenFrontPageRegistrationAsync();
        var shortOne = await browser.PostAsJsonAsync(
            "/api/account/register",
            new { email = Mailpit.Recipient("rules"), password = "Correct-hors1", userName = TestAccounts.NewUserName("rules"), firstName = "A", familyName = "B" },
            Ct);

        rules.Should().Equal(new PasswordRuleDto("length", 14), new("upper"), new("lower"), new("digit"), new("symbol"), new("uniqueChars", 6));
        await AccountTests.AssertProblemAsync(shortOne, HttpStatusCode.BadRequest, "Account.WeakPassword");
    }

    // The "Testing" environment is not Development, so a length below the floor never starts a host, whatever the address.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("7")]
    [InlineData("4")]
    public async Task Host_LengthBelowTheFloorOutsideDevelopment_RefusesToStart(string length)
    {
        await using var factory = new RulesApiFactory(new Dictionary<string, string>
        {
            ["Identity:Password:RequiredLength"] = length,
            ["App:PublicBaseUrl"] = "http://localhost:5173/",
        });
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();

        var start = () => factory.Services;

        start.Should().Throw<InvalidOperationException>()
            .Where(e => e.Message.Contains("RequiredLength", StringComparison.Ordinal) && e.Message.Contains("Development", StringComparison.Ordinal));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("RequiredLength", "8")]
    [InlineData("RequireDigit", "false")]
    [InlineData("RequireUppercase", "false")]
    [InlineData("RequireLowercase", "false")]
    [InlineData("RequireNonAlphanumeric", "false")]
    [InlineData("RequiredUniqueChars", "0")]
    public async Task Host_RelaxedRuleOutsideDevelopment_Starts(string field, string value)
    {
        await using var factory = new RulesApiFactory(new Dictionary<string, string> { [$"Identity:Password:{field}"] = value });
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();

        var start = () => factory.Services;

        start.Should().NotThrow();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Development", "http://localhost:5173/", 4, true)]
    [InlineData("Development", "http://127.0.0.1:5080/", 7, true)]
    [InlineData("Development", "https://ipath.example.org/", 7, false)]
    [InlineData("Development", "https://ipath.example.org/", 8, true)]
    [InlineData("Production", "http://localhost:5173/", 7, false)]
    [InlineData("Production", "http://localhost:5173/", 8, true)]
    [InlineData("Staging", "https://ipath.example.org/", 7, false)]
    [InlineData("Staging", "https://ipath.example.org/", 8, true)]
    public void Enforce_Length_BelowEightAllowedOnlyWithBothDevelopmentGuards(string environment, string baseUrl, int length, bool allowed)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:Password:RequiredLength"] = length.ToString(CultureInfo.InvariantCulture),
                ["App:PublicBaseUrl"] = baseUrl,
            })
            .Build();

        var enforce = () => PasswordRuleFloor.Enforce(new Environment(environment), configuration);

        if (allowed)
        {
            enforce.Should().NotThrow();
        }
        else
        {
            enforce.Should().Throw<InvalidOperationException>().WithMessage("*RequiredLength*minimum of 8*");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Enforce_EveryCharacterRuleOffAtLengthEightInProduction_Allowed()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:Password:RequiredLength"] = "8",
                ["Identity:Password:RequireDigit"] = "false",
                ["Identity:Password:RequireLowercase"] = "false",
                ["Identity:Password:RequireUppercase"] = "false",
                ["Identity:Password:RequireNonAlphanumeric"] = "false",
                ["Identity:Password:RequiredUniqueChars"] = "0",
                ["App:PublicBaseUrl"] = "https://ipath.example.org/",
            })
            .Build();

        var enforce = () => PasswordRuleFloor.Enforce(new Environment("Production"), configuration);

        enforce.Should().NotThrow();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void WarnIfRelaxed_SomeRulesRelaxed_OneWarningListingExactlyThose()
    {
        var logger = new ListLogger();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:Password:RequiredLength"] = "8",
                ["Identity:Password:RequireUppercase"] = "false",
                ["Identity:Password:RequireDigit"] = "true",
                ["Identity:Password:RequiredUniqueChars"] = "5",
            })
            .Build();

        PasswordRuleFloor.WarnIfRelaxed(logger, configuration);

        logger.Entries.Should().ContainSingle().Which.Should().Be((LogLevel.Warning, "Password rules are weaker than the defaults: RequiredLength=8, RequireUppercase=false"));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("20")]
    public void WarnIfRelaxed_DefaultOrStrongerRules_NoWarning(string? length)
    {
        var logger = new ListLogger();
        var settings = new Dictionary<string, string?>();
        if (length is not null)
        {
            settings["Identity:Password:RequiredLength"] = length;
        }

        PasswordRuleFloor.WarnIfRelaxed(logger, new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

        logger.Entries.Should().BeEmpty();
    }

    // Relaxed rules (length 8 only) through the real register, change and reset paths: a rule that is off no longer
    // refuses, the ones still on do.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Host_RelaxedRules_RegisterChangeAndResetAcceptWhatTheRulesAllowAndRefuseTheRest()
    {
        await using var factory = new RulesApiFactory(RelaxedToLengthOnly);
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();
        await factory.OpenFrontPageRegistrationAsync();
        using var browser = factory.CreateBrowser();
        var rules = await browser.GetFromJsonAsync<List<PasswordRuleDto>>("/api/account/password-rules", Ct);

        var refused = await Register(browser, "relaxedno", "abcdefg");
        var accepted = await Register(browser, "relaxedyes", "abcdefgh");
        var (signedIn, account) = await factory.SignedInClientAsync("relaxedchange", Ct);
        var changeRefused = await signedIn.PostAsJsonAsync("/api/account/password/change", new { CurrentPassword = account.Password, NewPassword = "abcdefg" }, Ct);
        var changeAccepted = await signedIn.PostAsJsonAsync("/api/account/password/change", new { CurrentPassword = account.Password, NewPassword = "abcdefgh" }, Ct);
        var forgetful = await factory.CreateAccountAsync("relaxedreset", Ct);
        string token;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            token = await users.GeneratePasswordResetTokenAsync((await users.FindByIdAsync(forgetful.Id.ToString()))!);
        }

        var resetRefused = await browser.PostAsJsonAsync("/api/account/password/reset", new { userId = forgetful.Id, token, newPassword = "abcdefg" }, Ct);
        var resetAccepted = await browser.PostAsJsonAsync("/api/account/password/reset", new { userId = forgetful.Id, token, newPassword = "abcdefgh" }, Ct);

        rules.Should().Equal(new PasswordRuleDto("length", 8));
        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.BadRequest, "Account.WeakPassword");
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted);
        await AccountTests.AssertProblemAsync(changeRefused, HttpStatusCode.BadRequest, "Account.WeakPassword");
        changeAccepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AccountTests.AssertProblemAsync(resetRefused, HttpStatusCode.BadRequest, "Account.WeakPassword");
        resetAccepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private static readonly Dictionary<string, string> RelaxedToLengthOnly = new()
    {
        ["Identity:Password:RequiredLength"] = "8",
        ["Identity:Password:RequireDigit"] = "false",
        ["Identity:Password:RequireLowercase"] = "false",
        ["Identity:Password:RequireUppercase"] = "false",
        ["Identity:Password:RequireNonAlphanumeric"] = "false",
        ["Identity:Password:RequiredUniqueChars"] = "1",
    };

    private static Task<HttpResponseMessage> Register(HttpClient browser, string prefix, string password) =>
        browser.PostAsJsonAsync(
            "/api/account/register",
            new { email = Mailpit.Recipient(prefix), password, userName = TestAccounts.NewUserName(prefix), firstName = "A", familyName = "B" },
            Ct);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Enforce_DefaultOrStrongerRules_AllowedEverywhere()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:Password:RequiredLength"] = "20",
                ["App:PublicBaseUrl"] = "https://ipath.example.org/",
            })
            .Build();

        var enforce = () => PasswordRuleFloor.Enforce(new Environment("Production"), configuration);

        enforce.Should().NotThrow();
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "iPath.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

// The legacy "too weak" decision runs Identity's configured validators: with a developer's weaker rules (here set on
// the options directly, since a test host is never Development) a simple legacy password is taken over at once.
public sealed class WeakRulesLegacyTakeoverTests(WeakRulesLegacyTakeoverTests.WeakRulesApiFactory factory, LegacyMySql legacy)
    : IClassFixture<WeakRulesLegacyTakeoverTests.WeakRulesApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_SimpleLegacyPasswordUnderWeakRules_TakenOverAtOnce()
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        var row = LegacyAccounts.Row("weakrules", "simple1");
        await factory.ImportAsync(legacy, Ct, row);
        using var browser = factory.CreateBrowser();

        var response = await browser.LoginAsync(row.Email, row.Password, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await factory.FindByLegacyIdAsync(row.Id, Ct)).Should().BeEquivalentTo(new { LegacyPasswordHash = (string?)null, TakenOverOn = (DateTimeOffset?)factory.Time.GetUtcNow() });
    }

    public sealed class WeakRulesApiFactory : ApiFactory
    {
        public WeakRulesApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
            ExtraServices = services => services.PostConfigure<IdentityOptions>(o =>
            {
                o.Password.RequiredLength = 4;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
            });
    }
}

public sealed class RulesApiFactory : ApiFactory
{
    public RulesApiFactory(IReadOnlyDictionary<string, string> settings)
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        ExtraSettings = settings;
}
