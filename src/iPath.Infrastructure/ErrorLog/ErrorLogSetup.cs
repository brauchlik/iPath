using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Infrastructure.ErrorLog;

public static class ErrorLogSetup
{
    // ERRLOG1: only the web host calls this. The command-line hosts (import, create-admin, seed, any "dotnet run -- <command>") never do, so
    // they have no queue, no writer and no sink: their failures stay on the console, and the import's in its own id-only report.
    public static IServiceCollection AddErrorLog(this IServiceCollection services, IConfiguration configuration)
    {
        var options = ErrorLogOptions.FromConfiguration(configuration);
        services.AddSingleton(options);
        services.AddSingleton<ErrorLogQueue>();
        services.AddSingleton<ErrorLogRecorder>();
        services.AddHostedService<ErrorLogWriter>();
        return services;
    }
}
