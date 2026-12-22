using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Application.Live;
using iPath.Application.Notifications;
using iPath.Application.TaskAssignments;
using iPath.Application.UploadLinks;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Application.ValueSets;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.UploadLinks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Application.Cases;

// Case entry (CE1): the write side behind the wizard and the case page's actions. Every handler takes the case through
// ContentAccess.VisibleCases (not visible: 404, as for an id that does not exist) and then its rights
// (ContentAccess.RightsAsync: not allowed: 403; allowed but not in this state: 409).
public sealed record CaseVersionDto(Guid Id, int Version, CaseState State);

internal static class CaseEntry
{
    // Condition B: something new goes at the end of its parent and never renumbers its siblings.
    public static async Task<int> NextSortOrderAsync(IAppDbContext db, Guid caseId, Guid? parentId, CancellationToken ct) =>
        await db.CaseDocuments.Where(d => d.CaseId == caseId && d.ParentId == parentId).MaxAsync(d => (int?)d.SortOrder, ct) + 1 ?? 0;

    public static Task<Case?> FindAsync(IAppDbContext db, Actor actor, Guid caseId, CancellationToken ct) =>
        ContentAccess.VisibleCases(db, actor).SingleOrDefaultAsync(c => c.Id == caseId, ct);

    public static CaseVersionDto Version(Case @case) => new(@case.Id, @case.Version, @case.State);

    // W2 (K3, K4): a case with a questionnaire response takes its type from the form (W1 write-through); otherwise the group decides.
    public static async Task<bool> AcceptsCaseTypeAsync(IAppDbContext db, Case @case, string? caseType, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == @case.GroupId, ct);
        return group.AcceptsCaseType(caseType) || await db.QuestionnaireResponses.AnyAsync(r => r.CaseId == @case.Id, ct);
    }

    // WIZ3: the first publication needs something of the sender: a title, free text that is more than the group's template, or a
    // questionnaire with at least one answer. Republishing an Unpublished case is not checked (it passed this once).
    public static async Task<bool> HasContentAsync(IAppDbContext db, Case @case, CancellationToken ct)
    {
        if (@case.State != CaseState.Draft || @case.HasTitle)
        {
            return true;
        }

        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == @case.GroupId, ct);
        if (ClinicalText.IsChanged(@case.Description, group.CaseTemplate))
        {
            return true;
        }

        var responses = await db.QuestionnaireResponses.AsNoTracking().Where(r => r.CaseId == @case.Id).Select(r => r.Json).ToListAsync(ct);
        return responses.Any(QuestionnaireResponse.HasAnswers);
    }
}

// A new draft in a group the caller may start cases in (ContentAccess.MayStartCaseAsync: a member, the system admin, the
// admin of the group's community). A group the caller does not see answers 404.
// BodySiteCode (W2, rule B3): the Forms wizard's first page; blank is none, anything else must be a topography code (400 Case.BodySiteInvalid).
// CaseType (K3): in a Forms group with a case-type list, one of its values or none (400 Case.CaseTypeNotInList).
public sealed record StartCase(Guid GroupId, string? Title, string? AccessionNo, string? CaseType, string? Description, bool? BlindOpinions = null, string? BodySiteCode = null, string? Subtitle = null);

public static class StartCaseHandler
{
    public static async Task<Result<CaseVersionDto, Error>> Handle(
        StartCase command,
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

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        // Cannot fire while VisibleGroups and MayStartCaseAsync agree (everyone who sees a group may start there): kept so a
        // later change of either one refuses with 403 instead of letting the case in.
        if (!await ContentAccess.MayStartCaseAsync(db, actor.Value, group, ct))
        {
            return AccessRules.Forbidden;
        }

        // The group's setting pre-fills the case when the request does not say; a group that never offers it refuses an explicit on.
        if (command.BlindOpinions == true && group.BlindOpinions == BlindOpinionsMode.Never)
        {
            return CaseErrors.BlindOpinionsNotOffered;
        }

        var bodySite = Case.ValidBodySite(command.BodySiteCode);
        if (bodySite.IsFailure)
        {
            return bodySite.Error;
        }

        if (!group.AcceptsCaseType(Case.CleanCode(command.CaseType)))
        {
            return CaseErrors.CaseTypeNotInList;
        }

        var blind = command.BlindOpinions ?? group.BlindOpinions == BlindOpinionsMode.Default;
        if (blind)
        {
            // Serialised with setting the group to Never: of the two, one fails with 409 Conflict.Concurrency.
            group.Touch();
        }
        var values = new CaseValues(command.Title, command.AccessionNo, command.Description, DescriptionFormat.Plain, command.CaseType, bodySite.Value, command.Subtitle);
        var started = Case.StartDraft(Guid.CreateVersion7(clock.UtcNow), command.GroupId, actor.Value.UserId, values, clock.UtcNow, blind);
        if (started.IsFailure)
        {
            return started.Error;
        }

        db.Cases.Add(started.Value);
        return CaseEntry.Version(started.Value);
    }
}

// Version: the case's version the edit was made on (CaseDto.Version); another one answers 409 Case.VersionConflict.
// Description: plain text; null keeps an imported (HTML) description. Subtitle: one line; null keeps the stored one, blank clears it. BlindOpinions: null keeps the option; on is refused
// in a group that never offers it and once the case has a comment; off is always allowed.
public sealed record EditCase(Guid CaseId, int? Version, string? Title, string? AccessionNo, string? CaseType, string? Description, bool? BlindOpinions = null, string? Subtitle = null);

public static class EditCaseHandler
{
    public static async Task<Result<CaseVersionDto, Error>> Handle(
        EditCase command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsEditor)
        {
            return AccessRules.Forbidden;
        }

        if (command.Version != found.Version)
        {
            return CaseErrors.VersionConflict;
        }

        var caseType = Case.CleanCode(command.CaseType);
        if (caseType != found.CaseType && !await CaseEntry.AcceptsCaseTypeAsync(db, found, caseType, ct))
        {
            return CaseErrors.CaseTypeNotInList;
        }

        if (command.BlindOpinions == true && !found.CommentsHiddenUntilOwnComment)
        {
            var group = await db.Groups.SingleAsync(g => g.Id == found.GroupId, ct);
            if (group.BlindOpinions == BlindOpinionsMode.Never)
            {
                return CaseErrors.BlindOpinionsNotOffered;
            }

            // CGRACE1: a draft is nobody's to know about (the 409 would tell the editor that one exists): only published comments count.
            if (await ContentAccess.NotDrafts(db.Comments, Guid.Empty, clock.UtcNow).AnyAsync(m => m.CaseId == found.Id, ct))
            {
                return CaseErrors.BlindOpinionsHaveComments;
            }

            // Serialised with setting the group to Never: of the two, one fails with 409 Conflict.Concurrency.
            group.Touch();
        }

        var edited = found.Edit(command.Title, command.AccessionNo, command.CaseType, command.Description, clock.UtcNow, command.BlindOpinions, command.Subtitle);
        return edited.IsFailure ? edited.Error : CaseEntry.Version(found);
    }
}

// Version: the case's version the caller saw (CE1 fix round, item 5), so nobody publishes or republishes content
// changed since; another one answers 409 Case.VersionConflict.
public sealed record PublishCase(Guid CaseId, int? Version);

public static class PublishCaseHandler
{
    public static async Task<Result<CaseVersionDto, Error>> Handle(
        PublishCase command,
        IAuthorizer authorizer,
        UserManager<User> users,
        TaskMailer mailer,
        NewCaseMailer newCaseMailer,
        IAppDbContext db,
        IOperationClock clock,
        ILogger<AutoAssignment> log,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsEditor)
        {
            return AccessRules.Forbidden;
        }

        if (command.Version != found.Version)
        {
            return CaseErrors.VersionConflict;
        }

        if (!await CaseEntry.HasContentAsync(db, found, ct))
        {
            return CaseErrors.ContentRequired;
        }

        var first = found.PublishedOn is null;
        var published = found.Publish(clock.UtcNow);
        if (published.IsFailure)
        {
            return published.Error;
        }

        if (first)
        {
            await CaseNotifications.OnFirstPublicationAsync(db, users, newCaseMailer, found, actor.Value.UserId, clock.UtcNow, ct);

            // TASK1b: under AutoAssign the server proposes the case to the best consultant, in this same save. It never fails the publication.
            await AutoAssignment.OnFirstPublicationAsync(db, users, mailer, log, found, clock.UtcNow, ct);
            db.RaiseLive(LiveEvent.CasePosted(found.GroupId, found.Id, actor.Value.UserId, clock.UtcNow));
        }

        return CaseEntry.Version(found);
    }
}

// W2 (rules B1 to B4): the body site of the Forms wizard's first page. The same access and guard order as EditCase; Code blank clears it.
// BSQ1: optional qualifiers are validated against the terminology and the new site; null keeps the stored ones (filtered on a site change).
public sealed record SetCaseBodySite(Guid CaseId, int? Version, string? Code, IReadOnlyList<BodySiteQualifier>? Qualifiers = null);

public static class SetCaseBodySiteHandler
{
    public static async Task<Result<CaseVersionDto, Error>> Handle(
        SetCaseBodySite command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IValueSetCatalog catalog,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsEditor)
        {
            return AccessRules.Forbidden;
        }

        if (found.State == CaseState.Removed)
        {
            return CaseErrors.InvalidTransition;
        }

        if (command.Version != found.Version)
        {
            return CaseErrors.VersionConflict;
        }

        var bodySite = Case.ValidBodySite(command.Code);
        if (bodySite.IsFailure)
        {
            return bodySite.Error;
        }

        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == found.GroupId, ct);
        var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        var topography = ValueSetChoiceDto.Effective(ValueSetKind.Topography, group, community);
        var axes = bodySite.Value is null ? [] : catalog.QualifierAxes(topography, bodySite.Value, "en").Select(a => a.Axis).ToList();
        List<BodySiteQualifier>? final;
        if (command.Qualifiers is null)
        {
            final = bodySite.Value is null ? []
                : bodySite.Value == found.BodySiteCode ? found.BodySiteQualifiers.ToList()
                : found.BodySiteQualifiers.Where(q => axes.Contains(q.Axis, StringComparer.Ordinal)).ToList();
        }
        else
        {
            final = [];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var q in command.Qualifiers)
            {
                var axis = q.Axis?.Trim() ?? string.Empty;
                var code = q.Code?.Trim() ?? string.Empty;
                var system = q.System?.Trim() ?? string.Empty;
                var existed = found.BodySiteQualifiers.Any(o => o.Axis == axis && o.Code == code && o.System == system);
                if (axis.Length == 0 || code.Length == 0 || system.Length == 0 || !seen.Add(axis)
                    || !axes.Contains(axis, StringComparer.Ordinal) || (!existed && !catalog.ContainsQualifier(axis, code, system)))
                {
                    return CaseErrors.BodySiteQualifierInvalid;
                }

                final.Add(new BodySiteQualifier(axis, code, system));
            }
        }

        var set = found.SetBodySite(bodySite.Value, final, clock.UtcNow);
        return set.IsFailure ? set.Error : CaseEntry.Version(found);
    }
}

public sealed record UnpublishCase(Guid CaseId);

public static class UnpublishCaseHandler
{
    public static async Task<Result<CaseVersionDto, Error>> Handle(
        UnpublishCase command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsEditor)
        {
            return AccessRules.Forbidden;
        }

        var unpublished = found.Unpublish(clock.UtcNow);
        return unpublished.IsFailure ? unpublished.Error : CaseEntry.Version(found);
    }
}

// The owner deletes a draft with its documents; the files go after the commit (AppDbContext). Audited with the image
// count only.
public sealed record DiscardCase(Guid CaseId);

public static class DiscardCaseHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        DiscardCase command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsOwner)
        {
            return AccessRules.Forbidden;
        }

        var images = await db.CaseImages.Where(i => i.CaseId == found.Id).ToListAsync(ct);
        var discarded = found.Discard(images.Count, clock.UtcNow);
        if (discarded.IsFailure)
        {
            return discarded.Error;
        }

        var documents = await db.CaseDocuments.Where(d => d.CaseId == found.Id).ToListAsync(ct);
        db.CaseImages.RemoveRange(images);
        db.CaseDocuments.RemoveRange(documents);
        await UploadLinkRevocation.RemoveOfCaseAsync(db, found.Id, ct);
        db.Cases.Remove(found);
        return Unit.Value;
    }
}

// UPLINK1: an upload link (ICurrentUser.UploadLinkId) may add a slide to its own case only; see UploadCaseImageHandler.
// One file of any kind per request (F1), appended at the end of the case's root. The kind and the content type come
// from the file's content (header sniffing, then the TIFF or zip structure; IUploadClassifier), never from the file name
// or the client: a known image stays an Image, a pyramid TIFF or SVS and a .dzi.zip are a Wsi, everything else a File.
// The size cap is checked while the bytes stream into the blob store; for an image the pixel limit and readability are
// checked on the stored header with the sniffed type's decoder. Hashing and checking happen before the save, outside any transaction. A refused file is deleted again
// before the failure is returned (the blob is the only thing written by then).
// C4b: ParentId (optional) puts the file at the end of one folder of the case instead of the root; a parent that is not a Folder
// of this case is refused before the file is read. X7: the body is read only after the access checks (ReadUpload).
// UPRES1: the resumable upload's complete call comes through here with the chunks as one stream, so classification, limits, the stores, the spool and the audit are this code and not a copy.
// ExpectedSha256: the whole-file SHA-256 declared when the upload started; a file that hashes differently is deleted again and refused (Upload.HashMismatch). ImageId: the id the stored file
// gets (a retry of a complete call reuses the id it claimed); null: a new one.
public sealed record UploadCaseImage(Guid CaseId, ReadUpload File, Guid? ParentId = null, string? ExpectedSha256 = null, Guid? ImageId = null);

public static class UploadCaseImageHandler
{
    public static async Task<Result<CaseImageDto, Error>> Handle(
        UploadCaseImage command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        IBlobStorage blobs,
        IUploadClassifier classifier,
        UploadLimits limits,
        UploadLedger ledger,
        AccountSettings settings,
        IPendingBlobs pending,
        ICurrentUser currentUser,
        TimeProvider time,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // UPLINK1: a request that came in with an upload link adds to the link's case and nowhere else. The host's guard refuses a route for another case already; this is the second
        // check, in the handler that stores the file, so a route that forgets the guard still cannot take a link to another case.
        if (currentUser.UploadLinkId is not null && currentUser.UploadLinkCaseId != command.CaseId)
        {
            return UploadLinkErrors.WrongCase;
        }

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        var rights = await ContentAccess.RightsAsync(db, actor.Value, found, ct);
        if (!rights.IsEditor)
        {
            return AccessRules.Forbidden;
        }

        if (!rights.AddImages)
        {
            return CaseErrors.InvalidTransition;
        }

        // WSI1: an upload link only ever adds slides, so while Slide Scan upload is off for the case's group nothing is read or stored for it. Every other client is gated after the
        // file is classified (below), because only the content says whether a file is a slide. Both read the setting now, not when the link or the upload was started.
        if (currentUser.UploadLinkId is not null && !await SlideScanSetting.IsOnAsync(db, found.GroupId, ct))
        {
            return SlideScanErrors.NotEnabled;
        }

        CaseDocument? parent = null;
        if (command.ParentId is { } parentId)
        {
            parent = await db.CaseDocuments.SingleOrDefaultAsync(
                d => d.Id == parentId && d.CaseId == found.Id && d.Kind == CaseDocumentKind.Folder, ct);
            if (parent is null)
            {
                return CaseErrors.ParentNotAFolderOfTheCase;
            }
        }

        var upload = await command.File(ct);
        if (upload.Refusal is not null)
        {
            return upload.Refusal;
        }

        var content = upload.Body!;
        var fileName = CaseImage.CleanFileName(upload.FileName);
        if (fileName is null)
        {
            return CaseErrors.FileNameInvalid;
        }

        if (await db.CaseImages.CountAsync(i => i.CaseId == found.Id, ct) >= limits.MaxImagesPerCase)
        {
            return CaseErrors.TooManyImages;
        }

        var header = new byte[CaseImage.SniffLength];
        var headerLength = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        var imageType = CaseImage.SniffContentType(header.AsSpan(0, headerLength));
        var fileType = imageType is null ? CaseImage.SniffFileContentType(header.AsSpan(0, headerLength)) : CaseImage.NeutralContentType;

        // UPLINK1: a slide is a pyramid TIFF / SVS or a .dzi.zip, so a link refuses at once, before a byte is stored or counted, what is neither a TIFF nor a zip (a picture, a PDF, anything else).
        // A TIFF or zip that turns out not to be a slide is stored and classified, then refused below.
        var linkId = currentUser.UploadLinkId;
        if (linkId is not null && imageType != "image/tiff" && fileType != "application/zip")
        {
            return UploadLinkErrors.SlidesOnly;
        }

        // UPLINK1: the link is checked once at the start; while a long upload streams it is asked again (every 64 MiB or every 30 seconds) and once more before the rows are added, so a
        // revoked or expired link, or a creator who lost the right, ends an upload that already started (nothing is kept, the upload slot is free again).
        async Task<bool> LinkStillValidAsync(CancellationToken token)
        {
            var now = time.GetUtcNow();
            return await db.UploadLinks.AsNoTracking().AnyAsync(l => l.Id == linkId && l.CaseId == command.CaseId && l.RevokedOn == null && l.ExpiresOn > now, token)
                && (await UploadLinkAccess.CheckAsync(db, actor.Value, command.CaseId, token)).IsSuccess;
        }

        if (linkId is not null)
        {
            content = new LinkWatchStream(content, LinkStillValidAsync, 64L * 1024 * 1024, TimeSpan.FromSeconds(30), time);
        }

        // The quotas are counted as the bytes arrive (UploadStream), so a file that would cross one is refused at that byte.
        var userKey = actor.Value.UserId.ToString();
        var storedBefore = limits.MaxStoredBytesPerUser > 0
            ? await StoredBytes.OfUserAsync(db, userKey, ct)
            : 0;
        var streamed = 0L;
        void Received(int count)
        {
            streamed += count;
            if (limits.MaxStoredBytesPerUser > 0 && storedBefore + streamed > limits.MaxStoredBytesPerUser)
            {
                throw new UploadQuotaExceededException(UploadQuotaKind.Stored);
            }

            if (limits.MaxBytesPerUserPerDay > 0 && ledger.Add(actor.Value.UserId, count) > limits.MaxBytesPerUserPerDay)
            {
                throw new UploadQuotaExceededException(UploadQuotaKind.Daily);
            }
        }

        // A refused upload gives its bytes back to the day's quota (the ledger counts them as they arrive), so a refusal does not use up the quota.
        void Refund()
        {
            if (limits.MaxBytesPerUserPerDay > 0 && streamed > 0)
            {
                ledger.Refund(actor.Value.UserId, streamed);
                streamed = 0;
            }
        }

        // Not clock.UtcNow: the operation clock freezes at its first read and stamps ModifiedOn at the save, which must be after the stream (the sync's overlap).
        var id = command.ImageId ?? Guid.CreateVersion7();
        var key = CaseImage.BlobKeyFor(found.Id, id);
        var home = await BlobPlacements.GroupHomeAsync(db, found.GroupId, ct) ?? throw new InvalidOperationException("The case's group is gone.");
        var profile = home.StorageProfile;

        // STORE1: where a file belongs by name, for a profile that keeps its files readable by community, group and case (Google Drive); the others ignore it.
        // STORE3: built by the one shared function.
        var placement = BlobPlacements.For(home, found.Id, found.Title, found.EnteredOn, fileName);
        StoredBlob stored;
        try
        {
            // STORE4: a remote profile (Google Drive) takes the file into the local spool and the upload to it runs in the background; the picture shows from the spool at once.
            stored = await blobs.WriteDeferredAsync(profile, key, placement, new UploadStream(header.AsMemory(0, headerLength), content, limits.MaxBytes, Received), ct);
        }
        catch (UploadTooLargeException)
        {
            Refund();
            return CaseErrors.ImageTooLarge;
        }
        catch (UploadQuotaExceededException quota)
        {
            Refund();
            return quota.Kind == UploadQuotaKind.Stored ? CaseErrors.StoredQuotaExceeded : CaseErrors.DailyQuotaExceeded;
        }
        catch (UploadLinkEndedException)
        {
            Refund();
            return UploadLinkErrors.Refused;
        }
        catch (StorageException e)
        {
            // STORE1: the store of the community's profile refused the file (Drive rate limit or quota, down): a clear answer, nothing is left behind.
            Refund();
            return StorageErrors.WriteFailed(e.Reason, e.Message);
        }

        // From here on the blob exists: every way out but a committed save deletes it again (a refusal or an exception
        // here, a failed save in AppDbContext).
        pending.Add(stored.StorageProfileId, key);
        try
        {
            // UPRES1: the file the chunks made is not the file that was announced: nothing is kept, and the quota the bytes used is given back.
            if (command.ExpectedSha256 is { } expected && !string.Equals(stored.Sha256, expected, StringComparison.OrdinalIgnoreCase))
            {
                await pending.DeleteAllAsync();
                Refund();
                return UploadSessionErrors.HashMismatch;
            }

            var classified = await classifier.ClassifyAsync(stored.StorageProfileId, key, imageType, fileType, ct);

            // UPLINK1: a link adds slides only. Whatever the file turned out to be (classified from its content, never from its name), anything but a slide is refused and the stored file
            // is removed again, so nothing is left behind.
            if (linkId is not null && classified.Kind != CaseDocumentKind.Wsi)
            {
                await pending.DeleteAllAsync();
                Refund();
                return UploadLinkErrors.SlidesOnly;
            }

            // WSI1: a file that is a slide is stored only where Slide Scan upload is on (read now, after the bytes came in, so a switch-off during a long upload counts). The stored file is
            // removed again and the quota it used is given back; a picture or any other file is not affected.
            // WSI2b: MRXS and VSI are no slides to the app (stored as plain files, no viewer) but count as slide scans for this switch: by the file name extension, or a zip holding their data
            // (names only). What is stored when the switch is on does not change.
            var slideScan = classified.Kind == CaseDocumentKind.Wsi
                || SlideScanFiles.IsScannerFileName(fileName)
                || (classified.Kind == CaseDocumentKind.File && classified.ContentType == "application/zip" && await classifier.HoldsSlideScanDataAsync(stored.StorageProfileId, key, ct));
            if (slideScan && !await SlideScanSetting.IsOnAsync(db, found.GroupId, ct))
            {
                await pending.DeleteAllAsync();
                Refund();
                return SlideScanErrors.NotEnabled;
            }

            if (linkId is not null && !await LinkStillValidAsync(ct))
            {
                await pending.DeleteAllAsync();
                Refund();
                return UploadLinkErrors.Refused;
            }

            var contentType = classified.ContentType;
            var sortOrder = await CaseEntry.NextSortOrderAsync(db, found.Id, parent?.Id, ct);
            var document = CaseDocument.StoredFile(classified.Kind, id, found.Id, parent, sortOrder, null);
            var image = classified.Kind == CaseDocumentKind.Image
                ? CaseImage.Create(id, found.Id, fileName, contentType, stored.Size, stored.StorageProfileId, key, stored.Sha256)
                : CaseImage.CreateFile(id, found.Id, fileName, contentType, stored.Size, stored.StorageProfileId, key, stored.Sha256);
            var refusal = classified.Inspection switch
            {
                ImageInspection.Unreadable => CaseErrors.ImageUnreadable,
                ImageInspection.TooManyPixels => CaseErrors.ImageTooManyPixels,
                _ => document.IsFailure ? document.Error : image.IsFailure ? image.Error : null,
            };
            if (refusal is not null)
            {
                await pending.DeleteAllAsync();
                Refund();
                return refusal;
            }

            var position = classified.Kind == CaseDocumentKind.Image
                ? await db.CaseDocuments.CountAsync(d => d.CaseId == found.Id && d.Kind == CaseDocumentKind.Image, ct) + 1
                : 0;
            db.CaseDocuments.Add(document.Value);
            db.CaseImages.Add(image.Value);
            if (stored.Deferred)
            {
                // The marker is saved with the image row: both commit, or neither (then AppDbContext deletes the spool file).
                db.PendingUploads.Add(new PendingUpload { ImageId = id, CaseId = found.Id, StorageProfileId = stored.StorageProfileId, BlobKey = key, Size = stored.Size, Sha256 = stored.Sha256, CreatedOn = clock.UtcNow });
            }

            found.RecordImageAdded(id, clock.UtcNow);
            db.RaiseLive(LiveEvent.CaseFilesChanged(found.GroupId, found.Id, clock.UtcNow));
            return CaseFiles.Dto(image.Value, classified.Kind, position, settings);
        }
        catch
        {
            await pending.DeleteAllAsync();
            throw;
        }
    }
}

// The new order of the stored files at the root, or (C4b, FolderId) inside one folder: images, slides and other files, as the
// gallery shows them (the cover is the first image). ImageIds must be exactly those files as they are now; otherwise someone
// changed them meanwhile: 409 Case.ImagesChanged. Folders and external slides keep their places; the files fill the file
// places in the new order. Only the rows of that one parent are written (condition B). A folder that is not a Folder of this
// case: 404 Folder.NotFound.
public sealed record ReorderCaseImages(Guid CaseId, IReadOnlyList<Guid>? ImageIds, Guid? FolderId = null);

public static class ReorderCaseImagesHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        ReorderCaseImages command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        var rights = await ContentAccess.RightsAsync(db, actor.Value, found, ct);
        if (!rights.IsEditor)
        {
            return AccessRules.Forbidden;
        }

        if (command.FolderId is { } folderId
            && !await db.CaseDocuments.AnyAsync(d => d.Id == folderId && d.CaseId == found.Id && d.Kind == CaseDocumentKind.Folder, ct))
        {
            return CaseErrors.FolderNotFound;
        }

        if (!rights.Edit)
        {
            return CaseErrors.InvalidTransition;
        }

        var siblings = (await db.CaseDocuments.Where(d => d.CaseId == found.Id && d.ParentId == command.FolderId).ToListAsync(ct))
            .OrderBy(d => d.SortOrder)
            .ThenBy(d => d.Id)
            .ToList();
        var images = siblings.Where(d => d.Kind is CaseDocumentKind.Image or CaseDocumentKind.Wsi or CaseDocumentKind.File).ToDictionary(d => d.Id);
        var wanted = command.ImageIds ?? [];
        if (wanted.Count != images.Count || wanted.Distinct().Count() != wanted.Count || !wanted.All(images.ContainsKey))
        {
            return CaseErrors.ImagesChanged;
        }

        var next = 0;
        var ordered = siblings.Select(d => images.ContainsKey(d.Id) ? images[wanted[next++]] : d).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Reorder(i);
        }

        var cover = command.FolderId is null
            ? wanted.FirstOrDefault(id => images[id].Kind == CaseDocumentKind.Image)
            : CaseDocumentTree.Cover(await db.CaseDocuments.Where(d => d.CaseId == found.Id).ToListAsync(ct)) ?? Guid.Empty;
        found.RecordImagesReordered(cover == Guid.Empty ? null : cover, clock.UtcNow);
        return Unit.Value;
    }
}

// C4b: a new folder at the end of the root; it is empty and its LegacyId is null. Whoever may add images may add a folder.
public sealed record CreateCaseFolder(Guid CaseId, string? Title);

public sealed record CaseFolderDto(Guid Id, string Title);

public static class CreateCaseFolderHandler
{
    public static async Task<Result<CaseFolderDto, Error>> Handle(
        CreateCaseFolder command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        var rights = await ContentAccess.RightsAsync(db, actor.Value, found, ct);
        if (!rights.IsEditor)
        {
            return AccessRules.Forbidden;
        }

        if (!rights.AddImages)
        {
            return CaseErrors.InvalidTransition;
        }

        var sortOrder = await CaseEntry.NextSortOrderAsync(db, found.Id, null, ct);
        var folder = CaseDocument.Folder(Guid.CreateVersion7(clock.UtcNow), found.Id, null, sortOrder, DisplayText.Clean(command.Title), null, null);
        if (folder.IsFailure)
        {
            return folder.Error;
        }

        db.CaseDocuments.Add(folder.Value);
        found.RecordFolderAdded(folder.Value.Id, clock.UtcNow);
        db.RaiseLive(LiveEvent.CaseFilesChanged(found.GroupId, found.Id, clock.UtcNow));
        return new CaseFolderDto(folder.Value.Id, folder.Value.Title!);
    }
}

// C4b: removes an empty folder. A folder the import wrote leaves a LegacyRemoval behind (AppDbContext), so a re-import does not
// bring it back; a folder with files is refused, so nothing goes with it unseen.
public sealed record RemoveCaseFolder(Guid CaseId, Guid FolderId);

public static class RemoveCaseFolderHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RemoveCaseFolder command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        var rights = await ContentAccess.RightsAsync(db, actor.Value, found, ct);
        if (!rights.IsEditor)
        {
            return AccessRules.Forbidden;
        }

        var folder = await db.CaseDocuments.SingleOrDefaultAsync(
            d => d.Id == command.FolderId && d.CaseId == found.Id && d.Kind == CaseDocumentKind.Folder, ct);
        if (folder is null)
        {
            return CaseErrors.FolderNotFound;
        }

        if (!rights.Edit)
        {
            return CaseErrors.InvalidTransition;
        }

        if (await db.CaseDocuments.AnyAsync(d => d.ParentId == folder.Id, ct))
        {
            return CaseErrors.FolderNotEmpty;
        }

        db.CaseDocuments.Remove(folder);
        found.RecordFolderRemoved(folder.Id, clock.UtcNow);
        db.RaiseLive(LiveEvent.CaseFilesChanged(found.GroupId, found.Id, clock.UtcNow));
        return Unit.Value;
    }
}

// V1a: the optional title and description of one stored file (an image, slide or other file) of the case; blank clears.
// Whoever may edit the case may do it, in any state but Removed; the answer is what is stored.
public sealed record EditDocument(Guid CaseId, Guid DocumentId, string? Title, string? Description, string? Stain = null, bool KeepStain = false);

public sealed record DocumentTextDto(string? Title, string? Description, string? Stain = null);

public static class EditDocumentHandler
{
    public static async Task<Result<DocumentTextDto, Error>> Handle(
        EditDocument command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsEditor)
        {
            return AccessRules.Forbidden;
        }

        var document = await db.CaseDocuments.SingleOrDefaultAsync(
            d => d.Id == command.DocumentId && d.CaseId == found.Id
                && (d.Kind == CaseDocumentKind.Image || d.Kind == CaseDocumentKind.Wsi || d.Kind == CaseDocumentKind.File),
            ct);
        if (document is null)
        {
            return CaseErrors.ImageNotFound;
        }

        // X13 (H1): the case's own refusal before the first mutation (RecordDocumentEdited refuses a removed case too).
        if (found.State == CaseState.Removed)
        {
            return CaseErrors.InvalidTransition;
        }

        var edited = document.EditStoredFile(command.Title, command.Description, command.Stain, command.KeepStain);
        if (edited.IsFailure)
        {
            return edited.Error;
        }

        var recorded = found.RecordDocumentEdited(document.Id, edited.Value, clock.UtcNow);
        return recorded.IsFailure ? recorded.Error : new DocumentTextDto(document.Title, document.Description, document.Stain);
    }
}

// Removes one image (anywhere in the case's tree) with its file; the file goes after the commit (AppDbContext).
public sealed record RemoveCaseImage(Guid CaseId, Guid ImageId);

public static class RemoveCaseImageHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RemoveCaseImage command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        var rights = await ContentAccess.RightsAsync(db, actor.Value, found, ct);
        if (!rights.IsEditor)
        {
            return AccessRules.Forbidden;
        }

        var document = await db.CaseDocuments.SingleOrDefaultAsync(
            d => d.Id == command.ImageId && d.CaseId == found.Id
                && (d.Kind == CaseDocumentKind.Image || d.Kind == CaseDocumentKind.Wsi || d.Kind == CaseDocumentKind.File),
            ct);
        if (document is null)
        {
            return CaseErrors.ImageNotFound;
        }

        if (!rights.Edit)
        {
            return CaseErrors.InvalidTransition;
        }

        var image = await db.CaseImages.SingleOrDefaultAsync(i => i.Id == document.Id, ct);
        if (image is not null)
        {
            db.CaseImages.Remove(image);
        }

        db.CaseDocuments.Remove(document);
        found.RecordImageRemoved(document.Id, clock.UtcNow);
        db.RaiseLive(LiveEvent.CaseFilesChanged(found.GroupId, found.Id, clock.UtcNow));
        return Unit.Value;
    }
}
