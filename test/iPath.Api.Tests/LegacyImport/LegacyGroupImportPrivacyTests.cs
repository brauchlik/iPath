using iPath.Api.Tests.Infrastructure;
using iPath.Domain.LegacyImport;
using iPath.Domain.Jobs;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// IMPORT-PRIVACY1 fix round: the admin job path. An unexpected exception of a group import is stored as its type name only (the job's
// error text, the run's error in the admin view); a message that carries a value (a driver's "Duplicate entry '<value>'") is in no
// log line, stored run log line, audit entry, job error or admin response.
public abstract partial class LegacyGroupImportTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_UnexpectedExceptionWithAValueInItsMessage_JobErrorAndEveryChannelHoldTheTypeNameOnly()
    {
        var fault = ImportPrivacyData.Fault.New();
        var (group, _, _) = await SmallGroupAsync();
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        hooks.AfterBatch = (_, _) => throw fault.Exception();
        var logsBefore = _factory.Logs.Events.Count;
        var client = await DeveloperAdminAsync();
        Guid run;
        LegacyGroupImportJob? job;
        try
        {
            run = await StartAsync(client, group);
            job = await WaitForJobAsync(run, j => j.Status == JobStatus.Queued && j.Attempts == 1);
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        job.Should().NotBeNull();
        job!.LastError.Should().Be(nameof(InvalidOperationException));
        var shown = await client.GetStringAsync($"/api/dev/legacy-import/runs/{run}", Ct);
        var logs = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        var runLog = await _factory.WithDbContextAsync(db => db.LegacyImportLogLines.AsNoTracking().Select(l => l.Text).ToListAsync(Ct));
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Select(e => e.ObjectType + "|" + e.ObjectId + "|" + e.Action + "|" + e.Payload).ToListAsync(Ct));
        logs.Should().Contain(l => l.Contains(nameof(InvalidOperationException), StringComparison.Ordinal), "the failed attempt is logged by its type name");
        runLog.Should().NotBeEmpty();
        audit.Should().NotBeEmpty();

        ImportPrivacyData.AssertNoSentinel(
            logs.Select(l => ("a log line", l))
                .Concat(runLog.Select(l => ("a stored run log line", l)))
                .Concat(audit.Select(a => ("an audit entry", a)))
                .Concat([("the job's last error", job.LastError!), ("the admin view of the run", shown)]),
            fault.Sentinels);
    }
}
