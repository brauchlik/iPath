using iPath.Application.Mail;
using iPath.Domain.Communities;

namespace iPath.Application.SignIn;

public enum SignInSource
{
    None,
    Settings,
    Configuration,
}

// The Authentication:Google:* and Authentication:Oidc:* values of the server's own configuration (the environment): the fallback when the system settings
// hold nothing for a provider, so an install made before GOOGLE1 keeps working untouched.
public sealed record ConfiguredProvider(string? ClientId, string? ClientSecret, string? Authority, string? DisplayName)
{
    public static readonly ConfiguredProvider Empty = new(null, null, null, null);

    // The generated print of a record would list the secret.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("ClientId = ").Append(ClientId);
        return true;
    }
}

public interface ISignInConfiguration
{
    ConfiguredProvider Google { get; }

    ConfiguredProvider Oidc { get; }

    // Authentication:Oidc:RequireHttpsMetadata (default true): the existing development flag that allows an http:// authority.
    bool RequireHttpsMetadata { get; }
}

// What one provider is, right now: where the values come from, whether the sign-in page offers it, and the values themselves (for the handler's options).
// Active: Source is Settings (switched on, secret readable) or Configuration. Authority and DisplayName are the OpenID Connect ones.
public sealed record EffectiveProvider(
    string Id,
    SignInSource Source,
    bool Active,
    bool SecretUnreadable,
    string? ClientId,
    string? ClientSecret,
    string? Authority,
    string DisplayName,
    bool RequireHttps)
{
    public static EffectiveProvider Off(string id) => new(id, SignInSource.None, false, false, null, null, null, DisplayNameOf(id, null), true);

    public static string DisplayNameOf(string id, string? name) => id == SignInProviderIds.Google ? "Google" : name ?? SystemSettings.OidcDefaultDisplayName;

    // The generated print of a record would list the secret.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Source = ").Append(Source).Append(", Active = ").Append(Active);
        return true;
    }
}

// One rule for both the settings page and the live sign-in: the settings win once they hold anything for the provider (a switched-off provider stays
// off, the configuration does not take over); empty settings fall back to the configuration; a secret that cannot be read (the key ring is gone) is "not
// active", never a sign-in with a wrong secret.
public static class SignInProviderResolver
{
    public static EffectiveProvider Resolve(string id, SystemSettingsData? settings, ISecretProtector protector, ISignInConfiguration configuration)
    {
        var google = id == SignInProviderIds.Google;
        var s = settings ?? new SystemSettingsData();
        var enabled = google ? s.GoogleEnabled : s.OidcEnabled;
        var clientId = google ? s.GoogleClientId : s.OidcClientId;
        var authority = google ? null : s.OidcAuthority;
        var displayName = google ? null : s.OidcDisplayName;
        var stored = google ? s.GoogleClientSecretProtected : s.OidcClientSecretProtected;
        var requireHttps = configuration.RequireHttpsMetadata;
        if (enabled || clientId is not null || authority is not null || stored is not null)
        {
            string? secret = null;
            var unreadable = false;
            if (stored is not null)
            {
                secret = protector.Unprotect(stored);
                unreadable = secret is null;
            }

            var complete = clientId is not null && secret is not null && (google || authority is not null);
            var source = enabled && !complete ? SignInSource.None : SignInSource.Settings;
            return new EffectiveProvider(id, source, enabled && complete, unreadable, clientId, secret, authority, EffectiveProvider.DisplayNameOf(id, displayName), requireHttps);
        }

        var configured = google ? configuration.Google : configuration.Oidc;
        if (!string.IsNullOrEmpty(configured.ClientId) && !string.IsNullOrEmpty(configured.ClientSecret) && (google || !string.IsNullOrEmpty(configured.Authority)))
        {
            return new EffectiveProvider(
                id, SignInSource.Configuration, true, false, configured.ClientId, configured.ClientSecret, google ? null : configured.Authority,
                EffectiveProvider.DisplayNameOf(id, string.IsNullOrWhiteSpace(configured.DisplayName) ? null : configured.DisplayName), requireHttps);
        }

        return EffectiveProvider.Off(id) with { RequireHttps = requireHttps };
    }
}
