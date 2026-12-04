using iPath.Infrastructure;
using iPath.Infrastructure.LegacyImport;
using JasperFx.CommandLine;

namespace iPath.Api.LegacyImport;

public sealed class ImportLegacyStructureInput : NetCoreInput
{
    [Description("Only the user part, as a dry run: counts what it would do, writes no account and reads no group")]
    public bool DryRunFlag { get; set; }

    [Description(ImportTargetGuard.FlagDescription)]
    public string? TargetFlag { get; set; }

    [Description("Also write the report (counts and legacy ids only) to this file, outside the repository")]
    public string? ReportFlag { get; set; }

    [Description("Who starts the run, for the audit entries; defaults to the operating system user")]
    public string? ByFlag { get; set; }

    [Description(LegacySince.FlagDescription)]
    public string? SinceFlag { get; set; }
}

// I1: users, communities, groups and memberships of the legacy iPath in one run (no cases), re-runnable. The groups are
// LegacyImport:Structure:Groups (user secrets) or, when that is empty, every group with a case.
//   dotnet run --project src/iPath.Api -- import-legacy-structure --target <database name> [--dry-run] [--by <name>] [--report <path>] [--since <yyyy-MM-dd>]
// SINCE1: --since <date> (test imports only; the final import runs without it) takes only the groups with activity on or after the date,
// with all their cases, and the users with activity since or authors of those groups' content; an earlier date or none later extends it.
// --target must equal the resolved database name (the run prints its target first); --dry-run is read-only and needs none.
// Exit code 1 when a group still waits for a later run (it failed, or its /dev import was running); 2: no or wrong --target.
[Description("Imports users, communities, groups and memberships of the legacy iPath (no cases; re-runnable)", Name = "import-legacy-structure")]
public sealed class ImportLegacyStructureCommand : JasperFxAsyncCommand<ImportLegacyStructureInput>
{
    public override async Task<bool> Execute(ImportLegacyStructureInput input)
    {
        if (input.ReportFlag is { Length: > 0 } reportPath && ImportLegacyUsersCommand.InsideWorkingTree(reportPath))
        {
            Console.Error.WriteLine("Write the report outside the repository's working tree.");
            return false;
        }

        DateTimeOffset? since = null;
        if (input.SinceFlag is not null)
        {
            if (!LegacySince.TryParse(input.SinceFlag, TimeProvider.System.GetUtcNow(), out var parsed, out var error))
            {
                Console.Error.WriteLine(error);
                return false;
            }

            since = parsed;
        }

        // Ctrl+C cancels the run: the user import rolls back with its transaction, a group run stops after its last batch
        // and the next run resumes it.
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        using var host = input.BuildHost();
        if (!ImportTargetGuard.Allows(host.Services, input.TargetFlag, readOnly: input.DryRunFlag))
        {
            return false;
        }

        if (!await ImportTargetGuard.PrepareAsync(host.Services, readOnly: input.DryRunFlag, cancel.Token))
        {
            return false;
        }

        await using var held = input.DryRunFlag ? null : await ImportTargetGuard.TryLockAsync(host.Services, cancel.Token);
        if (!input.DryRunFlag && held is null)
        {
            return false;
        }

        await using var scope = host.Services.CreateAsyncScope();
        LegacyStructureReport report;
        try
        {
            report = await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>()
                .RunAsync(new LegacyStructureRequest(input.ByFlag ?? Environment.UserName, DryRun: input.DryRunFlag, Since: since), cancel.Token, Console.WriteLine);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return ImportTargetGuard.Unexpected(e);
        }

        var text = report.ToText();
        Console.WriteLine(text);
        if (input.ReportFlag is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, text, cancel.Token);
        }

        return report.Complete;
    }
}
