using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Devices;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Accounts;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Infrastructure.Identity;

public static class IdentitySetup
{
    public const string PublicBaseUrlKey = "App:PublicBaseUrl";
    public const string RequiredProfileFieldsKey = "Profile:RequiredFields";
    public const string DataProtectionApplicationName = "iPath";

    // Users, roles, stores and token providers; the cookie and the sign-in manager are the host's (Api). Store options
    // (schema version, key lengths) are left at Identity's defaults: the design-time context has no options, and the
    // two models must match.
    public static IServiceCollection AddIPathIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ReadAccountSettings(configuration));
        services.AddScoped<ProvenAccount>();

        // ADMIN2FA1: the step-up guard, the code check, the verified sessions (in memory) and the secret protector.
        services.AddSingleton(TwoFactorSettings.FromConfiguration(configuration));
        services.AddSingleton(TwoFactorIssuer.From(configuration[EnvironmentLabel.Key]));
        services.AddSingleton<ITwoFactorSessions, TwoFactorSessions>();
        services.AddSingleton<ITwoFactorThrottle, TwoFactorThrottle>();
        services.AddSingleton<ITotpSecretProtector, TotpSecretProtector>();
        services.AddScoped<TwoFactorChecker>();
        services.AddScoped<TwoFactorSessionReader>();
        services.AddSingleton<IAdminStepUp, AdminStepUp>();
        services.AddScoped<IProvenAccount>(sp => sp.GetRequiredService<ProvenAccount>());
        var password = PasswordRuleSettings.Read(configuration);
        services.AddIdentityCore<User>(options =>
            {
                options.User.RequireUniqueEmail = true;

                // Identity validates the user name on every account update. Imported legacy names keep their characters
                // (Cyrillic, spaces, ...), so the character rule for new names lives in AccountRules.ValidUserName.
                options.User.AllowedUserNameCharacters = string.Empty;
                options.SignIn.RequireConfirmedEmail = true;
                options.Password = password;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddUserStore<IPathUserStore>()
            .AddRoleStore<IPathRoleStore>()
            .AddUserManager<IPathUserManager>()
            .AddDefaultTokenProviders()
            .AddTokenProvider<TimedTokenProvider>(LegacyPassword.TokenProvider);

        // Keys in the database survive restarts and are shared by every instance, so a deploy does not sign everyone out.
        services.AddDataProtection()
            .SetApplicationName(DataProtectionApplicationName)
            .PersistKeysToDbContext<AppDbContext>();
        return services;
    }

    private static AccountSettings ReadAccountSettings(IConfiguration configuration)
    {
        var baseUrl = configuration[PublicBaseUrlKey];
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException($"'{PublicBaseUrlKey}' must be the absolute http(s) address the UI is served from.");
        }

        var names = configuration.GetSection(RequiredProfileFieldsKey).Get<string[]>()
            ?? [nameof(ProfileField.FirstName), nameof(ProfileField.FamilyName)];
        var fields = names
            .Select(n => Enum.TryParse<ProfileField>(n, ignoreCase: false, out var field) && Enum.IsDefined(field)
                ? field
                : throw new InvalidOperationException($"'{RequiredProfileFieldsKey}' names an unknown profile field: '{n}'."))
            .Distinct()
            .ToList();

        // A base without a trailing slash would lose its last segment when the link paths are appended.
        var normalized = uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
        return new AccountSettings(normalized, fields);
    }
}
