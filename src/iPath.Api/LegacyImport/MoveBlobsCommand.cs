using iPath.Infrastructure;
using iPath.Infrastructure.Files;
using JasperFx.CommandLine;

namespace iPath.Api.LegacyImport;

public sealed class MoveBlobsInput : NetCoreInput
{
    [FlagAlias("i-understand-this-copies-files", true)]
    [Description("Required for a run that copies: confirms the command is meant to copy stored files from one storage profile into another")]
    public bool IUnderstandThisCopiesFilesFlag { get; set; }

    [FlagAlias("dry-run", true)]
    [Description("Only count the rows and bytes that would be copied (read-only, writes nothing, needs neither --target nor the confirmation flag)")]
    public bool DryRunFlag { get; set; }

    [Description("Same as --dry-run")]
    public bool EstimateFlag { get; set; }

    [Description(ImportTargetGuard.FlagDescription)]
    public string? TargetFlag { get; set; }

    [Description("The storage profile the files are in now")]
    public string? FromFlag { get; set; }

    [Description("The storage profile to copy them into")]
    public string? ToFlag { get; set; }

    [Description("Only the files of this community (its id)")]
    public string? CommunityFlag { get; set; }

    [Description("Only the files of this group (its id)")]
    public string? GroupFlag { get; set; }

    [Description("Only the files of this case (its id)")]
    public string? CaseFlag { get; set; }

    [Description("Move at most this many files in this run")]
    public int? LimitFlag { get; set; }

    [FlagAlias("max-bytes-per-day", true)]
    [Description("Stop cleanly when this many bytes went into the target in the last 24 hours, e.g. 600GB (default), 0 = no limit; the next run continues")]
    public string? MaxBytesPerDayFlag { get; set; }

    [FlagAlias("delete-source", true)]
    [Description("Delete each source file after its row points at the target (default: keep). Only for a writable iPath profile")]
    public bool DeleteSourceFlag { get; set; }

    [FlagAlias("max-mb-per-minute", true)]
    [Description("Throttle: megabytes read per minute")]
    public int? MaxMbPerMinuteFlag { get; set; }

    [Description("Files copied at a time (default 1, at most 4)")]
    public int? ConcurrencyFlag { get; set; }

    [Description("Stop after this many minutes (the next run continues)")]
    public int? StopAfterFlag { get; set; }
}

// STORE3: moves stored originals from one iPath storage profile into another (a local folder into Google Drive, say). A thin command over the engine of
// move-legacy-images (LegacyImageMove): per file copy, check size and SHA-256 against the recorded values, read back, switch the row, and only then (with
// --delete-source) delete the source file. A crash between the copy and the switch leaves a duplicate, never a loss; a re-run finishes it. Resumable, counts
// and ids only in the output, exit code 0 when everything selected moved or the day's budget ended the run, 2 when a file did not move (the cases are listed)
// or the run stopped early.
//   dotnet run --project src/iPath.Api -- move-blobs --from <profile> --to <profile> --dry-run
//   dotnet run --project src/iPath.Api -- move-blobs --from <profile> --to <profile> --target <database name> --i-understand-this-copies-files [options]
[Description("Moves stored files from one storage profile into another (resumable; the source is kept unless --delete-source)", Name = "move-blobs")]
public sealed class MoveBlobsCommand : JasperFxAsyncCommand<MoveBlobsInput>
{
    public const string Refusal = "Refused, nothing done: this command copies stored files from one profile into another; add --i-understand-this-copies-files (or --dry-run to only count)";

    public override async Task<bool> Execute(MoveBlobsInput input)
    {
        var dryRun = input.DryRunFlag || input.EstimateFlag;
        if (!dryRun && !input.IUnderstandThisCopiesFilesFlag)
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
            e.Cancel = Interlocked.Increment(ref presses) == 1;
            cancel.Cancel();
        };

        using var host = input.BuildHost();
        if (!ImportTargetGuard.Allows(host.Services, input.TargetFlag, readOnly: dryRun))
        {
            return false;
        }

        if (dryRun && !await ImportTargetGuard.RequireMigratedAsync(host.Services, cancel.Token))
        {
            return false;
        }

        await using var held = dryRun ? null : await ImportTargetGuard.TryLockAsync(host.Services, cancel.Token);
        if (!dryRun)
        {
            if (held is null)
            {
                return false;
            }

            await host.Services.PrepareDatabaseAsync(cancel.Token);
        }

        var request = new LegacyImageMoveRequest(
            dryRun,
            input.LimitFlag,
            null,
            input.MaxMbPerMinuteFlag is { } mb ? mb * 1024L * 1024 : null,
            null,
            input.ConcurrencyFlag ?? LegacyImageMove.DefaultConcurrency,
            input.StopAfterFlag is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            input.ToFlag!.Trim(),
            ByteSize.Parse(input.MaxBytesPerDayFlag) ?? LegacyImageMove.DefaultMaxBytesPerDay,
            MoveKind.Blobs,
            input.FromFlag!.Trim(),
            Guid.TryParse(input.CommunityFlag, out var community) ? community : null,
            Guid.TryParse(input.GroupFlag, out var group) ? group : null,
            Guid.TryParse(input.CaseFlag, out var @case) ? @case : null,
            input.DeleteSourceFlag);
        LegacyImageMoveReport report;
        try
        {
            report = await host.Services.GetRequiredService<LegacyImageMove>().RunAsync(request, Console.WriteLine, cancel.Token, held);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Console.Error.WriteLine($"The run stopped because of a database error ({e.GetType().Name}); files already moved stay moved, the others stay where they were. Check the database and run the command again.");
            Environment.ExitCode = 2;
            return false;
        }

        Console.WriteLine();
        Console.WriteLine(report.ToText());
        var ok = !report.Stopped && !report.Failed;
        Environment.ExitCode = ok ? 0 : 2;
        return ok;
    }

    private static bool Refuse(string message)
    {
        Console.Error.WriteLine(message);
        Environment.ExitCode = 2;
        return false;
    }

    private static string? Invalid(MoveBlobsInput input)
    {
        if (string.IsNullOrWhiteSpace(input.FromFlag) || string.IsNullOrWhiteSpace(input.ToFlag))
        {
            return "--from and --to (storage profile ids) are required.";
        }

        if (string.Equals(input.FromFlag.Trim(), input.ToFlag.Trim(), StringComparison.Ordinal))
        {
            return "--from and --to must differ.";
        }

        if (input.FromFlag.Trim() == iPath.Infrastructure.Files.FileSettings.LegacyImagesProfile)
        {
            return "the old system's share is moved with move-legacy-images, never with move-blobs.";
        }

        foreach (var (name, value) in new[] { ("--community", input.CommunityFlag), ("--group", input.GroupFlag), ("--case", input.CaseFlag) })
        {
            if (value is not null && !Guid.TryParse(value, out _))
            {
                return $"{name} must be an id.";
            }
        }

        return input switch
        {
            { ConcurrencyFlag: < 1 or > LegacyImageMove.MaxConcurrency } => $"--concurrency must be 1 to {LegacyImageMove.MaxConcurrency}.",
            { LimitFlag: < 1 } => "--limit must be 1 or more.",
            { MaxMbPerMinuteFlag: < 1 } => "--max-mb-per-minute must be 1 or more.",
            { StopAfterFlag: < 1 } => "--stop-after must be 1 or more minutes.",
            { MaxBytesPerDayFlag: { } size } when ByteSize.Parse(size) is null => "--max-bytes-per-day must be a size such as 600GB or 0 (no limit).",
            _ => null,
        };
    }
}
