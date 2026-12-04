using iPath.Infrastructure;
using iPath.Infrastructure.LegacyImport;
using JasperFx.CommandLine;

namespace iPath.Api.LegacyImport;

public sealed class ImportLegacyUsersInput : NetCoreInput
{
    [Description("Validate and write the report only; no account is written")]
    public bool DryRunFlag { get; set; }

    [Description(ImportTargetGuard.FlagDescription)]
    public string? TargetFlag { get; set; }

    [Description("Also write the report (counts and legacy ids only) to this file, outside the repository")]
    public string? ReportFlag { get; set; }

    [Description("Who starts the run, for the audit entry; defaults to the operating system user")]
    public string? ByFlag { get; set; }
}

// A command of the host, not an endpoint: the import runs on the operator's machine or the server's shell, with the
// legacy connection string from user secrets or the environment, outside any request (no time limit, no exposure to
// the network).
//   dotnet run --project src/iPath.Api -- import-legacy-users --target <database name> [--report <path>]
//   dotnet run --project src/iPath.Api -- import-legacy-users --dry-run --report <path>   (read-only: no --target needed)
[Description("Imports the users of the legacy iPath (dry run or real run; re-runnable)", Name = "import-legacy-users")]
public sealed class ImportLegacyUsersCommand : JasperFxAsyncCommand<ImportLegacyUsersInput>
{
    public override async Task<bool> Execute(ImportLegacyUsersInput input)
    {
        if (input.ReportFlag is { Length: > 0 } reportPath && InsideWorkingTree(reportPath))
        {
            Console.Error.WriteLine("Write the report outside the repository's working tree.");
            return false;
        }

        // Ctrl+C cancels the run; a real run that has not committed rolls back with its transaction.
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
        var import = scope.ServiceProvider.GetRequiredService<LegacyUserImport>();
        LegacyImportReport report;
        try
        {
            report = await import.RunAsync(new LegacyImportRequest(input.DryRunFlag, input.ByFlag ?? Environment.UserName), cancel.Token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return ImportTargetGuard.Unexpected(e);
        }

        // Straight to the console: the report is counts, legacy ids and reason codes only, never a name or an address.
        var text = report.ToText();
        Console.WriteLine(text);
        if (input.ReportFlag is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, text, cancel.Token);
        }

        return true;
    }

    // Inside a git working tree: some directory from the file's up to the root holds ".git".
    public static bool InsideWorkingTree(string path) => WorkingTree.Contains(path);
}
