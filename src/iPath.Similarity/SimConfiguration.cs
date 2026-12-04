using Microsoft.Extensions.Configuration;

namespace iPath.Similarity;

public static class SimConfiguration
{
    // appsettings.json (defaults only), user secrets, IPATH_SIM_* environment, then the command line. No key or token is ever read
    // from a file in the repo.
    // A secret on the command line shows in process listings and shell history.
    private static readonly string[] CommandLineForbidden = ["Sidecar:Token", "Sidecar:HashKey", "Embedding:ApiKey", "Source:ConnectionString"];

    public static void Apply(IConfigurationBuilder configuration, string[] args)
    {
        foreach (var arg in args)
        {
            var key = arg.TrimStart('-', '/').Split('=')[0];
            if (CommandLineForbidden.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"'{key}' is a secret: set it in user secrets or as IPATH_SIM_{key.Replace(":", "__", StringComparison.Ordinal)}, not on the command line.");
            }
        }

        if (configuration is IConfigurationRoot)
        {
            configuration.Sources.Clear();
        }

        configuration.SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddUserSecrets(typeof(SimConfiguration).Assembly, optional: true)
            .AddEnvironmentVariables("IPATH_SIM_")
            .AddCommandLine(args);
    }
}
