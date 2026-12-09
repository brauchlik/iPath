using System.Text.RegularExpressions;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Application.UploadLinks;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.UploadLinks;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.UploadSessions;

// UPRES1: what every call of the resumable upload asks first. The session belongs to (its creator, its case), not to the link or the credential that made it: the creator's cookie session,
// an API token, or a (new) live upload link of the creator for the same case may continue it. Whoever else asks (another user, a link of another case) gets 404, as for an unknown id; a dead link
// never gets here (its sign-in refuses first). The right to add files to the case is asked again at every call, exactly as the normal upload asks it; a call that finds the right gone (the
// case removed or trashed, the owner out of the group) answers like the normal upload and removes the upload's folder (not the status read: a GET deletes nothing, the sweep does). Abort asks for the owner only: taking own data away needs no right.
internal static class UploadSessionAccess
{
    public static async Task<Result<OpenedUploadSession, Error>> OpenAsync(
        Guid uploadId,
        bool checkRight,
        bool dropOnLostRight,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IUploadSessions sessions,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var session = await sessions.FindAsync(uploadId, ct);
        if (session is null || session.OwnerId != actor.Value.UserId || (currentUser.UploadLinkId is not null && currentUser.UploadLinkCaseId != session.CaseId))
        {
            return UploadSessionErrors.NotFound;
        }

        if (checkRight)
        {
            var access = await UploadLinkAccess.CheckAsync(db, actor.Value, session.CaseId, ct);
            if (access.IsFailure)
            {
                if (dropOnLostRight && session.CompletedOn is null)
                {
                    sessions.TryDrop(session.Id);
                }

                return access.Error;
            }
        }

        return new OpenedUploadSession(actor.Value, session);
    }
}

internal sealed record OpenedUploadSession(Actor Actor, UploadSession Session);

internal static partial class UploadHashes
{
    // 64 hexadecimal characters, either case; kept lower-case (the form the stored file's sha256 has).
    public static string? Normalize(string? value) => value is not null && Hex64().IsMatch(value) ? value.ToLowerInvariant() : null;

    [GeneratedRegex("^[0-9A-Fa-f]{64}$")]
    private static partial Regex Hex64();
}

// Start an upload for a case: the declared size is checked against the cap, the quotas, the number of files of the case and the room on the disk before anything is stored.
public sealed record CreateUploadSession(Guid CaseId, string? FileName, long Size, string? Sha256, Guid? ParentId, long? MaxChunkBytes = null) : IQuery<Result<UploadSessionCreatedDto, Error>>
{
    private bool PrintMembers(System.Text.StringBuilder builder) => false;
}

public static class CreateUploadSessionHandler
{
    public static async Task<Result<UploadSessionCreatedDto, Error>> Handle(
        CreateUploadSession command,
        IAuthorizer authorizer,
        IAppDbContext db,
        ICurrentUser currentUser,
        IUploadSessions sessions,
        UploadSessionSettings settings,
        UploadLimits limits,
        UploadLedger ledger,
        TimeProvider time,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // The route's guard refuses a link for another case; this is the second check.
        if (currentUser.UploadLinkId is not null && currentUser.UploadLinkCaseId != command.CaseId)
        {
            return UploadLinkErrors.WrongCase;
        }

        var access = await UploadLinkAccess.CheckAsync(db, actor.Value, command.CaseId, ct);
        if (access.IsFailure)
        {
            return access.Error;
        }

        // WSI1: a link only ever uploads slides, so a session started through one is refused at once while Slide Scan upload is off (nothing is created). Any other client may start:
        // whether the file is a slide is known only from its content, and complete refuses a slide then.
        if (currentUser.UploadLinkId is not null && !await SlideScanSetting.IsOnAsync(db, access.Value.GroupId, ct))
        {
            return SlideScanErrors.NotEnabled;
        }

        var fileName = CaseImage.CleanFileName(command.FileName);
        if (fileName is null)
        {
            return CaseErrors.FileNameInvalid;
        }

        if (command.Size < 1)
        {
            return UploadSessionErrors.SizeInvalid;
        }

        if (command.MaxChunkBytes is < 1)
        {
            return UploadSessionErrors.ChunkHintInvalid;
        }

        if (UploadHashes.Normalize(command.Sha256) is not { } sha256)
        {
            return UploadSessionErrors.HashInvalid;
        }

        if (command.Size > limits.MaxBytes)
        {
            return CaseErrors.ImageTooLarge;
        }

        if (await db.CaseImages.CountAsync(i => i.CaseId == command.CaseId, ct) >= limits.MaxImagesPerCase)
        {
            return CaseErrors.TooManyImages;
        }

        if (command.ParentId is { } parentId
            && !await db.CaseDocuments.AnyAsync(d => d.Id == parentId && d.CaseId == command.CaseId && d.Kind == CaseDocumentKind.Folder, ct))
        {
            return CaseErrors.ParentNotAFolderOfTheCase;
        }

        // The same quotas as the normal upload, asked for the declared size now (they are counted again, byte by byte, when the file is stored at complete).
        if (limits.MaxStoredBytesPerUser > 0 && await StoredBytes.OfUserAsync(db, actor.Value.UserId.ToString(), ct) + command.Size > limits.MaxStoredBytesPerUser)
        {
            return CaseErrors.StoredQuotaExceeded;
        }

        if (limits.MaxBytesPerUserPerDay > 0 && ledger.Today(actor.Value.UserId) + command.Size > limits.MaxBytesPerUserPerDay)
        {
            return CaseErrors.DailyQuotaExceeded;
        }

        // CHUNK1: the chunk size of this session is fixed here and stored in its manifest; every later call reads it from the session.
        var chunkBytes = UploadSessionSettings.ChunkBytesFor(settings.ChunkBytes, command.MaxChunkBytes);

        var now = time.GetUtcNow();
        var created = await sessions.CreateAsync(
            new UploadSession(
                Guid.NewGuid(),
                actor.Value.UserId,
                command.CaseId,
                command.ParentId,
                fileName,
                command.Size,
                sha256,
                chunkBytes,
                UploadSession.ChunksFor(command.Size, chunkBytes),
                now,
                now + settings.Lifetime),
            ct);
        return created.IsFailure ? created.Error : new UploadSessionCreatedDto(created.Value.Id, created.Value.ChunkSize, created.Value.ChunkCount, created.Value.ExpiresOn);
    }
}

// "Which chunks do you have".
public sealed record GetUploadSession(Guid UploadId) : IQuery<Result<UploadSessionDto, Error>>;

public static class GetUploadSessionHandler
{
    public static async Task<Result<UploadSessionDto, Error>> Handle(
        GetUploadSession query,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IUploadSessions sessions,
        IAppDbContext db,
        CancellationToken ct)
    {
        var opened = await UploadSessionAccess.OpenAsync(query.UploadId, true, false, authorizer, currentUser, sessions, db, ct);
        if (opened.IsFailure)
        {
            return opened.Error;
        }

        var session = opened.Value.Session;
        var completed = session.CompletedOn is not null;
        return new UploadSessionDto(
            session.Size,
            session.ChunkSize,
            session.ChunkCount,
            completed ? Enumerable.Range(0, session.ChunkCount).ToList() : sessions.Received(session),
            session.ExpiresOn,
            completed,
            completed ? session.ImageId : null);
    }
}

// One chunk. Content-Length is required and must be the chunk's length; the body is streamed to a temporary file while it is hashed, so nothing is buffered beyond a read buffer.
public sealed record PutUploadChunk(Guid UploadId, int Index, long? ContentLength, string? ChunkSha256, Stream Body) : IQuery<Result<Unit, Error>>
{
    private bool PrintMembers(System.Text.StringBuilder builder) => false;
}

public static class PutUploadChunkHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        PutUploadChunk command,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IUploadSessions sessions,
        IAppDbContext db,
        CancellationToken ct)
    {
        var opened = await UploadSessionAccess.OpenAsync(command.UploadId, true, true, authorizer, currentUser, sessions, db, ct);
        if (opened.IsFailure)
        {
            return opened.Error;
        }

        var session = opened.Value.Session;
        if (session.CompletedOn is not null)
        {
            return UploadSessionErrors.AlreadyCompleted;
        }

        if (command.Index < 0 || command.Index >= session.ChunkCount)
        {
            return UploadSessionErrors.ChunkIndexInvalid;
        }

        if (command.ContentLength != session.ChunkLength(command.Index))
        {
            return UploadSessionErrors.ChunkLengthInvalid;
        }

        if (UploadHashes.Normalize(command.ChunkSha256) is not { } sha256)
        {
            return UploadSessionErrors.ChunkHashInvalid;
        }

        // WSI1: read now, at every chunk: a link's upload stops at its next chunk when Slide Scan upload is switched off. The refusal keeps the session (and its chunks) until it expires, so it
        // continues if the setting is switched on again.
        if (currentUser.UploadLinkId is not null && !await SlideScanSetting.IsOnForCaseAsync(db, session.CaseId, ct))
        {
            return SlideScanErrors.NotEnabled;
        }

        var slidesOnly = false;
        using (var held = sessions.TryEnterChunk(session.Id))
        {
            if (held is null)
            {
                return UploadSessionErrors.Busy;
            }

            // Complete may have finished between the first look at the session and the lock: ask again now that nobody can finish it under us.
            if (await sessions.FindAsync(session.Id, ct) is not { CompletedOn: null })
            {
                return UploadSessionErrors.AlreadyCompleted;
            }

            var written = await sessions.WriteChunkAsync(session, command.Index, sha256, command.Body, UploadSessionSettings.ChunkTimeBudget(session.ChunkLength(command.Index)), ct);
            if (written.IsFailure)
            {
                return written.Error;
            }

            // UPLINK1's slide-only rule, as early as the first bytes allow: a link that sends a first chunk that is neither a TIFF (also SVS) nor a zip is refused now, with nothing kept, instead of
            // after gigabytes. (A TIFF or zip that turns out to be no slide is refused at complete, as for the normal upload.) Read while the chunk is held, so an abort cannot take the file away.
            if (command.Index == 0 && currentUser.UploadLinkId is not null)
            {
                try
                {
                    var head = await sessions.ReadHeadAsync(session, CaseImage.SniffLength, ct);
                    var imageType = CaseImage.SniffContentType(head);
                    var fileType = imageType is null ? CaseImage.SniffFileContentType(head) : CaseImage.NeutralContentType;
                    slidesOnly = imageType != "image/tiff" && fileType != "application/zip";
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    return UploadSessionErrors.NotFound;
                }
            }
        }

        if (slidesOnly)
        {
            sessions.TryDrop(session.Id);
            return UploadLinkErrors.SlidesOnly;
        }

        return Unit.Value;
    }
}

// Stores the file: the chunks go, in order, through the normal upload (UploadCaseImageHandler) as one stream, with the declared whole-file SHA-256 to check. Idempotent: a repeated call returns the
// stored file. The upload is held alone (the gate) until the commit and the marking are done, so a retry meets Busy or the finished file, never a half-finished one. What happens to the upload when
// the normal path refuses is an explicit list (Drops): KEPT until it expires are the refusals a later try can cure (a store that fails, the quotas, a full case, a link that ended while the file was
// stored, no room on the disk, Busy) and every code that is not on the other list; DROPPED are the ones no retry can cure (the hash, a non-slide, an unreadable or too large image, a bad name or size,
// a case or right that is gone).
public sealed record CompleteUploadSession(Guid UploadId, UploadCompletionGate Gate);

public static class CompleteUploadSessionHandler
{
    // Codes that end the upload. Anything else, including codes added later, keeps it.
    private static readonly HashSet<string> Drops =
    [
        UploadSessionErrors.HashMismatch.Code,
        UploadLinkErrors.SlidesOnly.Code,
        UploadLinkErrors.WrongCase.Code,
        CaseErrors.ImageUnreadable.Code,
        CaseErrors.ImageTooManyPixels.Code,
        CaseErrors.ImageTooLarge.Code,
        CaseErrors.FileNameInvalid.Code,
        CaseErrors.ParentNotAFolderOfTheCase.Code,
        CaseErrors.NotFound.Code,
        CaseErrors.InvalidTransition.Code,
        AccessRules.Forbidden.Code,
    ];

    public static async Task<Result<CaseImageDto, Error>> Handle(
        CompleteUploadSession command,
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
        IUploadSessions sessions,
        TimeProvider time,
        CancellationToken ct)
    {
        var opened = await UploadSessionAccess.OpenAsync(command.UploadId, true, true, authorizer, currentUser, sessions, db, ct);
        if (opened.IsFailure)
        {
            return opened.Error;
        }

        var session = opened.Value.Session;
        // Chunk requests that are still running (a stalled one ends at its idle time) are waited for a few seconds before the answer is Busy; another complete or abort is Busy at once.
        var alone = await sessions.TryEnterAloneAsync(session.Id, UploadSessionSettings.CompleteWaitsForChunks, ct);
        if (alone is null)
        {
            return UploadSessionErrors.Busy;
        }

        // From here the gate owns the lock: the endpoint lets it go after the commit and the marking.
        command.Gate.Hold(session.Id, alone);

        // The manifest as it is now that nobody else can change it.
        if (await sessions.FindAsync(session.Id, ct) is not { } current)
        {
            return UploadSessionErrors.NotFound;
        }

        session = current;

        // Done already (or done and not marked yet, after a crash): the stored file again, never a second copy.
        if (session.ImageId is { } claimed && await StoredFileAsync(db, session, claimed, settings, ct) is { } stored)
        {
            return stored;
        }

        if (session.CompletedOn is not null)
        {
            return UploadSessionErrors.NotFound;
        }

        var received = sessions.Received(session);
        if (received.Count != session.ChunkCount)
        {
            return UploadSessionErrors.Incomplete(session.ChunkCount - received.Count);
        }

        if (!sessions.HasRoomToStore(session))
        {
            return UploadSessionErrors.StorageFull;
        }

        // Always a new id: a claim whose commit was never confirmed (a crash, a failed save) is not reused, so the blob of an earlier try is never the key of this one.
        var imageId = Guid.CreateVersion7();
        session = await sessions.ClaimAsync(session, imageId, ct);
        await using var assembled = sessions.OpenAssembled(session);
        var read = new ReadUpload(_ => Task.FromResult(new UploadedFile(session.FileName, assembled, null)));
        var result = await UploadCaseImageHandler.Handle(
            new UploadCaseImage(session.CaseId, read, session.ParentId, session.Sha256, imageId),
            authorizer, db, clock, blobs, classifier, limits, ledger, settings, pending, currentUser, time, ct);
        if (result.IsFailure && Drops.Contains(result.Error.Code))
        {
            command.Gate.DropWhenReleased();
        }

        return result;
    }

    // The file of an earlier complete call, as the normal upload answered with it, if its rows are committed.
    private static async Task<CaseImageDto?> StoredFileAsync(IAppDbContext db, UploadSession session, Guid imageId, AccountSettings settings, CancellationToken ct)
    {
        var file = await db.CaseImages.AsNoTracking().SingleOrDefaultAsync(i => i.Id == imageId && i.CaseId == session.CaseId, ct);
        var document = file is null ? null : await db.CaseDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.Id == imageId && d.CaseId == session.CaseId, ct);
        if (file is null || document is null)
        {
            return null;
        }

        var position = document.Kind == CaseDocumentKind.Image
            ? await db.CaseDocuments.CountAsync(d => d.CaseId == session.CaseId && d.Kind == CaseDocumentKind.Image && d.SortOrder <= document.SortOrder, ct)
            : 0;
        return CaseFiles.Dto(file, document.Kind, position, settings);
    }
}

// The upload is given up: its chunks are removed. The owner only; an upload that is busy right now answers 409 and is left to the sweep if it is not tried again.
public sealed record AbortUploadSession(Guid UploadId) : IQuery<Result<Unit, Error>>;

public static class AbortUploadSessionHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        AbortUploadSession command,
        IAuthorizer authorizer,
        ICurrentUser currentUser,
        IUploadSessions sessions,
        IAppDbContext db,
        CancellationToken ct)
    {
        var opened = await UploadSessionAccess.OpenAsync(command.UploadId, false, false, authorizer, currentUser, sessions, db, ct);
        if (opened.IsFailure)
        {
            return opened.Error;
        }

        return sessions.TryDrop(opened.Value.Session.Id) ? Unit.Value : UploadSessionErrors.Busy;
    }
}
