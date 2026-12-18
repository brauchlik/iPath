using System.Globalization;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.Devices;
using iPath.Application.Groups;
using iPath.Application.TaskAssignments;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Notifications;

// N1a rule table: the N1a report (project archive) (N, E, M, P). Every query and command here acts on the caller's own rows only;
// another owner's row answers like one that does not exist.
public enum NotificationFilter
{
    All,
    Messages,
    Cases,
}

// Text: a message's plain text, null for a case event (the UI words it by Kind). CaseTitle, GroupId and GroupName: only while the
// reader sees the case now. Actor: who sent, commented or published, as on the case page.
public sealed record NotificationDto(
    Guid Id,
    NotificationKind Kind,
    string? Text,
    PersonDto? Actor,
    Guid? CaseId,
    string? CaseTitle,
    Guid? GroupId,
    string? GroupName,
    DateTimeOffset CreatedOn,
    bool Read);

// TasksWaiting (TASK1a): tasks proposed to the caller that they may still act on, for the bell menu's badge. Not an unread notification, so it is
// not in Total. Left out of the JSON while it is 0, so the bell's count event is byte for byte what it was before tasks.
public sealed record UnreadCountDto(
    int Total,
    int Messages,
    int Cases,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int TasksWaiting = 0);

// NextCursor: pass it as Cursor for the next (older) page; null on the last page (N1b rule L1).
public sealed record NotificationPageDto(IReadOnlyList<NotificationDto> Items, string? NextCursor);

// N2 (the maintainer, 19 Nov): an owner banned in their case's group or in the group's community gets no case event about it. The one predicate
// behind both sides: the producers ask it before a row is written, the reads (list, counts, stream, mark and delete) leave out the rows
// that already exist. A message is a person's own and stays. Lifting the ban brings the old rows back.
internal static class BannedRecipients
{
    public static IQueryable<Guid> CaseIds(IAppDbContext db, Guid userId) =>
        db.Cases
            .Where(c => c.OwnerId == userId
                && (db.GroupMembers.Any(b => b.GroupId == c.GroupId && b.UserId == userId && b.Role == GroupRole.Banned)
                    || db.Groups.Any(g => g.Id == c.GroupId
                        && db.CommunityMemberships.Any(m => m.CommunityId == g.CommunityId && m.UserId == userId && m.Role == CommunityRole.Banned))))
            .Select(c => c.Id);

    public static Task<bool> IsBannedAsync(IAppDbContext db, Guid userId, Guid caseId, CancellationToken ct) =>
        CaseIds(db, userId).AnyAsync(id => id == caseId, ct);

    public static IQueryable<Notification> Without(IAppDbContext db, IQueryable<Notification> rows, Guid userId)
    {
        var banned = CaseIds(db, userId);
        return rows.Where(n => n.Kind == NotificationKind.Message || n.CaseId == null || !banned.Contains(n.CaseId.Value));
    }
}

internal static class OwnNotifications
{
    public const int PageSize = 50;

    public static IQueryable<Notification> Of(IAppDbContext db, Guid ownerId, NotificationFilter filter)
    {
        var own = BannedRecipients.Without(db, db.Notifications.Where(n => n.OwnerId == ownerId), ownerId);
        return filter switch
        {
            NotificationFilter.Messages => own.Where(n => n.Kind == NotificationKind.Message),
            NotificationFilter.Cases => own.Where(n => n.Kind != NotificationKind.Message),
            _ => own,
        };
    }

    public static async Task<UnreadCountDto> UnreadAsync(IAppDbContext db, Guid ownerId, CancellationToken ct)
    {
        var unread = BannedRecipients.Without(db, db.Notifications.Where(n => n.OwnerId == ownerId && n.ReadOn == null), ownerId);
        var messages = await unread.CountAsync(n => n.Kind == NotificationKind.Message, ct);
        var cases = await unread.CountAsync(n => n.Kind != NotificationKind.Message, ct);
        var waiting = await TaskRules.ActionableOf(db, ownerId).CountAsync(t => t.State == TaskState.Proposed, ct);
        return new UnreadCountDto(messages + cases, messages, cases, waiting);
    }

    // The cursor is a value (created, id), applied after the owner filter (rule L2): it can only select the caller's own rows.
    public static string CursorOf(Notification row) => $"{row.CreatedOn.UtcTicks}.{row.Id:N}";

    public static bool TryParseCursor(string? cursor, out (DateTimeOffset At, Guid Id) position)
    {
        position = default;
        var parts = cursor?.Split('.');
        if (parts is not [var ticks, var id]
            || !long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var utcTicks)
            || utcTicks < DateTimeOffset.MinValue.UtcTicks || utcTicks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParseExact(id, "N", out var rowId))
        {
            return false;
        }

        position = (new DateTimeOffset(utcTicks, TimeSpan.Zero), rowId);
        return true;
    }
}

public sealed record GetNotifications(NotificationFilter Filter = NotificationFilter.All, string? Cursor = null) : IQuery<Result<NotificationPageDto, Error>>;

public static class GetNotificationsHandler
{
    public static async Task<Result<NotificationPageDto, Error>> Handle(
        GetNotifications query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var own = OwnNotifications.Of(db, actor.Value.UserId, query.Filter).AsNoTracking();
        if (query.Cursor is not null)
        {
            if (!OwnNotifications.TryParseCursor(query.Cursor, out var position))
            {
                return NotificationErrors.InvalidCursor;
            }

            var (at, id) = position;
            own = own.Where(n => n.CreatedOn < at || (n.CreatedOn == at && n.Id.CompareTo(id) < 0));
        }

        var window = await own
            .OrderByDescending(n => n.CreatedOn)
            .ThenByDescending(n => n.Id)
            .Take(OwnNotifications.PageSize + 1)
            .ToListAsync(ct);
        var rows = window.Take(OwnNotifications.PageSize).ToList();
        var next = window.Count > rows.Count ? OwnNotifications.CursorOf(rows[^1]) : null;
        var caseIds = rows.Where(n => n.CaseId is not null).Select(n => n.CaseId!.Value).Distinct().ToList();
        var cases = await ContentAccess.ViewableCases(db, actor.Value)
            .Where(c => caseIds.Contains(c.Id))
            .Join(db.Groups, c => c.GroupId, g => g.Id, (c, g) => new { c.Id, c.Title, GroupId = g.Id, GroupName = g.Name })
            .ToDictionaryAsync(c => c.Id, ct);
        var actorIds = rows.Where(n => n.ActorId is not null).Select(n => n.ActorId!.Value).Distinct().ToList();
        var people = await People.LoadAsync(users, db, actorIds, ct);
        var items = rows.Select(n =>
        {
            // A case the reader does not see now is not named at all (fix round 1, S4); a case event then also loses its actor, while a
            // message keeps its sender.
            var seen = n.CaseId is { } id ? cases.GetValueOrDefault(id) : null;
            var message = n.Kind == NotificationKind.Message;
            return new NotificationDto(
                n.Id,
                n.Kind,
                message ? n.Subject : null,
                n.ActorId is { } a && (message || seen is not null) ? People.Of(people, a) : null,
                seen?.Id,
                seen?.Title,
                seen?.GroupId,
                seen?.GroupName,
                n.CreatedOn,
                n.ReadOn is not null);
        }).ToList();
        return new NotificationPageDto(items, next);
    }
}

// The bell's poll: cheap, two counts on the owner's index.
public sealed record GetUnreadNotificationCount : IQuery<Result<UnreadCountDto, Error>>;

public static class GetUnreadNotificationCountHandler
{
    public static async Task<Result<UnreadCountDto, Error>> Handle(
        GetUnreadNotificationCount query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return await OwnNotifications.UnreadAsync(db, actor.Value.UserId, ct);
    }
}

// The live stream's check (N1b rules S2, S9), at the start and before every heartbeat and event: the caller can act now (the
// authorizer reads the account from the database) and the session's security stamp is still the stored one (a lock, ban,
// password change or break-glass rotates it). Answers the caller's unread counts.
public sealed record CheckNotificationStream(string? SecurityStamp) : IQuery<Result<UnreadCountDto, Error>>;

public static class CheckNotificationStreamHandler
{
    public static async Task<Result<UnreadCountDto, Error>> Handle(
        CheckNotificationStream query,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        UserManager<User> users,
        IAppDbContext db,
        MobileSettings mobile,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // A paired device has no session stamp (a new password does not end it); its row decides, as it did when the stream opened.
        if (currentUser.DeviceId is { } deviceId)
        {
            var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == deviceId && d.AccountId == actor.Value.UserId, ct);
            if (device is null || !device.IsActive(clock.UtcNow, mobile.TokenUnusedFor))
            {
                return NotificationErrors.SessionEnded;
            }
        }
        else
        {
            var stamp = await users.Users.AsNoTracking().Where(u => u.Id == actor.Value.UserId).Select(u => u.SecurityStamp).SingleOrDefaultAsync(ct);
            if (stamp is null || !string.Equals(stamp, query.SecurityStamp, StringComparison.Ordinal))
            {
                return NotificationErrors.SessionEnded;
            }
        }

        return await OwnNotifications.UnreadAsync(db, actor.Value.UserId, ct);
    }
}

public sealed record MarkNotificationRead(Guid NotificationId);

public static class MarkNotificationReadHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        MarkNotificationRead command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await OwnNotifications.Of(db, actor.Value.UserId, NotificationFilter.All).SingleOrDefaultAsync(n => n.Id == command.NotificationId, ct);
        if (row is null)
        {
            return NotificationErrors.NotFound;
        }

        row.MarkRead(clock.UtcNow);
        return Unit.Value;
    }
}

public sealed record MarkAllNotificationsRead(NotificationFilter Filter = NotificationFilter.All);

public static class MarkAllNotificationsReadHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        MarkAllNotificationsRead command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var unread = await OwnNotifications.Of(db, actor.Value.UserId, command.Filter).Where(n => n.ReadOn == null).ToListAsync(ct);
        foreach (var row in unread)
        {
            row.MarkRead(clock.UtcNow);
        }

        return Unit.Value;
    }
}

// A hard delete, by the recipient, of a message only (N1a); a case event answers 409.
public sealed record DeleteNotification(Guid NotificationId);

public static class DeleteNotificationHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        DeleteNotification command,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await OwnNotifications.Of(db, actor.Value.UserId, NotificationFilter.All).SingleOrDefaultAsync(n => n.Id == command.NotificationId, ct);
        if (row is null)
        {
            return NotificationErrors.NotFound;
        }

        if (row.Kind != NotificationKind.Message)
        {
            return NotificationErrors.NotAMessage;
        }

        db.Notifications.Remove(row);
        return Unit.Value;
    }
}

// The maintainer's rule (N1a fix round 1): the recipient exists, can act, has not turned messages off, and is not the sender; no shared group.
// One query, the same work whether or not the account exists (S5). The message endpoint and the person card's canMessage both ask
// this, so the button is offered exactly when a message would be accepted (N1b, R-S2).
public static class MessageRecipients
{
    public static async Task<bool> AcceptsAsync(UserManager<User> users, IAppDbContext db, Guid recipientId, Guid senderId, CancellationToken ct)
    {
        var recipient = await users.Users.AsNoTracking()
            .Where(u => u.Id == recipientId)
            .Where(User.CanActWhere)
            .Select(u => new { u.Id, Blocked = db.UserProfiles.Where(p => p.Id == u.Id).Select(p => (bool?)p.Data.InAppMessagesBlocked).FirstOrDefault() })
            .SingleOrDefaultAsync(ct);
        return recipient is not null && recipient.Id != senderId && recipient.Blocked != true;
    }
}

// "Send message" (N1a rule M, the maintainer): any signed-in user who can act may message anyone who can act and has not blocked messages.
// Text: plain, at most Notification.MessageMaxLength. CaseId: "About this case", a case the sender sees that is not a draft; it is
// checked before the recipient, so a bad case id says nothing about the recipient. The rate limit per sender is the endpoint's.
public sealed record SendMessage(Guid RecipientId, string? Text, Guid? CaseId = null);

public static class SendMessageHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        SendMessage command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var text = Notification.MessageText(command.Text);
        if (text.IsFailure)
        {
            return text.Error;
        }

        if (command.CaseId is { } caseId
            && !await ContentAccess.VisibleCases(db, actor.Value).AnyAsync(c => c.Id == caseId && c.State != CaseState.Draft, ct))
        {
            return CaseErrors.NotFound;
        }

        // Unknown, cannot act, blocked and self are one answer.
        if (!await MessageRecipients.AcceptsAsync(users, db, command.RecipientId, actor.Value.UserId, ct))
        {
            return NotificationErrors.NotAllowed;
        }

        var now = clock.UtcNow;
        db.Notifications.Add(Notification.Message(Guid.CreateVersion7(now), command.RecipientId, actor.Value.UserId, text.Value, command.CaseId, now));
        return Unit.Value;
    }
}

// The two case events of N1a (rule table E), written in the handler's own save. Never for the actor; only to people who can act
// and see the case now. A comment of a blind case never (H1 X4, the maintainer 8 Nov: blind opinions are online only; no notification while
// blind, none on reveal), whoever would see it. NOTIF1: who among those people gets the event is decided by RecipientSettings (sources
// and body-site filter); a person who is none of the N1a recipients is never a candidate.
internal static class CaseNotifications
{
    // NOTIF5: the e-mail channel of the same event. Its recipients are found by exactly the rules of the bell rows (the owner told only when OwnerMayBeToldAsync holds, the
    // "any case" people only for a published case and only while they are effective members who can act, never the author, the body-site filter), with the e-mail bits in
    // place of the bell bits; CommentMailer adds the mail's own guards. The owner who is both an "any case" and a "my case" person is one recipient, so one mail.
    public static async Task OnCommentAsync(IAppDbContext db, UserManager<User> users, CommentMailer mailer, Case @case, Comment comment, DateTimeOffset now, CancellationToken ct)
    {
        if (@case.CommentsHiddenUntilOwnComment)
        {
            return;
        }

        var ownerId = @case.OwnerId;
        var authorId = comment.AuthorId;
        var ownerMayHear = ownerId != authorId && await OwnerMayBeToldAsync(db, users, @case, ct);
        var settings = await RecipientSettings.LoadAsync(db, @case.GroupId, [ownerId], ct);
        var recipients = new List<Guid>();
        var mailed = new List<Guid>();
        if (ownerMayHear && settings.GetsComment(ownerId, true, @case.BodySiteCode))
        {
            recipients.Add(ownerId);
        }

        if (ownerMayHear && settings.GetsCommentMail(ownerId, true, @case.BodySiteCode))
        {
            mailed.Add(ownerId);
        }

        // The group's people who asked for every comment (bell or e-mail): effective members who can act, and only for a case its members see (published).
        var wanting = settings.WantingAnyComment().Concat(settings.WantingAnyCommentMail()).Where(id => id != authorId && id != ownerId).Distinct().ToList();
        if (@case.State == CaseState.Published && wanting.Count > 0)
        {
            var members = EffectiveMembers.Pairs(db).Where(p => p.GroupId == @case.GroupId).Select(p => p.UserId);
            var others = await users.Users.Where(User.CanActWhere)
                .Where(u => wanting.Contains(u.Id) && members.Contains(u.Id))
                .Select(u => u.Id)
                .ToListAsync(ct);
            recipients.AddRange(others.Where(id => settings.GetsComment(id, false, @case.BodySiteCode)));
            mailed.AddRange(others.Where(id => settings.GetsCommentMail(id, false, @case.BodySiteCode)));
        }

        foreach (var recipient in recipients)
        {
            db.Notifications.Add(Notification.CaseComment(Guid.CreateVersion7(now), recipient, authorId, @case.Id, now));
        }

        await mailer.QueueAsync(db, users, settings, @case, comment, mailed, recipients.ToHashSet(), ownerMayHear, now, ct);
    }

    // The N1a checks for the owner: can act, not banned in the case's group or community, still sees the case.
    private static async Task<bool> OwnerMayBeToldAsync(IAppDbContext db, UserManager<User> users, Case @case, CancellationToken ct)
    {
        var ownerId = @case.OwnerId;
        if (!await users.Users.Where(User.CanActWhere).AnyAsync(u => u.Id == ownerId, ct)
            || await BannedRecipients.IsBannedAsync(db, ownerId, @case.Id, ct))
        {
            return false;
        }

        var owner = new Actor(ownerId, await IsSystemAdminAsync(db, ownerId, ct), false, null);
        return await ContentAccess.VisibleCases(db, owner).AnyAsync(c => c.Id == @case.Id, ct);
    }

    // The first publication only; the caller checks that the case was never published before.
    // NOTIF3: the bell row and the mail are two channels with their own sources (a person may have either, both or none); the filters are shared.
    public static async Task OnFirstPublicationAsync(
        IAppDbContext db, UserManager<User> users, NewCaseMailer mailer, Case @case, Guid actorId, DateTimeOffset now, CancellationToken ct)
    {
        var members = EffectiveMembers.Pairs(db).Where(p => p.GroupId == @case.GroupId).Select(p => p.UserId);
        var recipients = await users.Users.Where(User.CanActWhere)
            .Where(u => u.Id != actorId && members.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync(ct);
        var settings = await RecipientSettings.LoadAsync(db, @case.GroupId, recipients, ct);
        // CFIELD1: in a group that hides the case type the person's case-type filter has nothing to filter on, so it lets every case pass.
        var caseTypeShown = await CaseFieldSetting.ShowCaseTypeAsync(db, @case.GroupId, ct);
        var told = recipients.Where(id => settings.GetsNewCase(id, @case.BodySiteCode, @case.CaseType, caseTypeShown)).ToList();
        foreach (var recipient in told)
        {
            db.Notifications.Add(Notification.CaseNew(Guid.CreateVersion7(now), recipient, actorId, @case.Id, now));
        }

        var mailed = recipients.Where(id => settings.GetsNewCaseMail(id, @case.BodySiteCode, @case.CaseType, caseTypeShown)).ToList();
        await mailer.QueueAsync(db, users, settings, @case, mailed, told.ToHashSet(), now, ct);
    }

    private static Task<bool> IsSystemAdminAsync(IAppDbContext db, Guid userId, CancellationToken ct) =>
        db.UserRoles.AnyAsync(r => r.UserId == userId && db.Roles.Any(role => role.Id == r.RoleId && role.Name == Roles.Admin), ct);
}
