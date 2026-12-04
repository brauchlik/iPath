using System.Reflection;
using iPath.Application.Admin;
using iPath.Application.Files;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Files;

// The Server page's data. The configuration is read through ONE fixed allow-list of keys (never enumerated, never dumped): a key
// that is not in the list cannot appear, whatever it is called or holds. A secret key reports only whether it is set. Connection
// strings are never in the list.
public sealed class ServerInfoSource(IConfiguration configuration, FileSettings files, UploadLimits limits, IBlobStorage blobs) : IServerInfoSource
{
    public const string Mask = "••••••";

    public static readonly IReadOnlyList<(string Key, bool Secret)> AllowedKeys =
    [
        ("Database:Provider", false),
        ("Mail:Host", false),
        ("Mail:Port", false),
        ("Mail:Security", false),
        ("Mail:SenderAddress", false),
        ("Mail:Username", true),
        ("Mail:Password", true),
        ("Files:Root", false),
        ("Files:DefaultProfile", false),
        ("Files:MaxUploadBytes", false),
        ("Files:Cache:DaysAfterLastAccess", false),
        ("Files:Cache:MaxBytes", false),
        ("App:PublicBaseUrl", false),
        ("Authentication:Google:ClientId", false),
        ("Authentication:Google:ClientSecret", true),
        ("Authentication:Oidc:Authority", false),
        ("Authentication:Oidc:ClientId", false),
        ("Authentication:Oidc:ClientSecret", true),
        ("Comments:GraceTime", false),
        ("Drafts:TrashAfter", false),
        ("OpenTelemetry:Enabled", false),
    ];

    public ServerInfoDto Read()
    {
        var version = typeof(ServerInfoSource).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        List<ServerPathInfo> paths =
        [
            new("Temp", Path.GetTempPath(), Directory.Exists(Path.GetTempPath())),
            new("Files", files.Root, Directory.Exists(files.Root)),
            new("Cache", files.Cache.Folder, Directory.Exists(files.Cache.Folder)),
            .. files.Profiles.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new ServerPathInfo($"Storage {p.Key}", p.Value.Root, Directory.Exists(p.Value.Root))),
        ];
        var config = AllowedKeys
            .Select(k =>
            {
                var value = configuration[k.Key];
                var isSet = !string.IsNullOrEmpty(value);
                return new ServerConfigEntry(k.Key, k.Secret ? (isSet ? Mask : null) : value, k.Secret, isSet);
            })
            .ToList();
        return new ServerInfoDto(version, limits.MaxBytes, paths, [.. blobs.ProfileIds], blobs.DefaultProfileId, config);
    }
}
