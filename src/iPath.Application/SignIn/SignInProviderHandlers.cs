using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.SignIn;

// GOOGLE1. System admins only. Nothing here returns a secret or the stored (protected) value: the DTO has no field for it.
// Authority and DisplayName are the OpenID Connect ones (null for Google). RedirectUri: what the admin registers at the provider.
public sealed record SignInProviderDto(
    string Id,
    bool Enabled,
    string? ClientId,
    string? Authority,
    string? DisplayName,
    bool SecretSet,
    DateTimeOffset? SecretSetOn,
    bool SecretUnreadable,
    SignInSource Source,
    bool Active,
    string RedirectUri,
    SignInEffective Effective);

// SETSRC1: what the sign-in uses right now, from the same resolver as the live sign-in (SignInProviderResolver): the source and the non-secret values. The secret is only "set".
public sealed record SignInEffective(SignInSource Source, bool Active, string? ClientId, string? Authority, string? DisplayName, bool SecretSet)
{
    public static SignInEffective Of(EffectiveProvider provider) => provider.Source == SignInSource.None
        ? new SignInEffective(SignInSource.None, false, null, null, null, false)
        : new SignInEffective(provider.Source, provider.Active, provider.ClientId, provider.Authority, provider.DisplayName, !string.IsNullOrEmpty(provider.ClientSecret));
}

public sealed record SignInProvidersDto(SignInProviderDto Google, SignInProviderDto Oidc, string Version)
{
    public static SignInProvidersDto Of(SystemSettings? row, ISecretProtector protector, ISignInConfiguration configuration, AccountSettings account)
    {
        var settings = (row ?? SystemSettings.CreateDefaults()).Settings;
        var google = SignInProviderResolver.Resolve(SignInProviderIds.Google, settings, protector, configuration);
        var oidc = SignInProviderResolver.Resolve(SignInProviderIds.Oidc, settings, protector, configuration);
        return new SignInProvidersDto(
            new SignInProviderDto(
                SignInProviderIds.Google,
                settings.GoogleEnabled,
                settings.GoogleClientId,
                null,
                null,
                settings.GoogleClientSecretProtected is not null,
                settings.GoogleSecretSetOn,
                settings.GoogleClientSecretProtected is not null && protector.Unprotect(settings.GoogleClientSecretProtected) is null,
                google.Source,
                google.Active,
                RedirectUri(account, SignInProviderIds.Google),
                SignInEffective.Of(google)),
            new SignInProviderDto(
                SignInProviderIds.Oidc,
                settings.OidcEnabled,
                settings.OidcClientId,
                settings.OidcAuthority,
                settings.OidcDisplayName,
                settings.OidcClientSecretProtected is not null,
                settings.OidcSecretSetOn,
                settings.OidcClientSecretProtected is not null && protector.Unprotect(settings.OidcClientSecretProtected) is null,
                oidc.Source,
                oidc.Active,
                RedirectUri(account, SignInProviderIds.Oidc),
                SignInEffective.Of(oidc)),
            (row ?? SystemSettings.CreateDefaults()).Version);
    }

    // The address the provider sends the browser back to (the handlers' callback path, under the public base address).
    public static string RedirectUri(AccountSettings account, string provider) => new Uri(account.PublicBaseUrl, $"api/account/{provider}/signin").ToString();
}

public sealed record GetSignInProviders : IQuery<Result<SignInProvidersDto, Error>>;

public static class GetSignInProvidersHandler
{
    public static async Task<Result<SignInProvidersDto, Error>> Handle(
        GetSignInProviders query,
        IAuthorizer authorizer,
        IAppDbContext db,
        ISecretProtector protector,
        ISignInConfiguration configuration,
        AccountSettings account,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageSignInProviders, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return SignInProvidersDto.Of(await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct), protector, configuration, account);
    }
}

// One request per Save of a provider's block: every field present (null = empty), the version of the read. ClientSecret: null keeps the stored one, a text
// replaces it; ClearSecret drops it.
public sealed record SaveGoogleSignIn(string? Version, GoogleSignInValues Values, string? ClientSecret, bool ClearSecret)
{
    // The generated print of a record would list the secret.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version);
        return true;
    }
}

public sealed record SaveOidcSignIn(string? Version, OidcSignInValues Values, string? ClientSecret, bool ClearSecret)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version);
        return true;
    }
}

public static class SaveSignInProviderHandler
{
    public static async Task<Result<SignInProvidersDto, Error>> Handle(
        SaveGoogleSignIn command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        ISecretProtector protector,
        ISignInConfiguration configuration,
        AccountSettings account,
        IOperationClock clock,
        CancellationToken ct)
    {
        var opened = await OpenAsync(command.Version, authorizer, stepUp, db, ct);
        if (opened.IsFailure)
        {
            return opened.Error;
        }

        var (row, isNew) = opened.Value;
        var values = SystemSettings.ValidateGoogle(command.Values);
        var secret = SystemSettings.ValidateSecret(command.ClientSecret, command.ClearSecret);
        var refusal = values.IsFailure ? values.Error
            : secret.IsFailure ? secret.Error
            : row.IncompleteGoogle(values.Value, secret.Value is not null, command.ClearSecret) is { } incomplete ? incomplete
            : row.ChangesRouteOfStoredGoogleSecret(values.Value) && secret.Value is null && !command.ClearSecret ? SignInProviderErrors.SecretRequired
            : null;
        if (refusal is not null)
        {
            return refusal;
        }

        row.UpdateGoogle(values.Value, secret.Value is { } plain ? protector.Protect(plain) : null, command.ClearSecret, clock.UtcNow);
        return Finish(row, isNew, db, protector, configuration, account, clock);
    }

    public static async Task<Result<SignInProvidersDto, Error>> Handle(
        SaveOidcSignIn command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        ISecretProtector protector,
        ISignInConfiguration configuration,
        AccountSettings account,
        IOperationClock clock,
        CancellationToken ct)
    {
        var opened = await OpenAsync(command.Version, authorizer, stepUp, db, ct);
        if (opened.IsFailure)
        {
            return opened.Error;
        }

        var (row, isNew) = opened.Value;
        var values = SystemSettings.ValidateOidc(command.Values, configuration.RequireHttpsMetadata);
        var secret = SystemSettings.ValidateSecret(command.ClientSecret, command.ClearSecret);
        var refusal = values.IsFailure ? values.Error
            : secret.IsFailure ? secret.Error
            : row.IncompleteOidc(values.Value, secret.Value is not null, command.ClearSecret) is { } incomplete ? incomplete
            : row.ChangesRouteOfStoredOidcSecret(values.Value) && secret.Value is null && !command.ClearSecret ? SignInProviderErrors.SecretRequired
            : null;
        if (refusal is not null)
        {
            return refusal;
        }

        row.UpdateOidc(values.Value, secret.Value is { } plain ? protector.Protect(plain) : null, command.ClearSecret, clock.UtcNow);
        return Finish(row, isNew, db, protector, configuration, account, clock);
    }

    // The authorizer, the step-up guard (ADMIN2FA1: who may sign in decides who gets into the system, so saving is a sensitive function; reading stays
    // free) and the version token, in the order of the mail settings. Nothing is saved on any refusal.
    private static async Task<Result<(SystemSettings Row, bool IsNew), Error>> OpenAsync(string? version, IAuthorizer authorizer, IAdminStepUp stepUp, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageSignInProviders, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        if (string.IsNullOrWhiteSpace(version))
        {
            return ConcurrencyErrors.VersionRequired;
        }

        var row = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (version != (row?.Version ?? VersionToken.Of(default)))
        {
            return ConcurrencyErrors.Stale;
        }

        return (row ?? SystemSettings.CreateDefaults(), row is null);
    }

    private static Result<SignInProvidersDto, Error> Finish(
        SystemSettings row,
        bool isNew,
        IAppDbContext db,
        ISecretProtector protector,
        ISignInConfiguration configuration,
        AccountSettings account,
        IOperationClock clock)
    {
        if (isNew && row.DomainEvents.Count > 0)
        {
            db.SystemSettings.Add(row);
        }

        var dto = SignInProvidersDto.Of(row, protector, configuration, account);
        return row.DomainEvents.Count > 0 ? dto with { Version = VersionToken.Of(clock.UtcNow) } : dto with { Version = isNew ? VersionToken.Of(default) : row.Version };
    }
}

// The reason a check failed, or Ok. Message is for people (English; the UI maps Code); never a secret.
public sealed record SignInCheckResult(bool Ok, string Code, string Message);

// Fetches the provider's discovery document: for Google, Google's own address; for OpenID Connect, "<authority>/.well-known/openid-configuration".
// It signs nobody in and does not test the client id or the secret.
public interface ISignInProviderCheck
{
    Task<SignInCheckResult> CheckAsync(string provider, string? authority, CancellationToken ct);
}

public sealed record CheckSignInProvider(string Provider);

public static class CheckSignInProviderHandler
{
    public static async Task<Result<SignInCheckResult, Error>> Handle(
        CheckSignInProvider command,
        IAuthorizer authorizer,
        IAppDbContext db,
        ISecretProtector protector,
        ISignInConfiguration configuration,
        ISignInProviderCheck check,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageSignInProviders, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!SignInProviderIds.IsKnown(command.Provider))
        {
            return SignInProviderErrors.UnknownProvider;
        }

        // What the sign-in would use, or, while the provider is switched off, what is saved: a check before switching on is the point of it.
        var settings = (await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.Settings;
        var effective = SignInProviderResolver.Resolve(command.Provider, settings, protector, configuration);
        var hasValues = effective.ClientId is not null && (command.Provider == SignInProviderIds.Google || effective.Authority is not null);
        if (!hasValues)
        {
            return SignInProviderErrors.NotConfigured;
        }

        return await check.CheckAsync(command.Provider, effective.Authority, ct);
    }
}
