using iPath.Domain.Cases;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.UploadLinks;

// UPLINK1, the import owner's condition: the table has no foreign keys, so this daily job is the safety net behind "a link of a case or an account that is gone never works" (the sign-in
// already refuses such a link at use time). It deletes the links of a case that does not exist, that was removed (a re-run of the import removes cases the old system removed) or that is a
// trashed draft, and the links of an account that does not exist (an erased user: the creator id and the use history are personal data, also on other people's cases). A re-run of the
// import never writes this table; a case that comes back after one has no link. Links that are dead (revoked or expired) go as well, a week after they died.
internal sealed class UploadLinkCleanup(TimeProvider time, ILogger<UploadLinkCleanup> logger) : IDailyCleanup
{
    public static readonly TimeSpan DeadRetention = TimeSpan.FromDays(7);

    public string Name => "UploadLinks";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var cutoff = time.GetUtcNow() - DeadRetention;

        var ofCases = await db.UploadLinks
            .Where(l => !db.Cases.Any(c => c.Id == l.CaseId && c.State != CaseState.Removed && c.TrashedOn == null))
            .ExecuteDeleteAsync(ct);
        var ofAccounts = await db.UploadLinks
            .Where(l => !db.Users.Any(u => u.Id == l.CreatedById))
            .ExecuteDeleteAsync(ct);
        var dead = await db.UploadLinks
            .Where(l => (l.RevokedOn != null && l.RevokedOn < cutoff) || l.ExpiresOn < cutoff)
            .ExecuteDeleteAsync(ct);
        logger.LogInformation("Upload link cleanup deleted {Cases} links of missing, removed or trashed cases, {Accounts} links of missing accounts and {Dead} dead links", ofCases, ofAccounts, dead);
    }
}
