using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Mail;

// No body and no template inputs: the queue view shows what happened to a mail, not what it said.
public sealed record MailQueueItem(
    Guid Id,
    string TemplateName,
    string Recipient,
    string? Subject,
    JobStatus Status,
    int Attempts,
    string? LastError,
    DateTimeOffset CreatedOn,
    DateTimeOffset? FinishedOn);

public sealed record GetMailQueue(int Page = 1, int PageSize = 50, JobStatus? Status = null)
    : IQuery<Result<PagedResult<MailQueueItem>, Error>>
{
    public const int MaxPageSize = 200;
}

public static class GetMailQueueHandler
{
    public static async Task<Result<PagedResult<MailQueueItem>, Error>> Handle(
        GetMailQueue query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewDeveloperTools, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > GetMailQueue.MaxPageSize)
        {
            return MailErrors.InvalidPage;
        }

        var mails = db.MailMessages.AsNoTracking();
        if (query.Status is { } status)
        {
            mails = mails.Where(m => m.Status == status);
        }

        var total = await mails.CountAsync(ct);
        var items = await mails
            .OrderByDescending(m => m.CreatedOn)
            .ThenByDescending(m => m.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(m => new MailQueueItem(
                m.Id, m.TemplateName, m.Recipient, m.Subject, m.Status, m.Attempts, m.LastError, m.CreatedOn, m.FinishedOn))
            .ToListAsync(ct);
        return new PagedResult<MailQueueItem>(items, query.Page, query.PageSize, total);
    }
}
