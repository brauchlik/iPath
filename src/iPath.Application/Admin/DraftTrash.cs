using iPath.Application.Abstractions;
using iPath.Application.UploadLinks;
using iPath.Application.Authorization;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Admin;

// D1: the drafts the daily sweep moved to the trash, for the system admin: ids, dates and the image count only, never a
// title or a text (a draft is its sender's own).
public sealed record TrashedDraftDto(Guid CaseId, Guid GroupId, Guid OwnerId, DateTimeOffset EnteredOn, DateTimeOffset TrashedOn, int ImageCount);

public sealed record ListDraftTrash : IQuery<Result<IReadOnlyList<TrashedDraftDto>, Error>>;

public static class ListDraftTrashHandler
{
    public static async Task<Result<IReadOnlyList<TrashedDraftDto>, Error>> Handle(ListDraftTrash query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageTrash, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var items = await db.Cases.AsNoTracking()
            .Where(c => c.State == CaseState.Draft && c.TrashedOn != null)
            .OrderBy(c => c.TrashedOn)
            .ThenBy(c => c.Id)
            .Select(c => new TrashedDraftDto(c.Id, c.GroupId, c.OwnerId, c.EnteredOn, c.TrashedOn!.Value, db.CaseImages.Count(i => i.CaseId == c.Id)))
            .ToListAsync(ct);
        return items;
    }
}

// Deletes a trashed draft for good: the case, its documents and images; the files go after the commit (AppDbContext).
// Only a draft in the trash: anything else is 404 Case.NotTrashed, so this never deletes a live case.
public sealed record PurgeTrashedDraft(Guid CaseId);

public static class PurgeTrashedDraftHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        PurgeTrashedDraft command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageTrash, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = await db.Cases.SingleOrDefaultAsync(c => c.Id == command.CaseId && c.State == CaseState.Draft && c.TrashedOn != null, ct);
        if (found is null)
        {
            return CaseErrors.NotTrashed;
        }

        return await DraftPurge.PurgeAsync(db, found, clock.UtcNow, ct);
    }
}

// The one way a trashed draft goes for good: the admin's purge and the retention job (S1, rule Q1) both use it.
public static class DraftPurge
{
    public static async Task<Result<Unit, Error>> PurgeAsync(IAppDbContext db, Case found, DateTimeOffset now, CancellationToken ct)
    {
        var images = await db.CaseImages.Where(i => i.CaseId == found.Id).ToListAsync(ct);
        var purged = found.Purge(images.Count, now);
        if (purged.IsFailure)
        {
            return purged.Error;
        }

        var documents = await db.CaseDocuments.Where(d => d.CaseId == found.Id).ToListAsync(ct);
        var comments = await db.Comments.Where(m => m.CaseId == found.Id).ToListAsync(ct);
        db.CaseImages.RemoveRange(images);
        db.CaseDocuments.RemoveRange(documents);
        db.Comments.RemoveRange(comments);
        await UploadLinkRevocation.RemoveOfCaseAsync(db, found.Id, ct);
        db.Cases.Remove(found);
        return Unit.Value;
    }
}
