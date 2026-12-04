using System.IO.Compression;
using System.Text;
using System.Text.Json;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.UserFeedback;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.UserFeedback;

// FB1 rule table: the FB1 report (project archive) (S, R, X, D).
public sealed record FeedbackItemDto(Guid Id, DateTimeOffset CreatedOn, string? From, string Text, DateTimeOffset? ExportedOn);

public sealed record NewFeedbackCountDto(int Count);

public sealed record FeedbackZipDto(string FileName, byte[] Content);

// Context: the raw JSON the browser built; only the allow-list of FeedbackContextBuilder is stored.
public sealed record SendFeedback(string? Text, JsonElement? Context);

public static class SendFeedbackHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        SendFeedback command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var text = Feedback.CleanText(command.Text);
        if (text.IsFailure)
        {
            return text.Error;
        }

        var context = FeedbackContextBuilder.Build(command.Context, actor.Value.UserId);
        if (context.IsFailure)
        {
            return context.Error;
        }

        var now = clock.UtcNow;
        db.Feedback.Add(Feedback.Create(Guid.CreateVersion7(now), actor.Value.UserId, text.Value, context.Value, now));
        return Unit.Value;
    }
}

public sealed record SearchFeedback(string? Text, int Page = 1, int PageSize = 25) : IQuery<Result<PagedResult<FeedbackItemDto>, Error>>;

public static class SearchFeedbackHandler
{
    private const int MaxTextLength = 100;

    public static async Task<Result<PagedResult<FeedbackItemDto>, Error>> Handle(
        SearchFeedback query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageFeedback, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var anyUserName = actor.Value.IsSystemAdmin;
        var rows = db.Feedback.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            var needle = query.Text.Trim().ToUpperInvariant();
            needle = needle.Length > MaxTextLength ? needle[..MaxTextLength] : needle;
            rows = rows.Where(f => f.Text.ToUpper().Contains(needle) || users.Users.Any(u => u.Id == f.UserId && (anyUserName || !u.NormalizedUserName!.Contains("@")) && u.NormalizedUserName!.Contains(needle)));
        }

        // Newest first; the id breaks ties so pages never overlap.
        var page = await new SortWhitelist<Feedback>("created", f => f.Id).By("created", f => f.CreatedOn).PageAsync(
            rows,
            new ListRequest(query.Page, query.PageSize, Desc: true),
            ordered => ordered.Select(f => new SenderRow(
                f.Id,
                f.CreatedOn,
                f.UserId,
                users.Users.Where(u => u.Id == f.UserId).Select(u => u.UserName!).First(),
                f.Text,
                f.ExportedOn)),
            ct);
        if (page.IsFailure)
        {
            return page.Error;
        }

        // NAMES1 rule N4: only a system admin reads the raw user name; a developer gets the display-safe one.
        var names = actor.Value.IsSystemAdmin
            ? []
            : await db.UserProfiles.AsNoTracking()
                .Where(p => page.Value.Items.Select(i => i.UserId).Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => PersonNames.FullName(p.Data.FirstName, p.Data.FamilyName), ct);
        var items = page.Value.Items
            .Select(i => new FeedbackItemDto(
                i.Id,
                i.CreatedOn,
                actor.Value.IsSystemAdmin ? i.UserName : PersonNames.LooksLikeAnAddress(i.UserName) ? names.GetValueOrDefault(i.UserId) : i.UserName,
                i.Text,
                i.ExportedOn))
            .ToList();
        return new PagedResult<FeedbackItemDto>(items, page.Value.Page, page.Value.PageSize, page.Value.TotalCount);
    }

    private sealed record SenderRow(Guid Id, DateTimeOffset CreatedOn, Guid UserId, string UserName, string Text, DateTimeOffset? ExportedOn);
}

// The sidebar's badge: feedback not yet exported.
public sealed record GetNewFeedbackCount : IQuery<Result<NewFeedbackCountDto, Error>>;

public static class GetNewFeedbackCountHandler
{
    public static async Task<Result<NewFeedbackCountDto, Error>> Handle(GetNewFeedbackCount query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageFeedback, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return new NewFeedbackCountDto(await db.Feedback.CountAsync(f => f.ExportedOn == null, ct));
    }
}

// Ids null: every row not yet exported. Ids given: those rows (ids that do not exist are ignored). The zip is built before any row changes;
// the rows in it get their first export date in the same save (Wolverine commits after the handler).
public sealed record ExportFeedback(IReadOnlyList<Guid>? Ids);

public static class ExportFeedbackHandler
{
    public static async Task<Result<FeedbackZipDto, Error>> Handle(
        ExportFeedback command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageFeedback, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (command.Ids is { Count: > Feedback.MaxIds })
        {
            return FeedbackErrors.TooManyIds;
        }

        var picked = command.Ids is { } ids
            ? db.Feedback.Where(f => ids.Contains(f.Id))
            : db.Feedback.Where(f => f.ExportedOn == null);

        // Export-all is bounded to keep the zip in memory small: the oldest MaxExportAll rows; the button's count shows what is left.
        var ordered = picked.OrderBy(f => f.CreatedOn).ThenBy(f => f.Id);
        var rows = await (command.Ids is null ? ordered.Take(Feedback.MaxExportAll) : ordered).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return FeedbackErrors.NothingToExport;
        }

        var now = clock.UtcNow;
        var content = FeedbackZip.Build(rows, now);
        foreach (var row in rows)
        {
            row.MarkExported(now);
        }

        return new FeedbackZipDto($"feedback-{now.UtcDateTime:yyyy-MM-dd}.zip", content);
    }
}

// Entry names come from ids only (rule X4): "<id as 32 hex digits>/text.md" and ".../context.json". The contents are what was stored.
public static class FeedbackZip
{
    public static byte[] Build(IEnumerable<Feedback> rows, DateTimeOffset now)
    {
        var utf8 = new UTF8Encoding(false);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var row in rows)
            {
                Add(zip, $"{row.Id:N}/text.md", utf8.GetBytes(row.Text), now);
                Add(zip, $"{row.Id:N}/context.json", utf8.GetBytes(row.Context), now);
            }
        }

        return buffer.ToArray();
    }

    private static void Add(ZipArchive zip, string name, byte[] content, DateTimeOffset now)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = now;
        using var stream = entry.Open();
        stream.Write(content);
    }
}

public sealed record DeleteFeedback(IReadOnlyList<Guid>? Ids);

public static class DeleteFeedbackHandler
{
    public static async Task<Result<Unit, Error>> Handle(DeleteFeedback command, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageFeedback, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (command.Ids is not { Count: > 0 } ids)
        {
            return Unit.Value;
        }

        if (ids.Count > Feedback.MaxIds)
        {
            return FeedbackErrors.TooManyIds;
        }

        db.Feedback.RemoveRange(await db.Feedback.Where(f => ids.Contains(f.Id)).ToListAsync(ct));
        return Unit.Value;
    }
}
