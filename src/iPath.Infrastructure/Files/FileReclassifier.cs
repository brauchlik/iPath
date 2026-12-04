using iPath.Application.Abstractions;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// Rows examined, rows that are a slide (a pyramid TIFF stored as an Image, a .dzi.zip stored as a File), rows changed
// (only with Apply). Counts only.
// SwitchedOn (WSI1): communities whose Slide Scan upload this run switched on (the property was absent). Counts only.
public sealed record ReclassifyResult(int Examined, int Slides, int Changed, int SwitchedOn = 0);

// F1, existing data: documents stored before the classifier existed (a pyramid TIFF or SVS as an Image, a .dzi.zip as a
// File) are run through the same classifier and become Wsi documents; their cached thumbnails go (they were made from
// page 0). Nothing else changes kind. Idempotent: a Wsi is never a candidate again. Audited as the system's, naming the
// CLI and the operator. Ids and counts only, never file names.
public sealed class FileReclassifier(
    AppDbContext db,
    IUploadClassifier classifier,
    IBlobStorage blobs,
    IThumbnails thumbnails,
    IOperationClock clock,
    ILogger<FileReclassifier> logger)
{
    public const string Via = "CLI";
    private const int PageSize = 100;

    public async Task<ReclassifyResult> RunAsync(bool apply, string @operator, CancellationToken ct)
    {
        int examined = 0, slides = 0, changed = 0, switchedOn = 0;
        var handled = new HashSet<Guid>();
        var after = Guid.Empty;
        while (true)
        {
            var page = await db.CaseImages.AsNoTracking()
                .Where(i => i.Id > after)
                .Join(db.CaseDocuments, i => i.Id, d => d.Id, (i, d) => new { i.Id, i.CaseId, i.StorageProfileId, i.BlobKey, i.ContentType, d.Kind })
                .Where(x => (x.Kind == CaseDocumentKind.Image && x.ContentType == "image/tiff") || (x.Kind == CaseDocumentKind.File && x.ContentType == "application/zip"))
                .OrderBy(x => x.Id)
                .Take(PageSize)
                .ToListAsync(ct);
            if (page.Count == 0)
            {
                break;
            }

            after = page[^1].Id;
            foreach (var row in page)
            {
                if (blobs.IsReadOnly(row.StorageProfileId))
                {
                    continue;
                }

                examined++;
                var asImage = row.Kind == CaseDocumentKind.Image;
                var verdict = await classifier.ClassifyAsync(
                    row.StorageProfileId,
                    row.BlobKey,
                    asImage ? "image/tiff" : null,
                    asImage ? CaseImage.NeutralContentType : row.ContentType,
                    ct);
                if (verdict.Kind != CaseDocumentKind.Wsi)
                {
                    continue;
                }

                slides++;
                if (!apply)
                {
                    continue;
                }

                var document = await db.CaseDocuments.SingleAsync(d => d.Id == row.Id, ct);
                if (document.ReclassifyAsWsi().IsFailure)
                {
                    continue;
                }

                db.Record(new DocumentReclassified(row.CaseId, row.Id, row.Kind, CaseDocumentKind.Wsi, clock.UtcNow, Via, @operator));
                await db.SaveChangesAsync(ct);
                thumbnails.Delete(row.Id);
                changed++;
                if (await SwitchOnCommunityAsync(row.CaseId, handled, @operator, ct))
                {
                    switchedOn++;
                }

                logger.LogInformation("Document {DocumentId} reclassified from {From} to Wsi from the command line", row.Id, row.Kind);
            }
        }

        return new ReclassifyResult(examined, slides, changed, switchedOn);
    }

    // WSI1: the legacy import stores no Wsi, so the one-time update of the migration cannot see imported slides; a document that becomes a Wsi here switches Slide Scan upload on for its community,
    // but only where the property is still absent (an explicit On or Off, set by an admin, is never touched). One set-based statement guarded by the same condition as the migration; it moves the
    // community's settings version, and one audit entry per community is written. A community is looked at once per run.
    private async Task<bool> SwitchOnCommunityAsync(Guid caseId, HashSet<Guid> handled, string @operator, CancellationToken ct)
    {
        var communityId = await db.Cases.AsNoTracking().Where(c => c.Id == caseId)
            .Join(db.Groups, c => c.GroupId, g => g.Id, (c, g) => g.CommunityId)
            .Select(id => (Guid?)id)
            .SingleOrDefaultAsync(ct);
        if (communityId is not { } community || !handled.Add(community))
        {
            return false;
        }

        var postgres = db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        var rows = postgres
            ? await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE communities SET settings = jsonb_set(settings, '{{SlideScanUpload}}', 'true'::jsonb, true), version = version + 1 WHERE id = {community} AND NOT (settings ? 'SlideScanUpload')", ct)
            : await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Communities\" SET \"Settings\" = json_set(\"Settings\", '$.SlideScanUpload', json('true')), \"Version\" = \"Version\" + 1 WHERE \"Id\" = {community} AND json_type(\"Settings\", '$.SlideScanUpload') IS NULL", ct);
        if (rows == 0)
        {
            return false;
        }

        db.Record(new CommunitySlideScanSwitchedOn(community, clock.UtcNow, Via, @operator));
        await db.SaveChangesAsync(ct);
        return true;
    }
}
