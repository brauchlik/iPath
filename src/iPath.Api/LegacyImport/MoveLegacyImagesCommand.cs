using iPath.Infrastructure;
using iPath.Infrastructure.Files;
using JasperFx.CommandLine;

namespace iPath.Api.LegacyImport;

public sealed class MoveLegacyImagesInput : NetCoreInput
{
    [FlagAlias("i-understand-this-copies-files", true)]
    [Description("Required for a run that copies: confirms the command is meant to copy image files from the old share into iPath's own store")]
    public bool IUnderstandThisCopiesFilesFlag { get; set; }

    [Description("Only count the rows and bytes that would be copied (read-only, no migration, needs neither --target nor the confirmation flag)")]
    public bool EstimateFlag { get; set; }

    [Description(ImportTargetGuard.FlagDescription)]
    public string? TargetFlag { get; set; }

    [Description("Copy at most this many images in this run")]
    public int? LimitFlag { get; set; }

    [Description("Only the images of the group with this legacy group id")]
    public int? ByGroupFlag { get; set; }

    [FlagAlias("max-mb-per-minute", true)]
    [Description("Throttle: megabytes read from the share per minute")]
    public int? MaxMbPerMinuteFlag { get; set; }

    [FlagAlias("max-files-per-minute", true)]
    [Description("Throttle: files copied per minute")]
    public int? MaxFilesPerMinuteFlag { get; set; }

    [Description("Files copied at a time (default 1, at most 4)")]
    public int? ConcurrencyFlag { get; set; }

    [Description("Stop after this many minutes (the next run continues)")]
    public int? StopAfterFlag { get; set; }

    [Description("STORE3: the storage profile to copy into (default: the server's default profile). The placement (community / group / case folder) is computed from the live case at move time")]
    public string? ToFlag { get; set; }

    [FlagAlias("max-bytes-per-day", true)]
    [Description("STORE3: stop cleanly when this many bytes went into the target in the last 24 hours, e.g. 600GB (default), 200GB, 0 = no limit; the next run continues")]
    public string? MaxBytesPerDayFlag { get; set; }
}

// "600GB", "1.5TB", "500000000", "0": binary units (1 GB = 1024^3), as Drive counts. Null: not a size.
internal static class ByteSize
{
    public static long? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = System.Text.RegularExpressions.Regex.Match(text.Trim(), @"^(?<n>\d+(\.\d+)?)\s*(?<u>[kmgt]?)i?b?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!match.Success || !double.TryParse(match.Groups["n"].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var factor = char.ToLowerInvariant(match.Groups["u"].Value.FirstOrDefault()) switch { 'k' => 1L << 10, 'm' => 1L << 20, 'g' => 1L << 30, 't' => 1L << 40, _ => 1L };
        var bytes = number * factor;
        return bytes is >= 0 and < long.MaxValue ? (long)bytes : null;
    }
}

// MV1: copies the originals of OnShare images from the read-only legacy share into iPath's own store (status Moved).
// BUILT, NOT TO BE RUN until the maintainer decides: without --i-understand-this-copies-files it refuses with exit 2 before it builds
// the host, so it neither migrates nor opens the share. Output carries counts and ids only. Ctrl+C stops after the current file.
//   dotnet run --project src/iPath.Api -- move-legacy-images --estimate
//   dotnet run --project src/iPath.Api -- move-legacy-images --target <database name> --i-understand-this-copies-files [options]
// STORE3: --to <profile> copies into that profile (Google Drive included) instead of the default, --max-bytes-per-day stops cleanly when the day's budget is used
// up (exit 0, the message says when to run again). The share is never written to or deleted from. A progress summary ends every run.
// Exit code 0: done (or an estimate, or --limit reached). 1: the feature is off or the folder cannot be reached, nothing written.
// 2: refused (flag, --target, options, lock), or stopped before the end (the next run continues).
[Description("Copies old images from the read-only share into iPath's own store (not to be run before it is decided; needs --i-understand-this-copies-files)", Name = "move-legacy-images")]
public sealed class MoveLegacyImagesCommand : JasperFxAsyncCommand<MoveLegacyImagesInput>
{
    public const string Refusal = "Refused, nothing done: this command copies image files from the old share into iPath's own store; it is not to be run before it is decided; add --i-understand-this-copies-files";

    public override async Task<bool> Execute(MoveLegacyImagesInput input)
    {
        if (!input.EstimateFlag && !input.IUnderstandThisCopiesFilesFlag)
        {
            return Refuse(Refusal);
        }

        if (Invalid(input) is { } problem)
        {
            return Refuse($"Refused, nothing done: {problem}");
        }

        using var cancel = new CancellationTokenSource();
        var presses = 0;
        Console.CancelKeyPress += (_, e) =>
        {
            // The first Ctrl+C stops after the current chunk; a second one ends the process.
            e.Cancel = Interlocked.Increment(ref presses) == 1;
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

        await using var held = input.EstimateFlag ? null : await ImportTargetGuard.TryLockAsync(host.Services, cancel.Token);
        if (!input.EstimateFlag)
        {
            if (held is null)
            {
                return false;
            }

            await host.Services.PrepareDatabaseAsync(cancel.Token);
        }

        var request = new LegacyImageMoveRequest(
            input.EstimateFlag,
            input.LimitFlag,
            input.ByGroupFlag,
            input.MaxMbPerMinuteFlag is { } mb ? mb * 1024L * 1024 : null,
            input.MaxFilesPerMinuteFlag,
            input.ConcurrencyFlag ?? LegacyImageMove.DefaultConcurrency,
            input.StopAfterFlag is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            string.IsNullOrWhiteSpace(input.ToFlag) ? null : input.ToFlag.Trim(),
            ByteSize.Parse(input.MaxBytesPerDayFlag) ?? LegacyImageMove.DefaultMaxBytesPerDay);
        LegacyImageMoveReport report;
        try
        {
            report = await host.Services.GetRequiredService<LegacyImageMove>().RunAsync(request, Console.WriteLine, cancel.Token, held);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Console.Error.WriteLine($"The run stopped because of a database error ({e.GetType().Name}); rows already moved stay moved, the others stay on the share. Check the database and run the command again.");
            Environment.ExitCode = 2;
            return false;
        }

        Console.WriteLine();
        Console.WriteLine(report.ToText());
        Environment.ExitCode = report.Stopped ? 2 : 0;
        return !report.Stopped;
    }

    private static bool Refuse(string message)
    {
        Console.Error.WriteLine(message);
        Environment.ExitCode = 2;
        return false;
    }

    private static string? Invalid(MoveLegacyImagesInput input) => input switch
    {
        { ConcurrencyFlag: < 1 or > LegacyImageMove.MaxConcurrency } => $"--concurrency must be 1 to {LegacyImageMove.MaxConcurrency}.",
        { LimitFlag: < 1 } => "--limit must be 1 or more.",
        { ByGroupFlag: < 1 } => "--by-group must be a legacy group id.",
        { MaxMbPerMinuteFlag: < 1 } => "--max-mb-per-minute must be 1 or more.",
        { MaxFilesPerMinuteFlag: < 1 } => "--max-files-per-minute must be 1 or more.",
        { StopAfterFlag: < 1 } => "--stop-after must be 1 or more minutes.",
        { MaxBytesPerDayFlag: { } size } when ByteSize.Parse(size) is null => "--max-bytes-per-day must be a size such as 600GB or 0 (no limit).",
        { ToFlag: { } to } when to.Trim().Length > 0 && !iPath.Domain.Cases.CaseImage.IsValidStorageProfileId(to.Trim()) => "--to must be a storage profile id.",
        _ => null,
    };
}
