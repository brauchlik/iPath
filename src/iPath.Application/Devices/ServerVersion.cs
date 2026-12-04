using System.Reflection;

namespace iPath.Application.Devices;

// The server's version, set once in Directory.Build.props (<Version>). The build adds no commit suffix; a "+" part is cut anyway, so only X.Y.Z can leave the server.
public static class ServerVersion
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var version = typeof(ServerVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }
}
