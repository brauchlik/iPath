using iPath.Infrastructure;
using iPath.Infrastructure.Files;
using JasperFx.CommandLine;

namespace iPath.Api.LegacyImport;

public sealed class CheckLegacyImagesInput : NetCoreInput
{
    [Description("Only count what would change (reads the share, writes nothing, needs no --target)")]
    public bool EstimateFlag { get; set; }

    [Description(ImportTargetGuard.FlagDescription)]
    public string? TargetFlag { get; set; }

    [Description("Also read each file's first bytes to correct the content type and flag files the viewer cannot show")]
    public bool SniffFlag { get; set; }

    [Description("Check every imported image or file again, not only the ones not checked yet")]
    public bool RecheckFlag { get; set; }

    [Description("Also print the counts per group")]
    public bool ByGroupFlag { get; set; }

    [Description("How many folders of the share are worked on at a time (default 4, at most 16); the share is a slow network folder")]
    public int? ConcurrencyFlag { get; set; }
}

// IMG1: matches the imported image placeholders against the read-only legacy image folder (IPATH_LEGACY_IMAGES_DIR, setting
// Files:LegacyImages:Folder). Each folder of the share is listed once; an image moves to OnShare (served from the share),
// Missing or NeedsConversion. Re-runnable and resumable: only images not checked yet, unless --recheck. Output carries ids and
// counts only, never a file name, folder name or path. The share is only ever read.
//   dotnet run --project src/iPath.Api -- check-legacy-images --target <database name> [--sniff] [--recheck] [--by-group] [--estimate] [--concurrency <n>]
// One import-like command at a time per database: a writing run holds the import lock, an estimate does not.
// Exit code 0: done (or an estimate). 1: the feature is off or the folder cannot be reached, nothing written. 2: no or wrong
// --target (nothing written), or stopped before the end (the next run continues).
[Description("Matches imported image and file placeholders against the read-only legacy image share (re-runnable, resumable; --estimate writes nothing)", Name = "check-legacy-images")]
public sealed class CheckLegacyImagesCommand : JasperFxAsyncCommand<CheckLegacyImagesInput>
{
    public override async Task<bool> Execute(CheckLegacyImagesInput input)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        using var host = input.BuildHost();
        if (!ImportTargetGuard.Allows(host.Services, input.TargetFlag, readOnly: input.EstimateFlag))
        {
            return false;
        }

        if (input.EstimateFlag && !await ImportTargetGuard.RequireMigratedAsync(host.Services, cancel.Token))
        {
            return false;
        }

        var check = host.Services.GetRequiredService<LegacyImageCheck>();
        if (!check.IsConfigured)
        {
            Console.Error.WriteLine("The legacy image folder is not set (IPATH_LEGACY_IMAGES_DIR, Files:LegacyImages:Folder): the feature is off, nothing done.");
            Environment.ExitCode = 1;
            return false;
        }

        if (!check.ShareExists)
        {
            Console.Error.WriteLine("The legacy image folder is set but does not exist or cannot be reached: nothing done.");
            Environment.ExitCode = 1;
            return false;
        }

        // A writing check pass must not race the move job (or an import) on the same rows; an estimate writes nothing and stays lock-free.
        await using var held = input.EstimateFlag ? null : await ImportTargetGuard.TryLockAsync(host.Services, cancel.Token);
        if (!input.EstimateFlag)
        {
            if (held is null)
            {
                return false;
            }

            await host.Services.PrepareDatabaseAsync(cancel.Token);
        }

        var request = new LegacyImageCheckRequest(
            input.EstimateFlag,
            input.SniffFlag,
            input.RecheckFlag,
            input.ByGroupFlag,
            input.ConcurrencyFlag ?? LegacyImageCheck.DefaultConcurrency);
        var report = await check.RunAsync(request, Console.WriteLine, cancel.Token, held);
        Console.WriteLine();
        Console.WriteLine(report.ToText());
        Environment.ExitCode = report.Stopped ? 2 : 0;
        return !report.Stopped;
    }
}
