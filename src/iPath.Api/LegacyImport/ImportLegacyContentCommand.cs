using iPath.Infrastructure;
using iPath.Infrastructure.LegacyImport;
using JasperFx.CommandLine;

namespace iPath.Api.LegacyImport;

public sealed class ImportLegacyContentInput : NetCoreInput
{
    [Description("Only this legacy group (it must be imported by the structure import); default: the structure import's selection")]
    public int? GroupFlag { get; set; }

    [Description("Only count what would be imported per group (reads the legacy database, writes nothing, takes no lock)")]
    public bool EstimateFlag { get; set; }

    [Description(ImportTargetGuard.FlagDescription)]
    public string? TargetFlag { get; set; }

    [Description("Also write the report (counts and legacy ids only) to this file, outside the repository")]
    public string? ReportFlag { get; set; }

    [Description("Who starts the run; defaults to the operating system user")]
    public string? ByFlag { get; set; }

    [Description(LegacySince.FlagDescription)]
    public string? SinceFlag { get; set; }

    [Description("Examples per feature in the review playbook written next to the Files root (1 to 10; default 3)")]
    public int? PlaybookExamplesFlag { get; set; }
}

// IMP1: cases, folders, external slides, images and comments of the groups the structure import took, one group after the
// other (no visits; users and members are never touched, and a group's blind-opinions mode follows the legacy cases' flags). Re-runnable and resumable.
// OW1, the old system wins for the content: a case, comment, folder, slide, image or file changed or removed in iPath is written over or
// brought back (Updated.ChangedHere, Restored.RemovedHere; the log names the ids). Native rows (no legacy id), CaseType, BodySiteCode and the file location of an image stay. The groups are --group, else
// LegacyImport:Structure:Groups (user secrets) or, when that is empty, every group with a case.
//   dotnet run --project src/iPath.Api -- import-legacy-content --target <database name> [--group <legacy id>] [--estimate] [--by <name>] [--report <path>] [--playbook-examples <1-10>] [--since <yyyy-MM-dd>]
// SINCE1: --since <date> (test imports only; the final import runs without it) takes only the groups the structure import's --since took
// (activity on or after the date), with all their cases; the structure and the content step must be given the same date.
// PLAY1: a writing run ends by writing the review playbook, a Markdown file with example case links and legacy ids per feature (no content text),
// next to the Files root (its parent folder), never inside the repository, the Files root or the web root; only its file name is printed.
// --target must equal the resolved database name (the run prints its target first); --estimate is read-only and needs none.
// Exit code 0: every group Done or skipped by rule; 1: a precondition failed, nothing written; 2: no or wrong --target (nothing
// written), the import lock is not available (nothing written), or finished but a group failed (or Ctrl+C stopped the run; the next invocation resumes).
[Description("Imports the content of the legacy groups the structure import took (no visits; re-runnable, resumable; the old system wins: content changed or removed in iPath is overwritten or restored)", Name = "import-legacy-content")]
public sealed class ImportLegacyContentCommand : JasperFxAsyncCommand<ImportLegacyContentInput>
{
    public override async Task<bool> Execute(ImportLegacyContentInput input)
    {
        if (input.ReportFlag is { Length: > 0 } reportPath && ImportLegacyUsersCommand.InsideWorkingTree(reportPath))
        {
            Console.Error.WriteLine("Write the report outside the repository's working tree.");
            Environment.ExitCode = 1;
            return false;
        }

        if (input.PlaybookExamplesFlag is < 1 or > LegacyReviewPlaybook.MaxExamples)
        {
            Console.Error.WriteLine($"--playbook-examples is a number from 1 to {LegacyReviewPlaybook.MaxExamples}.");
            Environment.ExitCode = 1;
            return false;
        }

        DateTimeOffset? since = null;
        if (input.SinceFlag is not null)
        {
            if (!LegacySince.TryParse(input.SinceFlag, TimeProvider.System.GetUtcNow(), out var parsed, out var error))
            {
                Console.Error.WriteLine(error);
                Environment.ExitCode = 1;
                return false;
            }

            since = parsed;
        }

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

        if (!await ImportTargetGuard.PrepareAsync(host.Services, readOnly: input.EstimateFlag, cancel.Token))
        {
            return false;
        }

        await using var scope = host.Services.CreateAsyncScope();
        var request = new LegacyContentRequest(
            input.ByFlag ?? Environment.UserName,
            input.GroupFlag is { } group ? [group] : null,
            RequireImported: input.GroupFlag is not null,
            Estimate: input.EstimateFlag,
            PlaybookExamples: input.EstimateFlag ? null : input.PlaybookExamplesFlag ?? LegacyReviewPlaybook.DefaultExamples,
            Since: since);
        LegacyContentReport report;
        try
        {
            report = await scope.ServiceProvider.GetRequiredService<LegacyContentImport>().RunAsync(request, Console.WriteLine, cancel.Token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return ImportTargetGuard.Unexpected(e);
        }

        var text = report.ToText();
        Console.WriteLine();
        Console.WriteLine(text);
        if (input.ReportFlag is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, text, CancellationToken.None);
        }

        Environment.ExitCode = report.ExitCode;
        return report.ExitCode == 0;
    }
}
