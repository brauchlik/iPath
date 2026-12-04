using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Application.SignIn;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Admin;

// S1 (rules P1 to P3): what the Server page shows. A configuration value is only ever shown through a fixed allow-list of keys
// (ServerInfoSource); a secret key shows "set" or "not set" and never its value.
public sealed record ServerPathInfo(string Name, string Path, bool Exists);

public sealed record ServerConfigEntry(string Key, string? Value, bool Secret, bool IsSet);

public sealed record ServerInfoDto(
    string Version,
    long MaxUploadBytes,
    IReadOnlyList<ServerPathInfo> Paths,
    IReadOnlyList<string> StorageProfiles,
    string DefaultStorageProfile,
    IReadOnlyList<ServerConfigEntry> Config);

public interface IServerInfoSource
{
    ServerInfoDto Read();
}

public sealed record GetServerInfo : IQuery<Result<ServerInfoDto, Error>>;

public static class GetServerInfoHandler
{
    public static async Task<Result<ServerInfoDto, Error>> Handle(
        GetServerInfo query,
        IAuthorizer authorizer,
        IServerInfoSource source,
        IAppDbContext db,
        ISecretProtector protector,
        ISignInConfiguration signIn,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewDeveloperTools, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // GOOGLE1: the sign-in providers saved in the admin area: where each one's values come from, and whether a secret is saved (never which).
        var info = source.Read();
        var settings = (await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.Settings;
        List<ServerConfigEntry> entries = [];
        foreach (var (id, name, stored) in new[]
        {
            (SignInProviderIds.Google, "Google", settings?.GoogleClientSecretProtected),
            (SignInProviderIds.Oidc, "Oidc", settings?.OidcClientSecretProtected),
        })
        {
            var effective = SignInProviderResolver.Resolve(id, settings, protector, signIn);
            entries.Add(new ServerConfigEntry($"SignIn:{name}:Source", effective.Source.ToString(), false, effective.Source != SignInSource.None));
            entries.Add(new ServerConfigEntry($"SignIn:{name}:SettingsSecret", stored is null ? null : ServerInfoMask, true, stored is not null));
        }

        return info with { Config = [.. info.Config, .. entries] };
    }

    // The mask a secret shows instead of its value (the same text the configuration entries use).
    private const string ServerInfoMask = "••••••";
}
