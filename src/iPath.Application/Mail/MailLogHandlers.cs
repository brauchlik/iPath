using System.Text.Json;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Mail;

public enum MailLogState
{
    Queued,
    Sent,
    Failed,
}

// E1 rule L1: one row of the mail queue as the log shows it. No body, no template inputs.
public sealed record MailLogRow(
    Guid Id,
    DateTimeOffset CreatedOn,
    DateTimeOffset? FinishedOn,
    string Type,
    string Recipient,
    Guid? UserId,
    string? UserName,
    MailLogState State,
    int Attempts,
    string? Details);

public sealed record MailLogCounts(int All, int Queued, int Sent, int Failed);

public sealed record SearchMailLog(
    string? Search,
    MailLogState? State,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int Page = 1,
    int PageSize = 25) : IQuery<Result<PagedResult<MailLogRow>, Error>>;

public sealed record CountMailLog(string? Search, DateTimeOffset? From, DateTimeOffset? To) : IQuery<Result<MailLogCounts, Error>>;

internal static class MailLogQueries
{
    public const int MaxSearchLength = 100;

    public static IQueryable<MailMessage> Narrow(IQueryable<MailMessage> mails, string? search, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start)
        {
            mails = mails.Where(m => m.CreatedOn >= start);
        }

        if (to is { } end)
        {
            mails = mails.Where(m => m.CreatedOn < end);
        }

        var needle = search?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(needle))
        {
            needle = needle.Length > MaxSearchLength ? needle[..MaxSearchLength] : needle;
            mails = mails.Where(m => m.Recipient.ToLower().Contains(needle));
        }

        return mails;
    }

    public static IQueryable<MailMessage> InState(IQueryable<MailMessage> mails, MailLogState state) => state switch
    {
        MailLogState.Sent => mails.Where(m => m.Status == JobStatus.Succeeded),
        MailLogState.Failed => mails.Where(m => m.Status == JobStatus.Failed),
        _ => mails.Where(m => m.Status == JobStatus.Queued || m.Status == JobStatus.Processing),
    };

    public static MailLogState StateOf(JobStatus status) => status switch
    {
        JobStatus.Succeeded => MailLogState.Sent,
        JobStatus.Failed => MailLogState.Failed,
        _ => MailLogState.Queued,
    };

    public static string TypeOf(string templateName) => templateName switch
    {
        "NewApplicationAlert" or "NewRegistrationAlert" => "Admin alert",
        UnreadDigestMail.Name or NotificationSummaryMail.Name or TaskEventMail.Name => "Notification",
        _ => "Account",
    };
}

public static class SearchMailLogHandler
{
    public static async Task<Result<PagedResult<MailLogRow>, Error>> Handle(
        SearchMailLog query,
        IAuthorizer authorizer,
        IAppDbContext db,
        UserManager<User> users,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > ListRequest.MaxPageSize)
        {
            return ListErrors.InvalidPage;
        }

        var mails = MailLogQueries.Narrow(db.MailMessages, query.Search, query.From, query.To);
        if (query.State is { } state)
        {
            mails = MailLogQueries.InState(mails, state);
        }

        var total = await mails.CountAsync(ct);
        var page = await mails
            .OrderByDescending(m => m.CreatedOn)
            .ThenByDescending(m => m.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(m => new { m.Id, m.CreatedOn, m.FinishedOn, m.TemplateName, m.Recipient, m.Status, m.Attempts, m.Subject, m.LastError })
            .ToListAsync(ct);

        var addresses = page.Select(m => m.Recipient.ToUpperInvariant()).Distinct().ToList();
        var owners = addresses.Count == 0
            ? []
            : await users.Users.AsNoTracking()
                .Where(u => addresses.Contains(u.NormalizedEmail!))
                .Select(u => new { u.Id, u.UserName, u.NormalizedEmail })
                .ToDictionaryAsync(u => u.NormalizedEmail!, ct);

        var rows = page.Select(m =>
        {
            owners.TryGetValue(m.Recipient.ToUpperInvariant(), out var owner);
            var state = MailLogQueries.StateOf(m.Status);
            return new MailLogRow(
                m.Id,
                m.CreatedOn,
                m.FinishedOn,
                MailLogQueries.TypeOf(m.TemplateName),
                m.Recipient,
                owner?.Id,
                owner is null ? null : PersonNames.ShownUserName(owner.UserName),
                state,
                m.Attempts,
                state == MailLogState.Sent ? m.Subject : m.LastError ?? m.Subject);
        }).ToList();
        return new PagedResult<MailLogRow>(rows, query.Page, query.PageSize, total);
    }
}

public static class CountMailLogHandler
{
    public static async Task<Result<MailLogCounts, Error>> Handle(CountMailLog query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var byStatus = await MailLogQueries.Narrow(db.MailMessages, query.Search, query.From, query.To)
            .GroupBy(m => m.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        int Of(MailLogState state) => byStatus.Where(g => MailLogQueries.StateOf(g.Status) == state).Sum(g => g.Count);
        return new MailLogCounts(byStatus.Sum(g => g.Count), Of(MailLogState.Queued), Of(MailLogState.Sent), Of(MailLogState.Failed));
    }
}

// P5: the Sending card.
public sealed record MailSendingStatus(
    MailSource Source,
    bool Paused,
    DateTimeOffset? PausedOn,
    string? PausedBy,
    DateTimeOffset? LastSentOn,
    int Queued,
    int FailedToday,
    int SuspendedAlerts);

public sealed record GetMailSendingStatus : IQuery<Result<MailSendingStatus, Error>>;

public static class GetMailSendingStatusHandler
{
    public static async Task<Result<MailSendingStatus, Error>> Handle(
        GetMailSendingStatus query,
        IAuthorizer authorizer,
        IAppDbContext db,
        UserManager<User> users,
        IMailConfiguration mail,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var startOfDay = new DateTimeOffset(clock.UtcNow.UtcDateTime.Date, TimeSpan.Zero);
        var lastSent = await db.MailMessages.Where(m => m.Status == JobStatus.Succeeded).OrderByDescending(m => m.FinishedOn).Select(m => m.FinishedOn).FirstOrDefaultAsync(ct);
        var queued = await db.MailMessages.CountAsync(m => m.Status == JobStatus.Queued || m.Status == JobStatus.Processing, ct);
        var failedToday = await db.MailMessages.CountAsync(m => m.Status == JobStatus.Failed && m.FinishedOn >= startOfDay, ct);
        var suspended = await users.Users.CountAsync(u => u.AlertsSuspendedOn != null, ct);
        return new MailSendingStatus(
            await mail.SourceAsync(ct),
            row?.SendingPaused == true,
            row?.Settings.SendingPausedOn,
            await GetMailSettingsHandler.PausedByAsync(db, row, ct),
            lastSent,
            queued,
            failedToday,
            suspended);
    }
}

// B5.
public sealed record SuspendedAlertUser(Guid UserId, string? UserName, string? Address, DateTimeOffset Since);

public sealed record ListSuspendedAlerts(int Page = 1, int PageSize = 50) : IQuery<Result<PagedResult<SuspendedAlertUser>, Error>>;

public static class ListSuspendedAlertsHandler
{
    public static async Task<Result<PagedResult<SuspendedAlertUser>, Error>> Handle(
        ListSuspendedAlerts query,
        IAuthorizer authorizer,
        UserManager<User> users,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > ListRequest.MaxPageSize)
        {
            return ListErrors.InvalidPage;
        }

        var suspended = users.Users.AsNoTracking().Where(u => u.AlertsSuspendedOn != null);
        var total = await suspended.CountAsync(ct);
        var rows = await suspended
            .OrderByDescending(u => u.AlertsSuspendedOn)
            .ThenBy(u => u.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(u => new { u.Id, u.UserName, u.Email, u.AlertsSuspendedOn })
            .ToListAsync(ct);
        var items = rows.Select(u => new SuspendedAlertUser(u.Id, PersonNames.ShownUserName(u.UserName), u.Email, u.AlertsSuspendedOn!.Value)).ToList();
        return new PagedResult<SuspendedAlertUser>(items, query.Page, query.PageSize, total);
    }
}

// B4: 403 first, 404 for an unknown user, 204 when nothing was suspended.
public sealed record RestoreAlerts(Guid UserId);

public static class RestoreAlertsHandler
{
    public static async Task<Result<Unit, Error>> Handle(RestoreAlerts command, IAuthorizer authorizer, UserManager<User> users, IOperationClock clock, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (await users.FindByIdAsync(command.UserId.ToString()) is not { } user)
        {
            return AccountErrors.NotFound;
        }

        user.RestoreAlerts(clock.UtcNow);
        return Unit.Value;
    }
}

// T1: the recipient is the caller's own confirmed address and is not in the request. Sent directly, not queued.
public sealed record SendAdminTestMail(string? Message)
{
    public const int MessageMaxLength = 500;
}

public sealed record AdminTestMailResult(string SentTo, long Milliseconds);

public static class SendAdminTestMailHandler
{
    public static async Task<Result<AdminTestMailResult, Error>> Handle(
        SendAdminTestMail command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IMailConfiguration mail,
        IMailRenderer renderer,
        IOutboundMail outbound,
        TimeProvider time,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var text = command.Message?.Trim();
        if (text?.Length > SendAdminTestMail.MessageMaxLength)
        {
            return MailSettingsErrors.TestMessage;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        if (user?.Email is not { } address || !user.EmailConfirmed)
        {
            return MailSettingsErrors.TestAddressUnconfirmed;
        }

        if (await mail.SourceAsync(ct) == MailSource.None)
        {
            return MailSettingsErrors.NotConfigured;
        }

        var started = time.GetTimestamp();
        try
        {
            var model = new TestMailModel(PersonNames.ShownUserName(user.UserName) ?? "admin", string.IsNullOrEmpty(text) ? "If you can read this, outgoing mail works." : text);
            var rendered = await renderer.RenderAsync(TestMailModel.TemplateName, MailLanguages.English, JsonSerializer.Serialize(model), ct);
            await outbound.SendAsync(new OutgoingMail(Guid.CreateVersion7(), address, rendered.Subject, rendered.HtmlBody, rendered.TextBody), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return MailSettingsErrors.TestFailed with { Description = $"The test mail could not be sent ({Reason(ex)})." };
        }

        return new AdminTestMailResult(address, (long)time.GetElapsedTime(started).TotalMilliseconds);
    }

    // The SMTP status or the exception type: a server's own text can echo addresses, and a connection error can name the host.
    private static string Reason(Exception ex) => ex switch
    {
        MailRejectedException rejected => $"SMTP {rejected.StatusCode}",
        MailDeliveryException refused => $"SMTP {refused.StatusCode}",
        _ => ex.GetType().Name,
    };
}
