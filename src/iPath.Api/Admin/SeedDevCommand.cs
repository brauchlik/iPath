using System.Net;
using iPath.Infrastructure;
using iPath.Infrastructure.Development;
using iPath.Infrastructure.Identity;
using JasperFx.CommandLine;

namespace iPath.Api.Admin;

public sealed class SeedDevInput : NetCoreInput
{
    [Description("Who runs it, for the audit entry of the admin role; defaults to the operating system user")]
    public string? ByFlag { get; set; }

    [Description("Also creates this many synthetic legacy accounts (imported, weak legacy password, terms to accept)")]
    public int LegacyUsersFlag { get; set; }
}

// A usable local system from an empty database: a confirmed admin with the roles Admin and Developer (Seed:Admin:Email, Seed:Admin:UserName,
// Seed:Admin:Password; defaults in appsettings.Development.json only), the default community "iPath" open for
// registration, general and community terms v1, and synthetic sample content (DevelopmentContentSeed: groups, cases,
// generated images, comments). Re-runnable: what exists is left alone. --legacy-users N adds N more synthetic legacy
// accounts (DevelopmentLegacySeed) on every run.
//   dotnet run --project src/iPath.Api -- seed-dev [--by <name>] [--legacy-users <N>]
// Exit code 0: seeded, or nothing to do. 1: not the Development environment, not a loopback App:PublicBaseUrl, or a
// conflict; nothing changed.
[Description("Seeds a development database: admin account (Admin and Developer), default community iPath, terms v1, sample content (Development only)", Name = "seed-dev")]
public sealed class SeedDevCommand : JasperFxAsyncCommand<SeedDevInput>
{
    public override async Task<bool> Execute(SeedDevInput input)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        // Decided on the environment the host itself runs in, before the database or the Seed section is touched.
        using var host = input.BuildHost();
        var environment = host.Services.GetRequiredService<IHostEnvironment>();
        if (!environment.IsDevelopment())
        {
            Console.WriteLine($"seed-dev runs only in the Development environment, not in '{environment.EnvironmentName}'; nothing changed.");
            return false;
        }

        // A second guard, independent of the environment name (which -e or DOTNET_ENVIRONMENT can switch on a server):
        // a production install always has its public address here.
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        if (!IsLoopback(configuration[IdentitySetup.PublicBaseUrlKey]))
        {
            Console.WriteLine($"seed-dev runs only when {IdentitySetup.PublicBaseUrlKey} is a loopback address (localhost, *.localhost, 127.0.0.1, [::1]); nothing changed.");
            return false;
        }

        var request = new DevelopmentSeedRequest(
            configuration["Seed:Admin:Email"],
            configuration["Seed:Admin:UserName"],
            configuration["Seed:Admin:Password"],
            input.ByFlag ?? Environment.UserName);

        await host.Services.PrepareDatabaseAsync(cancel.Token);
        await using var scope = host.Services.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<DevelopmentSeed>().RunAsync(request, cancel.Token);
        report = await scope.ServiceProvider.GetRequiredService<DevelopmentContentSeed>().RunAsync(request, report, cancel.Token);
        if (report.Failure is null && input.LegacyUsersFlag != 0)
        {
            var legacy = await scope.ServiceProvider.GetRequiredService<DevelopmentLegacySeed>().RunAsync(input.LegacyUsersFlag, cancel.Token);
            report = legacy.Failure is not null ? legacy : new DevelopmentSeedReport([.. report.Created, .. legacy.Created], report.Skipped);
        }

        if (report.Failure is { } failure)
        {
            Console.WriteLine(failure);
            return false;
        }

        Console.WriteLine(report.Created.Count == 0 ? "Nothing to do: the database is seeded already." : "Created:");
        foreach (var line in report.Created)
        {
            Console.WriteLine($"  {line}");
        }

        if (report.Skipped.Count > 0)
        {
            Console.WriteLine("Skipped:");
            foreach (var line in report.Skipped)
            {
                Console.WriteLine($"  {line}");
            }
        }

        return true;
    }

    public static bool IsLoopback(string? publicBaseUrl)
    {
        if (!Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var host = uri.IdnHost;
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
    }
}
