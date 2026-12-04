using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Mail;
using iPath.Application.SignIn;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace iPath.Api.Security;

// GOOGLE1: what the Google and OpenID Connect sign-ins are right now. The handlers are registered once at startup, always; whether a provider is offered and
// which client id, secret and authority its handler uses is decided here, from the system settings (else the Authentication:* configuration, see
// SignInProviderResolver), so a change takes effect without a restart:
// - the scheme provider (DynamicAuthenticationSchemeProvider) asks this catalog on every request and hides a provider that is not active;
// - the options of a handler are built from the catalog (SignInProviderOptions) and thrown away (the options cache of the scheme is cleared) when the values change.
// The snapshot is kept for MaxAge and dropped at once by Invalidate, which the save endpoints call after the settings are committed. One process (ADR 0001):
// another instance would pick a change up after MaxAge. A database that cannot be read keeps the last snapshot (or, before the first one, the configuration alone)
// and retries soon: a failing read must not turn every request into a 500.
public sealed class SignInProviderCatalog(
    IServiceScopeFactory scopes,
    ISecretProtector protector,
    ISignInConfiguration configuration,
    IOptionsMonitorCache<GoogleOptions> googleOptions,
    IOptionsMonitorCache<OpenIdConnectOptions> oidcOptions,
    ILogger<SignInProviderCatalog> logger)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Snapshot? _current;
    private long _validUntil;
    private long _epoch;

    private sealed record Snapshot(EffectiveProvider Google, EffectiveProvider Oidc);

    public async ValueTask<EffectiveProvider> GetAsync(string id, CancellationToken ct = default)
    {
        var snapshot = _current;
        if (snapshot is null || Environment.TickCount64 >= Interlocked.Read(ref _validUntil))
        {
            snapshot = await RefreshAsync(ct);
        }

        return id == SignInProviderIds.Google ? snapshot.Google : snapshot.Oidc;
    }

    // The last loaded values, for building a handler's options (synchronous; the scheme provider has loaded them just before the handler is asked for).
    public EffectiveProvider Current(string id) => id == SignInProviderIds.Google
        ? _current?.Google ?? EffectiveProvider.Off(id)
        : _current?.Oidc ?? EffectiveProvider.Off(id);

    // The settings changed: the next request reads them again.
    public void Invalidate()
    {
        Interlocked.Increment(ref _epoch);
        Interlocked.Exchange(ref _validUntil, 0);
    }

    private async Task<Snapshot> RefreshAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_current is { } fresh && Environment.TickCount64 < Interlocked.Read(ref _validUntil))
            {
                return fresh;
            }

            var epoch = Interlocked.Read(ref _epoch);
            SystemSettingsData? settings = null;
            var failed = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                settings = (await scope.ServiceProvider.GetRequiredService<IAppDbContext>().SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.Settings;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed = true;
                logger.LogWarning(e, "The sign-in provider settings could not be read; the last known values stay in force");
            }

            if (failed && _current is { } last)
            {
                Interlocked.Exchange(ref _validUntil, Environment.TickCount64 + (long)RetryAfterFailure.TotalMilliseconds);
                return last;
            }

            var next = new Snapshot(
                SignInProviderResolver.Resolve(SignInProviderIds.Google, settings, protector, configuration),
                SignInProviderResolver.Resolve(SignInProviderIds.Oidc, settings, protector, configuration));
            if (_current is null || _current.Google != next.Google)
            {
                googleOptions.Clear();
            }

            if (_current is null || _current.Oidc != next.Oidc)
            {
                oidcOptions.Clear();
            }

            _current = next;

            // A change committed while this read ran leaves the snapshot stale at once, so the next request reads again.
            var age = failed ? RetryAfterFailure : MaxAge;
            Interlocked.Exchange(ref _validUntil, epoch == Interlocked.Read(ref _epoch) ? Environment.TickCount64 + (long)age.TotalMilliseconds : 0);
            return next;
        }
        finally
        {
            _gate.Release();
        }
    }
}

// The scheme provider of the host: the Google and OpenID Connect schemes exist only while the catalog says the provider is active (the handlers are
// registered either way). A hidden scheme answers no callback, no challenge and no entry in the sign-in page's list; the OpenID Connect scheme carries the
// display name of the settings.
public sealed class DynamicAuthenticationSchemeProvider(IOptions<AuthenticationOptions> options, SignInProviderCatalog catalog) : AuthenticationSchemeProvider(options)
{
    private static readonly string[] Dynamic = [LoginProviders.Google, LoginProviders.Oidc];

    public override async Task<AuthenticationScheme?> GetSchemeAsync(string name)
    {
        var scheme = await base.GetSchemeAsync(name);
        return scheme is null || !Dynamic.Contains(name) ? scheme : await VisibleAsync(scheme);
    }

    public override async Task<IEnumerable<AuthenticationScheme>> GetAllSchemesAsync()
    {
        var visible = new List<AuthenticationScheme>();
        foreach (var scheme in await base.GetAllSchemesAsync())
        {
            if (!Dynamic.Contains(scheme.Name) || await VisibleAsync(scheme) is not null)
            {
                visible.Add(scheme);
            }
        }

        return visible;
    }

    public override async Task<IEnumerable<AuthenticationScheme>> GetRequestHandlerSchemesAsync()
    {
        var visible = new List<AuthenticationScheme>();
        foreach (var scheme in await base.GetRequestHandlerSchemesAsync())
        {
            if (!Dynamic.Contains(scheme.Name) || await VisibleAsync(scheme) is not null)
            {
                visible.Add(scheme);
            }
        }

        return visible;
    }

    private async Task<AuthenticationScheme?> VisibleAsync(AuthenticationScheme scheme)
    {
        var provider = await catalog.GetAsync(scheme.Name == LoginProviders.Google ? SignInProviderIds.Google : SignInProviderIds.Oidc);
        return provider.Active ? new AuthenticationScheme(scheme.Name, provider.DisplayName, scheme.HandlerType) : null;
    }
}

// The handlers' options, built from the catalog (so they are rebuilt, from new values, after the catalog cleared the options cache).
public static class SignInProviderOptions
{
    public static void Configure(IServiceCollection services)
    {
        services.AddOptions<GoogleOptions>(GoogleDefaults.AuthenticationScheme).Configure<SignInProviderCatalog>((o, catalog) =>
        {
            var provider = catalog.Current(SignInProviderIds.Google);
            AuthenticationSetup.ConfigureGoogle(o, provider.ClientId ?? string.Empty, provider.ClientSecret ?? string.Empty);
        });
        services.AddOptions<OpenIdConnectOptions>(LoginProviders.Oidc).Configure<SignInProviderCatalog>((o, catalog) =>
        {
            var provider = catalog.Current(SignInProviderIds.Oidc);
            AuthenticationSetup.ConfigureOidc(o, provider.Authority ?? string.Empty, provider.ClientId ?? string.Empty, provider.ClientSecret ?? string.Empty, provider.RequireHttps);
        });
    }
}

// The Authentication:* configuration as the fallback source (read on every call: the configuration may reload).
public sealed class ConfigurationSignIn(IConfiguration configuration) : ISignInConfiguration
{
    public ConfiguredProvider Google => Read("Authentication:Google");

    public ConfiguredProvider Oidc => Read("Authentication:Oidc");

    public bool RequireHttpsMetadata => configuration.GetValue("Authentication:Oidc:RequireHttpsMetadata", true);

    private ConfiguredProvider Read(string section) => new(
        configuration[$"{section}:ClientId"],
        configuration[$"{section}:ClientSecret"],
        configuration[$"{section}:Authority"],
        configuration[$"{section}:DisplayName"]);
}
