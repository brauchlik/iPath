using iPath.Infrastructure;
using iPath.Infrastructure.Files;
using JasperFx.CommandLine;

namespace iPath.Api.Admin;

public sealed class ReclassifyFilesInput : NetCoreInput
{
    [Description("Write the changes; without it the command only counts what it would change")]
    public bool ApplyFlag { get; set; }

    [Description("Who runs it; the name goes into the audit entries. Defaults to the fixed label \"cli\" (never the operating system user or the host name)")]
    public string? ByFlag { get; set; }
}

// F1, existing data: documents stored before the upload classifier existed (a pyramid TIFF or SVS stored as an image, a
// .dzi.zip stored as a file) become Wsi documents, their cached thumbnails are dropped, and each change is audited as the
// system's "via CLI" with the operator. Dry run unless --apply; idempotent; prints counts only, never ids or file names.
//   dotnet run --project src/iPath.Api -- reclassify-files [--apply] [--by <name>]
// WSI1: the community of each document that becomes a Wsi gets Slide Scan upload switched on, only where the setting was never set (one audit entry per community; the count is printed).
// Exit code 0: done (or a dry run).
[Description("Reclassifies existing pyramid TIFF/SVS images and .dzi.zip files as whole-slide documents (dry run unless --apply)", Name = "reclassify-files")]
public sealed class ReclassifyFilesCommand : JasperFxAsyncCommand<ReclassifyFilesInput>
{
    // The operator goes into the audit entries (DocumentReclassified, SlideScanSwitchedOn): a fixed label unless --by names someone, never the operating system user or the host.
    public const string DefaultOperator = "cli";

    public static string OperatorOf(string? by) => string.IsNullOrWhiteSpace(by) ? DefaultOperator : by.Trim();

    public override async Task<bool> Execute(ReclassifyFilesInput input)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        using var host = input.BuildHost();
        await host.Services.PrepareDatabaseAsync(cancel.Token);
        await using var scope = host.Services.CreateAsyncScope();
        var counts = await scope.ServiceProvider.GetRequiredService<FileReclassifier>()
            .RunAsync(input.ApplyFlag, OperatorOf(input.ByFlag), cancel.Token);
        Console.WriteLine(input.ApplyFlag
            ? $"Examined {counts.Examined}, slides {counts.Slides}, changed {counts.Changed}, communities switched on for Slide Scan upload {counts.SwitchedOn}."
            : $"Dry run: examined {counts.Examined}, slides {counts.Slides}; nothing changed. Run again with --apply to write.");
        return true;
    }
}
