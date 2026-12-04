using iPath.Infrastructure;
using iPath.Infrastructure.Development;
using JasperFx.CommandLine;

namespace iPath.Api.Admin;

public sealed class SeedDemoInput : NetCoreInput
{
    [Description("Also run on a database that has accounts of its own (the operator's admin). Never overrides the legacy-import refusal")]
    public bool ForceDemoFlag { get; set; }

    [Description("Print the new random password of demo-admin as the only line on stdout (everything else goes to stderr). Without it nobody learns that password")]
    public bool AdminPasswordToStdoutFlag { get; set; }
}

// Demo content for a showcase host: one community, three groups, three accounts, about ten synthetic cases, and the slide cases
// of Demo:SlidesFolder. Only when Demo:Enabled=true; refuses a database with legacy-imported data always, and one with other
// accounts unless --force-demo (which still refuses other people's cases and a default community that is not the demo's).
// Demo:Password is the password of demo-viewer and demo-author. demo-admin always gets a new random password: it is printed
// only with --admin-password-to-stdout, as the one line on stdout, after a successful run; every other line goes to stderr.
// Insert-only and idempotent; the rule table is the DEMO1 report (project archive), the DEMO2 additions are in the DEMO2 report (project archive).
//   Demo__Enabled=true [Demo__Password=...] [Demo__SlidesFolder=...] dotnet run --project src/iPath.Api -- seed-demo [--force-demo] [--admin-password-to-stdout]
// Without Demo:Password the passwords of viewer and author are generated and printed once, here on the console. Exit code 0: seeded, or
// nothing to do. 1: refused or failed; nothing changed.
[Description("Seeds synthetic demo content (Demo:Enabled=true only; refuses real data)", Name = "seed-demo")]
public sealed class SeedDemoCommand : JasperFxAsyncCommand<SeedDemoInput>
{
    public override async Task<bool> Execute(SeedDemoInput input)
    {
        var stdout = StdoutGuard.Original;
        if (input.AdminPasswordToStdoutFlag)
        {
            StdoutGuard.RedirectIfRequested([StdoutGuard.SeedDemoCommandName, StdoutGuard.AdminPasswordOption]);
        }

        return await RunAsync(input, stdout);
    }

    private static async Task<bool> RunAsync(SeedDemoInput input, TextWriter stdout)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        using var host = input.BuildHost();
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        var request = new DemoSeedRequest(
            configuration.GetValue<bool>("Demo:Enabled"),
            input.ForceDemoFlag,
            configuration["Demo:Password"],
            configuration["Demo:SlidesFolder"]);
        if (!request.Enabled)
        {
            Console.WriteLine("seed-demo runs only when Demo:Enabled is true (off by default; set it on a demo host only); nothing changed.");
            return false;
        }

        await host.Services.PrepareDatabaseAsync(cancel.Token);
        await using var scope = host.Services.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<DemoSeed>().RunAsync(request, cancel.Token);
        if (report.Failure is { } failure)
        {
            Console.WriteLine(failure);
            return false;
        }

        Console.WriteLine(report.Created.Count == 0 ? "Nothing to do: the demo content exists already." : "Created:");
        foreach (var line in report.Created)
        {
            Console.WriteLine($"  {line}");
        }

        foreach (var line in report.Skipped)
        {
            Console.WriteLine($"  {line}");
        }

        if (report.Credentials.Count > 0)
        {
            Console.WriteLine("Sign-in (shown once; not stored anywhere else):");
            foreach (var (userName, password) in report.Credentials)
            {
                Console.WriteLine($"  {userName}  {password}");
            }
        }

        if (report.AdminPassword is null)
        {
            if (input.AdminPasswordToStdoutFlag)
            {
                Console.WriteLine("demo-admin already existed: its password was not changed and none is printed.");
            }

            return true;
        }

        if (!input.AdminPasswordToStdoutFlag)
        {
            Console.WriteLine("demo-admin has a new random password that nobody was told (run with --admin-password-to-stdout to receive it); that account cannot sign in.");
            return true;
        }

        await stdout.WriteAsync($"{report.AdminPassword.Value}\n".AsMemory(), cancel.Token);
        await stdout.FlushAsync(cancel.Token);
        return true;
    }
}
