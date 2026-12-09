using iPath.Application.Accounts;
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

// E1 rules D1 to D5 (NOTIF3: only for people who switched "E-mail me when I have unread messages" on): one mail per eligible user, "You have n unread messages", count and link only. It runs in the daily cleanup host
// (at start and every 24 hours), so a restart cannot nudge twice (the 20 hour guard and "the count has grown" see to that).
// The job writes the mail row and two columns of the user (a set-based update: the account's concurrency and audit stamps are not
// touched), in one transaction per user; never the profile.
internal sealed class UnreadDigestCleanup(OutgoingMailSource source, JobWakeUp wakeUp, AccountSettings account, TimeProvider time, ILogger<UnreadDigestCleanup> logger)
    : IDailyCleanup
{
    public static readonly TimeSpan MinimumGap = TimeSpan.FromHours(20);

    public string Name => "UnreadDigest";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var unread = await db.Notifications.AsNoTracking()
            .Where(n => n.Kind == NotificationKind.Message && n.ReadOn == null)
            .GroupBy(n => n.OwnerId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.UserId, g => g.Count, ct);

        var nudged = await db.Users.AsNoTracking()
            .Where(u => u.DigestNudgedCount != null)
            .Select(u => new { u.Id, Count = u.DigestNudgedCount!.Value })
            .ToListAsync(ct);
        if (unread.Count == 0 && nudged.Count == 0)
        {
            return;
        }

        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        await LowerStaleCountsAsync(db, nudged.Select(n => (n.Id, n.Count)), unread, ct);

        if (unread.Count == 0 || !(await source.ResolveAsync(ct)).MaySend)
        {
            return;
        }

        // NOTIF3: the digest is opt-in ("E-mail me when I have unread messages", off by default). The whole JSON object is read and the switch taken from it
        // (as in RecipientSettings). Staying off the list also leaves DigestSentOn / DigestNudgedCount alone, so a person who switches it on later is
        // nudged for what is unread by then.
        var ids = unread.Keys.ToList();
        var opted = (await db.UserProfiles.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.Data }).ToListAsync(ct))
            .Where(p => p.Data.EmailUnreadMessages)
            .Select(p => p.Id)
            .ToList();
        var candidates = await db.Users.AsNoTracking()
            .Where(User.CanActWhere)
            .Where(u => opted.Contains(u.Id) && u.AlertsSuspendedOn == null && u.Email != null)
            .Select(u => new { u.Id, u.UserName, u.Email, u.DigestSentOn, u.DigestNudgedCount })
            .ToListAsync(ct);
        var sent = 0;
        foreach (var user in candidates)
        {
            var count = unread[user.Id];
            if (count <= (user.DigestNudgedCount ?? 0) || (user.DigestSentOn is { } last && last > now - MinimumGap))
            {
                continue;
            }

            if (await SendAsync(services, db, user.Id, PersonNames.ShownUserName(user.UserName) ?? "there", user.Email!, count, user.DigestSentOn, now, ct))
            {
                sent++;
            }
        }

        if (sent > 0)
        {
            wakeUp.WakeUp([typeof(MailMessage)]);
        }

        logger.LogInformation("Unread digest queued {Count} mails", sent);
    }

    // They read some: the count that counts as "already nudged" follows them down, so new messages nudge again (D4).
    private static async Task LowerStaleCountsAsync(AppDbContext db, IEnumerable<(Guid Id, int Count)> nudged, IReadOnlyDictionary<Guid, int> unread, CancellationToken ct)
    {
        foreach (var (id, count) in nudged)
        {
            var current = unread.GetValueOrDefault(id);
            if (current < count)
            {
                int? lowered = current == 0 ? null : current;
                await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.DigestNudgedCount, lowered), ct);
            }
        }
    }

    // lastSent: what this run read; if another run has nudged since, the update matches no row and this mail is rolled back.
    private async Task<bool> SendAsync(IServiceProvider services, AppDbContext db, Guid userId, string name, string email, int count, DateTimeOffset? lastSent, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var queued = services.GetRequiredService<IMailQueue>().Enqueue(email, new UnreadDigestMail(name, count, account.PublicBaseUrl.ToString()));
            if (queued.IsFailure)
            {
                return false;
            }

            await db.SaveChangesAsync(ct);
            var claimed = await db.Users.Where(u => u.Id == userId && u.DigestSentOn == lastSent)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.DigestSentOn, now).SetProperty(u => u.DigestNudgedCount, count), ct);
            if (claimed == 0)
            {
                await transaction.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return false;
            }

            await transaction.CommitAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("The unread digest for user {UserId} failed with {ExceptionType}", userId, ex.GetType().Name);
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
