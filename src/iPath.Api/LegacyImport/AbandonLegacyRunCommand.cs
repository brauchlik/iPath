using iPath.Infrastructure;
using iPath.Infrastructure.LegacyImport;
using JasperFx.CommandLine;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.LegacyImport;

public sealed class AbandonLegacyRunInput : NetCoreInput
{
    [Description(ImportTargetGuard.FlagDescription)]
    public string? TargetFlag { get; set; }

    [Description("Only the unfinished runs of this legacy group; default: every group")]
    public int? GroupFlag { get; set; }

    [Description("Who abandons, for the audit entry; defaults to the operating system user")]
    public string? ByFlag { get; set; }
}

// An unfinished command-line run (import-legacy-structure or import-legacy-content stopped by a failure or Ctrl+C) blocks the
// /dev import of its group, and the next command-line run resumes it. This ends such runs where they stopped; the next
// command-line run of the group then starts a new one. Prints counts only; one audit entry with the run ids and the count.
//   dotnet run --project src/iPath.Api -- abandon-legacy-run --target <database name> [--group <legacy id>]
// It takes the import lock, so a run that is still being worked on by another command is never abandoned.
// Exit code 0: done (also when there was nothing to abandon). 2: no or wrong --target, the import lock is not available, or a
// run changed while it was abandoned (nothing is abandoned then).
[Description("Ends the unfinished command-line import runs of a group (or of all groups), so the next run starts fresh", Name = "abandon-legacy-run")]
public sealed class AbandonLegacyRunCommand : JasperFxAsyncCommand<AbandonLegacyRunInput>
{
    public override async Task<bool> Execute(AbandonLegacyRunInput input)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        using var host = input.BuildHost();
        if (!ImportTargetGuard.Allows(host.Services, input.TargetFlag, readOnly: false))
        {
            return false;
        }

        await host.Services.PrepareDatabaseAsync(cancel.Token);
        await using var held = await ImportTargetGuard.TryLockAsync(host.Services, cancel.Token);
        if (held is null)
        {
            return false;
        }

        await using var scope = host.Services.CreateAsyncScope();
        int abandoned;
        try
        {
            abandoned = await scope.ServiceProvider.GetRequiredService<LegacyRunAbandon>().AbandonAsync(input.GroupFlag, input.ByFlag ?? Environment.UserName, cancel.Token);
        }
        catch (DbUpdateConcurrencyException)
        {
            Console.Error.WriteLine("A run changed while it was being abandoned: another command is still working on it. Nothing was abandoned; stop that command and run this again.");
            Environment.ExitCode = 2;
            return false;
        }

        var of = input.GroupFlag is { } group ? $"legacy group {group}" : "all groups";
        Console.WriteLine($"Abandoned {abandoned} unfinished command-line run(s) of {of}.");
        return true;
    }
}
