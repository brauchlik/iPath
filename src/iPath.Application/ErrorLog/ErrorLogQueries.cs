using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.ErrorLog;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.ErrorLog;

// ERRLOG1: the developer's error page (Developer > Errors). Read-only; the stack trace is only in the single entry. Only the Developer role:
// Permission.ViewDeveloperTools is not given to an administrator by being one.
public sealed record ErrorLogRow(
    Guid Id,
    DateTimeOffset OccurredOn,
    string Level,
    string Message,
    string? ExceptionType,
    string? RequestMethod,
    string? RequestPath,
    int Count);

public sealed record ErrorLogDetail(
    Guid Id,
    DateTimeOffset OccurredOn,
    string Level,
    string Message,
    string? ExceptionType,
    string? StackTrace,
    string? RequestMethod,
    string? RequestPath,
    string? TraceId,
    Guid? UserId,
    string? AppVersion,
    int Count);

// Level: Error or Fatal (empty: both). Text: part of the message, the exception type or the path. From, To: the period (From included, To excluded).
public sealed record SearchErrorLog(string? Level, string? Text, DateTimeOffset? From, DateTimeOffset? To, int Page = 1, int PageSize = 25)
    : IQuery<Result<PagedResult<ErrorLogRow>, Error>>
{
    public const int MaxTextLength = 100;
}

public sealed record GetErrorLogEntry(Guid Id) : IQuery<Result<ErrorLogDetail, Error>>;

public static class ErrorLogErrors
{
    public static readonly Error InvalidLevel = Error.Validation("ErrorLog.InvalidLevel", "level", "The level is Error or Fatal.");

    public static readonly Error NotFound = Error.NotFound("ErrorLog.NotFound", "That error log entry does not exist (it may have been cleaned up).");
}

public static class SearchErrorLogHandler
{
    public static async Task<Result<PagedResult<ErrorLogRow>, Error>> Handle(SearchErrorLog query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewDeveloperTools, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > ListRequest.MaxPageSize)
        {
            return ListErrors.InvalidPage;
        }

        var entries = db.ErrorLogEntries;
        var level = query.Level?.Trim();
        if (!string.IsNullOrEmpty(level))
        {
            if (level is not (ErrorLogEntry.ErrorLevel or ErrorLogEntry.FatalLevel))
            {
                return ErrorLogErrors.InvalidLevel;
            }

            entries = entries.Where(e => e.Level == level);
        }

        if (query.From is { } from)
        {
            entries = entries.Where(e => e.OccurredOn >= from);
        }

        if (query.To is { } to)
        {
            entries = entries.Where(e => e.OccurredOn < to);
        }

        var needle = query.Text?.Trim();
        if (!string.IsNullOrEmpty(needle))
        {
            needle = (needle.Length > SearchErrorLog.MaxTextLength ? needle[..SearchErrorLog.MaxTextLength] : needle).ToUpperInvariant();
            entries = entries.Where(e => e.Message.ToUpper().Contains(needle)
                || e.ExceptionType!.ToUpper().Contains(needle)
                || e.RequestPath!.ToUpper().Contains(needle));
        }

        var total = await entries.CountAsync(ct);
        var rows = await entries
            .OrderByDescending(e => e.OccurredOn)
            .ThenByDescending(e => e.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(e => new ErrorLogRow(e.Id, e.OccurredOn, e.Level, e.Message, e.ExceptionType, e.RequestMethod, e.RequestPath, e.Count))
            .ToListAsync(ct);
        return new PagedResult<ErrorLogRow>(rows, query.Page, query.PageSize, total);
    }
}

public static class GetErrorLogEntryHandler
{
    public static async Task<Result<ErrorLogDetail, Error>> Handle(GetErrorLogEntry query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewDeveloperTools, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var entry = await db.ErrorLogEntries.Where(e => e.Id == query.Id)
            .Select(e => new ErrorLogDetail(e.Id, e.OccurredOn, e.Level, e.Message, e.ExceptionType, e.StackTrace, e.RequestMethod, e.RequestPath, e.TraceId, e.UserId, e.AppVersion, e.Count))
            .SingleOrDefaultAsync(ct);
        return entry is null ? ErrorLogErrors.NotFound : entry;
    }
}
