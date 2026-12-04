using iPath.Domain.Common;

namespace iPath.Domain.Communities;

public static class SignInProviderIds
{
    public const string Google = "google";
    public const string Oidc = "oidc";

    public static bool IsKnown(string? id) => id is Google or Oidc;
}

// What the Google block saves in one go (the secret has its own rule). Blank id and not enabled: "no settings here", the Authentication:Google configuration is used.
public sealed record GoogleSignInValues(bool Enabled, string? ClientId);

// The same for the generic OpenID Connect provider. DisplayName blank: the default ("SSO").
public sealed record OidcSignInValues(bool Enabled, string? Authority, string? ClientId, string? DisplayName);

public sealed partial class SystemSettings
{
    public const int SignInClientIdMaxLength = 200;
    public const int SignInClientSecretMaxLength = 500;
    public const int SignInAuthorityMaxLength = 500;
    public const int SignInDisplayNameMaxLength = 50;

    // What the sign-in page calls the generic provider when no name is set.
    public const string OidcDefaultDisplayName = "SSO";

    // Validated values as they will be stored, or why not. The secret is not here: see ValidateSecret and the Update methods.
    // requireHttps: an http:// authority is refused (the development flag Authentication:Oidc:RequireHttpsMetadata switches that off).
    public static Result<GoogleSignInValues, Error> ValidateGoogle(GoogleSignInValues values)
    {
        var clientId = Clean(values.ClientId);
        if (clientId is not null && !IsPlainToken(clientId, SignInClientIdMaxLength))
        {
            return SignInProviderErrors.ClientId;
        }

        return new GoogleSignInValues(values.Enabled, clientId);
    }

    public static Result<OidcSignInValues, Error> ValidateOidc(OidcSignInValues values, bool requireHttps)
    {
        var clientId = Clean(values.ClientId);
        var authority = Clean(values.Authority);
        var displayName = Clean(values.DisplayName);
        if (clientId is not null && !IsPlainToken(clientId, SignInClientIdMaxLength))
        {
            return SignInProviderErrors.ClientId;
        }

        if (authority is not null && !IsValidAuthority(authority, requireHttps))
        {
            return SignInProviderErrors.Authority;
        }

        if (displayName?.Length > SignInDisplayNameMaxLength)
        {
            return SignInProviderErrors.DisplayName;
        }

        return new OidcSignInValues(values.Enabled, authority, clientId, displayName);
    }

    // The secret: absent keeps the stored one, a text replaces it; both a text and a clear is an error. Printable characters without blanks.
    public static Result<string?, Error> ValidateSecret(string? secret, bool clear)
    {
        if (clear && secret is not null)
        {
            return SignInProviderErrors.SecretBoth;
        }

        if (secret is null)
        {
            return (string?)null;
        }

        return IsPlainToken(secret, SignInClientSecretMaxLength) ? secret : SignInProviderErrors.ClientSecret;
    }

    // Switched on needs everything the provider needs: the stored secret stays valid, a clear removes it.
    public Error? IncompleteGoogle(GoogleSignInValues values, bool newSecret, bool clearSecret) =>
        values.Enabled && (values.ClientId is null || !HasSecretAfter(Settings.GoogleClientSecretProtected, newSecret, clearSecret)) ? SignInProviderErrors.Incomplete : null;

    public Error? IncompleteOidc(OidcSignInValues values, bool newSecret, bool clearSecret) =>
        values.Enabled && (values.Authority is null || values.ClientId is null || !HasSecretAfter(Settings.OidcClientSecretProtected, newSecret, clearSecret))
            ? SignInProviderErrors.Incomplete
            : null;

    // A stored secret goes to the server named by the authority, as this client: a change of either must come with a new secret or a clear, or the old
    // secret would be paired with a server the admin chose later (the rule of the mail password).
    public bool ChangesRouteOfStoredGoogleSecret(GoogleSignInValues values) =>
        Settings.GoogleClientSecretProtected is not null && Settings.GoogleClientId != values.ClientId;

    public bool ChangesRouteOfStoredOidcSecret(OidcSignInValues values) =>
        Settings.OidcClientSecretProtected is not null && (Settings.OidcClientId != values.ClientId || Settings.OidcAuthority != values.Authority);

    // newProtected: the Data Protection output of a new secret; clearSecret drops it; neither keeps the stored one.
    // The audit entry names the fields and never a value.
    public void UpdateGoogle(GoogleSignInValues values, string? newProtected, bool clearSecret, DateTimeOffset now)
    {
        var changed = new List<string>();
        Track(changed, "Enabled", Settings.GoogleEnabled, values.Enabled);
        Track(changed, "ClientId", Settings.GoogleClientId, values.ClientId);
        var (secret, setOn) = NextSecret(changed, Settings.GoogleClientSecretProtected, Settings.GoogleSecretSetOn, newProtected, clearSecret, now);
        if (changed.Count == 0)
        {
            return;
        }

        Raise(new SignInProviderChanged(SignInProviderIds.Google, changed, values.Enabled, now));
        Settings = Settings with
        {
            GoogleEnabled = values.Enabled,
            GoogleClientId = values.ClientId,
            GoogleClientSecretProtected = secret,
            GoogleSecretSetOn = setOn,
        };
    }

    public void UpdateOidc(OidcSignInValues values, string? newProtected, bool clearSecret, DateTimeOffset now)
    {
        var changed = new List<string>();
        Track(changed, "Enabled", Settings.OidcEnabled, values.Enabled);
        Track(changed, "Authority", Settings.OidcAuthority, values.Authority);
        Track(changed, "ClientId", Settings.OidcClientId, values.ClientId);
        Track(changed, "DisplayName", Settings.OidcDisplayName, values.DisplayName);
        var (secret, setOn) = NextSecret(changed, Settings.OidcClientSecretProtected, Settings.OidcSecretSetOn, newProtected, clearSecret, now);
        if (changed.Count == 0)
        {
            return;
        }

        Raise(new SignInProviderChanged(SignInProviderIds.Oidc, changed, values.Enabled, now));
        Settings = Settings with
        {
            OidcEnabled = values.Enabled,
            OidcAuthority = values.Authority,
            OidcClientId = values.ClientId,
            OidcDisplayName = values.DisplayName,
            OidcClientSecretProtected = secret,
            OidcSecretSetOn = setOn,
        };
    }

    private static bool HasSecretAfter(string? stored, bool newSecret, bool clearSecret) => newSecret || (stored is not null && !clearSecret);

    private static (string? Secret, DateTimeOffset? SetOn) NextSecret(List<string> changed, string? stored, DateTimeOffset? setOn, string? newProtected, bool clear, DateTimeOffset now)
    {
        if (newProtected is not null)
        {
            changed.Add("Secret");
            return (newProtected, now);
        }

        if (clear && stored is not null)
        {
            changed.Add("Secret");
            return (null, null);
        }

        return (stored, setOn);
    }

    private static bool IsPlainToken(string text, int maxLength) => text.Length <= maxLength && text.All(c => c is > ' ' and < '\u007f');

    private static bool IsValidAuthority(string text, bool requireHttps)
    {
        if (text.Length > SignInAuthorityMaxLength || !Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var secure = uri.Scheme == Uri.UriSchemeHttps;
        return (secure || (uri.Scheme == Uri.UriSchemeHttp && !requireHttps))
            && uri.Host.Length > 0
            && uri.UserInfo.Length == 0
            && uri.Query.Length == 0
            && uri.Fragment.Length == 0;
    }
}

public static class SignInProviderErrors
{
    public static readonly Error ClientId = Error.Validation("Auth.ProviderClientId", "clientId", $"The client id must be 1 to {SystemSettings.SignInClientIdMaxLength} visible characters without blanks.");

    public static readonly Error ClientSecret = Error.Validation("Auth.ProviderClientSecret", "clientSecret", $"The client secret must be 1 to {SystemSettings.SignInClientSecretMaxLength} visible characters without blanks.");

    public static readonly Error SecretBoth = Error.Validation("Auth.ProviderSecretBoth", "clientSecret", "Send a new secret or clear it, not both.");

    public static readonly Error SecretRequired = Error.Validation("Auth.ProviderSecretRequired", "clientSecret", "The client id or the authority changed: enter the secret again (or remove it), it is not carried to another client or server.");

    public static readonly Error Authority = Error.Validation("Auth.ProviderAuthority", "authority", "The authority must be an https:// address without user name, query or fragment (http:// only where the server's development setting allows it).");

    public static readonly Error DisplayName = Error.Validation("Auth.ProviderDisplayName", "displayName", $"The name must not be longer than {SystemSettings.SignInDisplayNameMaxLength} characters.");

    public static readonly Error Incomplete = Error.Validation("Auth.ProviderIncomplete", "enabled", "Switching the provider on needs the client id, the secret and (OpenID Connect) the authority.");

    public static readonly Error UnknownProvider = Error.NotFound("Auth.ProviderUnknown", "There is no such sign-in provider.");

    public static readonly Error NotConfigured = Error.Conflict("Auth.ProviderNotConfigured", "This provider has no settings to check: enter them (or set the configuration) first.");
}
