using iPath.Application.Accounts;
using iPath.Application.Groups;
using iPath.Application.Mail;
using iPath.Domain.Mail;
using iPath.Domain.Notifications;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Mail;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Notifications;

// NOTIF1 rules D1 to D5: one mail per person with, per group whose daily summary is on, the number of case events that reached them since
// that group's last summary, and a link. It runs in the daily cleanup host (at start and every 24 hours), next to the unread digest.
// The events are the person's own CaseNew / CaseComment rows: they already passed the sources, the filter and the rules of N1a, so nothing is
// decided twice. A group whose counting start (GroupSubscription.SummarySince) is younger than the gap waits for the next run; nothing new
// sends nothing. The mail names the group (and its community) beside the count and the link, never a case title, a person or a text. The mail row and the new counting starts are written in one transaction, each start moved only if it still has the value
// this run read, so a second run (a restart, a second host) finds nothing to send.
internal sealed class NotificationSummaryCleanup(OutgoingMailSource source, JobWakeUp wakeUp, AccountSettings account, TimeProvider time, ILogger<NotificationSummaryCleanup> logger)
    : IDailyCleanup
{
    public static readonly TimeSpan MinimumGap = TimeSpan.FromHours(20);

    public string Name => "NotificationSummary";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        var due = (await db.GroupSubscriptions.AsNoTracking()
                .Where(s => s.DailySummary && s.SummarySince != null && s.SummarySince <= now - MinimumGap)
                .ToListAsync(ct))
            .GroupBy(s => s.UserId)
            .ToDictionary(g => g.Key, g => g.ToList());
        if (due.Count == 0 || !(await source.ResolveAsync(ct)).MaySend)
        {
            return;
        }

        var userIds = due.Keys.ToList();
        var candidates = await db.Users.AsNoTracking()
            .Where(User.CanActWhere)
            .Where(u => userIds.Contains(u.Id) && u.AlertsSuspendedOn == null && u.Email != null)
            .Select(u => new { u.Id, u.UserName, u.Email })
            .ToListAsync(ct);
        var groupIds = due.Values.SelectMany(rows => rows.Select(r => r.GroupId)).Distinct().ToList();
        var members = (await EffectiveMembers.Pairs(db)
                .Where(p => userIds.Contains(p.UserId) && groupIds.Contains(p.GroupId))
                .Select(p => new { p.UserId, p.GroupId })
                .ToListAsync(ct))
            .ToHashSet();
        // The names come with the one read for every group of this run, not one per group.
        var names = await db.Groups.AsNoTracking()
            .Where(g => groupIds.Contains(g.Id))
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { g.Id, GroupName = g.Name, CommunityName = c.Name })
            .ToDictionaryAsync(g => g.Id, g => (g.GroupName, g.CommunityName), ct);
        var sent = 0;
        foreach (var user in candidates)
        {
            // A person who left a group keeps the row; it is ignored here.
            var rows = due[user.Id].Where(r => members.Contains(new { UserId = user.Id, r.GroupId })).ToList();
            var lines = await LinesAsync(db, user.Id, rows, names, now, ct);
            if (lines.Count == 0)
            {
                continue;
            }

            if (await SendAsync(services, db, PersonNames.ShownUserName(user.UserName) ?? "there", user.Email!, lines, rows, now, ct))
            {
                sent++;
            }
        }

        if (sent > 0)
        {
            wakeUp.WakeUp([typeof(MailMessage)]);
        }

        logger.LogInformation("Notification summary queued {Count} mails", sent);
    }

    // One query for the person: their case events with the group of the case, counted per group from that group's own counting start.
    private async Task<List<NotificationSummaryLine>> LinesAsync(
        AppDbContext db, Guid userId, List<GroupSubscription> rows, IReadOnlyDictionary<Guid, (string GroupName, string CommunityName)> names, DateTimeOffset now, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var groupIds = rows.Select(r => r.GroupId).ToList();
        var earliest = rows.Min(r => r.SummarySince!.Value);
        var events = await db.Notifications.AsNoTracking()
            .Where(n => n.OwnerId == userId && (n.Kind == NotificationKind.CaseNew || n.Kind == NotificationKind.CaseComment) && n.CaseId != null && n.CreatedOn > earliest && n.CreatedOn <= now)
            .Join(db.Cases.Where(c => groupIds.Contains(c.GroupId)), n => n.CaseId, c => c.Id, (n, c) => new { c.GroupId, n.CreatedOn })
            .ToListAsync(ct);
        return rows
            .Select(r => (r.GroupId, Count: events.Count(e => e.GroupId == r.GroupId && e.CreatedOn > r.SummarySince!.Value)))
            .Where(x => x.Count > 0 && names.ContainsKey(x.GroupId))
            .OrderBy(x => names[x.GroupId].CommunityName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => names[x.GroupId].GroupName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.GroupId)
            .Select(x => new NotificationSummaryLine(x.Count, names[x.GroupId].GroupName, names[x.GroupId].CommunityName, new Uri(account.PublicBaseUrl, $"groups/{x.GroupId}").ToString()))
            .ToList();
    }

    private async Task<bool> SendAsync(
        IServiceProvider services, AppDbContext db, string name, string email, List<NotificationSummaryLine> lines, List<GroupSubscription> rows, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var queued = services.GetRequiredService<IMailQueue>().Enqueue(email, new NotificationSummaryMail(name, lines));
            if (queued.IsFailure)
            {
                return false;
            }

            await db.SaveChangesAsync(ct);
            foreach (var row in rows)
            {
                var since = row.SummarySince;
                var claimed = await db.GroupSubscriptions.Where(s => s.Id == row.Id && s.SummarySince == since)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.SummarySince, now), ct);
                if (claimed == 0)
                {
                    await transaction.RollbackAsync(ct);
                    db.ChangeTracker.Clear();
                    return false;
                }
            }

            await transaction.CommitAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("The notification summary failed with {ExceptionType}", ex.GetType().Name);
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
