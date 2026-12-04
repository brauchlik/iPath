using iPath.Application.Devices;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Devices;

// VERSION2: the two environment variables the image carries (the Dockerfile sets them from its build arguments); absent or invalid: unknown commit, no time.
public static class BuildConfiguration
{
    public const string CommitKey = "IPATH_BUILD_COMMIT";
    public const string TimeKey = "IPATH_BUILD_TIME";

    public static BuildInfo FromConfiguration(IConfiguration configuration) =>
        BuildInfo.From(configuration[CommitKey], configuration[TimeKey]);
}
