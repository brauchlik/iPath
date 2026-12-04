using System.Globalization;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Mail;
using iPath.Domain.Notifications;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.TaskAssignments;

// TASKMAIL1: the one place where a task bell row is written, so the mail and the bell always agree. The rows are added to the handler's unit of
// work (after every read, so a failure leaves nothing half done) and, for a person with "Email me about tasks" on, one mail per row is queued in that same unit: a rolled-back event sends nothing, and
// the handler runs once, so nothing is sent twice (the mail queue's own rule, as for the NOTIF1 summary). The recipients are the ones the callers
// already decided (the TASK1 rules); this adds only the gates of the NOTIF1 summary: a person who can act, alerts not suspended, an address,
// and mail sending possible. The actor is never in the list of rows.
//
// Where this differs from the NOTIF1 summary: the summary is delayed while sending is paused or no sender is set up (it counts again at the next run);
// a task mail is LOST in those cases, by design (no burst of stale mails when sending resumes or a server is configured later). The bell row stays.
//
// Invariant: `db` and the context behind `queue` are the same scoped AppDbContext (IMailQueue adds the mail row to it), so rows and mails are saved by
// the caller's one SaveChanges. Do not call this with another context.
public sealed class TaskMailer(IMailQueue queue, IMailConfiguration mailConfiguration, AccountSettings account, TimeProvider time)
{
    // deadline: of the proposal, for TaskProposed rows only; written out in the server's time zone.
    public async Task WriteAsync(IAppDbContext db, UserManager<User> users, Guid groupId, IReadOnlyCollection<Notification> rows, DateTimeOffset? deadline, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return;
        }

        var ids = rows.Select(r => r.OwnerId).Distinct().ToList();

        // The whole JSON object is read (as in RecipientSettings) and the switch taken from it.
        var opted = (await db.UserProfiles.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.Data }).ToListAsync(ct))
            .Where(p => p.Data.EmailTaskAlerts)
            .Select(p => p.Id)
            .ToList();
        // Not paused and a sender exists (the two halves of the summary's MaySend); the cheap reads come first.
        var mailing = opted.Count > 0
            && (await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.SendingPaused != true
            && await mailConfiguration.SourceAsync(ct) != MailSource.None;
        if (!mailing)
        {
            db.Notifications.AddRange(rows);
            return;
        }

        var people = await users.Users.AsNoTracking()
            .Where(User.CanActWhere)
            .Where(u => opted.Contains(u.Id) && u.AlertsSuspendedOn == null && u.Email != null)
            .Select(u => new { u.Id, u.UserName, u.Email })
            .ToDictionaryAsync(u => u.Id, ct);
        var names = await db.Groups.AsNoTracking()
            .Where(g => g.Id == groupId)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { GroupName = g.Name, CommunityName = c.Name })
            .SingleOrDefaultAsync(ct);

        // Everything is read before anything is added, so a failing read leaves neither the rows nor a mail (the automatic assignment catches it).
        db.Notifications.AddRange(rows);
        if (names is null)
        {
            return;
        }

        foreach (var row in rows.Where(r => r.CaseId is not null && people.ContainsKey(r.OwnerId)))
        {
            var person = people[row.OwnerId];
            var when = row.Kind == NotificationKind.TaskProposed ? Written(deadline) : null;
            var model = new TaskEventMail(PersonNames.ShownUserName(person.UserName) ?? "there", row.Kind.ToString(), names.GroupName, names.CommunityName, when, account.CaseLink(row.CaseId!.Value));

            // A refused address (it passed validation when it was saved) leaves the bell row as it is.
            _ = queue.Enqueue(person.Email, model);
        }
    }

    private string? Written(DateTimeOffset? deadline)
    {
        if (deadline is not { } at)
        {
            return null;
        }

        var zone = time.LocalTimeZone;
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var offset = local.Offset;
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        return $"{local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} (UTC{sign}{offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture)})";
    }
}
