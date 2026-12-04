using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// K1a (principles §16). Note: text on an image only. The other three are on the case. The type is iPath-owned: the legacy
// import never writes it after creating the row, and an edit never changes it.
public enum CommentType
{
    Note,
    Comment,
    FinalAssessment,
    FollowUp,
}

public enum CommentRemover
{
    Author,
    Manager,

    // The legacy import: the annotation was deleted or hidden in the old iPath after it had been imported.
    Import,
}

// A comment on a case, plain text; with DocumentId, on one document of that case (an image, a folder, an external
// slide). The caller checks that the document belongs to the case (the domain sees no other rows). LegacyType and LegacyStatus keep the old iPath's annotation type and status as they
// were, for a mapping decided later; the import (P1b) fills them, nothing reads them yet.
public sealed class Comment : AuditableEntity
{
    public const int TextMaxLength = 10_000;
    public const int LegacyTypeMaxLength = 50;

    // The one default rule, shared by the migration (written in SQL, tested against this) and Comment.Import: on an image a Note,
    // on the case a Comment.
    public static CommentType DefaultType(Guid? documentId) => documentId is null ? CommentType.Comment : CommentType.Note;

    private Comment(Guid id, Guid caseId, Guid authorId, string text, DateTimeOffset postedOn) : base(id)
    {
        CaseId = caseId;
        AuthorId = authorId;
        Text = text;
        PostedOn = postedOn;
        EditableUntil = postedOn;
    }

    public Guid CaseId { get; private set; }

    public Guid AuthorId { get; private set; }

    public Guid? DocumentId { get; private set; }

    public string Text { get; private set; }

    public DateTimeOffset PostedOn { get; private set; }

    // D1: the end of the author's grace time, fixed when the comment is posted (the community's grace time then). An
    // imported comment's grace time ended when it was posted.
    public DateTimeOffset EditableUntil { get; private set; }

    // CGRACE1: when the others were told about the comment (the bell rows were made), or the moment from which it never will be (an imported comment:
    // the import sets it). Null: the notification is still due at EditableUntil, or at "publish now". A concurrency token: of two writers (the job, the
    // author's "publish now") only one saves, so the people are told once.
    public DateTimeOffset? NotifiedOn { get; private set; }

    // D1: when the author clicked "Lock my opinion" (blind cases only); null otherwise.
    public DateTimeOffset? LockedAt { get; private set; }

    public CommentType Type { get; private set; }

    // VIEW1: the area of a slide (Wsi) the comment was written on; null for every other comment. Set when the comment is posted,
    // never changed, cleared by a tombstone.
    public ViewRegion? View { get; private set; }

    // K1b: an ICD-O morphology code from the value set of the comment's type; null for a comment without one and for every imported
    // comment. iPath-owned: the import never writes it (it is not in Reimport), a tombstone has none.
    public string? MorphologyCode { get; private set; }

    // K1a: a removed comment stays in the thread as a tombstone: the text is emptied in the row, RemovedOn says when and
    // RemovedBy who (the author before their lock, or a manager).
    public DateTimeOffset? RemovedOn { get; private set; }

    public CommentRemover? RemovedBy { get; private set; }

    public bool IsRemoved => RemovedOn is not null;

    public string? LegacyType { get; private set; }

    public int? LegacyStatus { get; private set; }

    // The annotation's id in the old iPath (the import); unique.
    public int? LegacyId { get; private set; }

    public DateTimeOffset? ImportedOn { get; private set; }

    // IMP2A: an image's own legacy comment (LegacyId = -image id). It is not an opinion the sender gave, so it never counts as
    // "own opinion" for the blind rule nor as a hidden opinion of others.
    public bool IsImportedImageComment => DocumentId is not null && LegacyId < 0;

    public bool ChangedSinceImport => ImportedOn is { } imported && ModifiedOn > imported;

    // A legacy annotation, without a per-row event (one audit entry per import run). type: the image comments (IMP2A) are
    // Comments, not Notes; null takes the default rule.
    public static Result<Comment, Error> Import(
        Guid id,
        Guid caseId,
        Guid? documentId,
        Guid authorId,
        string? text,
        DateTimeOffset postedOn,
        string? legacyType,
        int? legacyStatus,
        int legacyId,
        DateTimeOffset now,
        CommentType? type = null)
    {
        var valid = ValidText(text);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        return new Comment(id, caseId, authorId, valid.Value, postedOn)
        {
            DocumentId = documentId,
            Type = type ?? DefaultType(documentId),
            LegacyType = Limit(legacyType),
            LegacyStatus = legacyStatus,
            LegacyId = legacyId,
            ImportedOn = now,
            NotifiedOn = now,
        };
    }

    // OW1, the old system wins: the legacy annotation is written over the row, edited here or not, and a tombstone is lifted.
    // Restored: the tombstone was made here (not by an earlier import). Type, MorphologyCode and the responses are iPath's
    // own and never written. Unchanged: the legacy values equal the row.
    public Result<ReimportChange, Error> Reimport(Guid caseId, Guid? documentId, Guid authorId, string? text, DateTimeOffset postedOn, string? legacyType, int? legacyStatus, DateTimeOffset now)
    {
        var valid = ValidText(text);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var type = Limit(legacyType);
        if (!IsRemoved && CaseId == caseId && DocumentId == documentId && AuthorId == authorId && Text == valid.Value && PostedOn == postedOn && LegacyType == type && LegacyStatus == legacyStatus)
        {
            return ReimportChange.Unchanged;
        }

        var restored = IsRemoved && RemovedBy != CommentRemover.Import;
        (CaseId, DocumentId, AuthorId, Text, PostedOn, EditableUntil, LegacyType, LegacyStatus, ImportedOn, RemovedOn, RemovedBy) =
            (caseId, documentId, authorId, valid.Value, postedOn, postedOn, type, legacyStatus, now, null, null);
        return restored ? ReimportChange.Restored : ReimportChange.Updated;
    }

    public static Result<Comment, Error> Post(
        Guid id,
        Guid caseId,
        Guid? documentId,
        Guid authorId,
        string? text,
        DateTimeOffset postedOn,
        TimeSpan graceTime,
        CommentType? type = null,
        string? morphologyCode = null,
        bool hasForm = false,
        ViewRegion? view = null,
        CaseDocumentKind? documentKind = null)
    {
        var valid = ValidText(text, hasForm);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var placed = CheckView(view, documentId, documentKind);
        if (placed.IsFailure)
        {
            return placed.Error;
        }

        var comment = new Comment(id, caseId, authorId, valid.Value, postedOn)
        {
            DocumentId = documentId,
            Type = type ?? DefaultType(documentId),
            MorphologyCode = morphologyCode,
            View = view,
            EditableUntil = postedOn + (graceTime > TimeSpan.Zero ? graceTime : TimeSpan.Zero),
        };
        comment.Raise(new CommentPosted(id, caseId, authorId, postedOn));
        return comment;
    }

    // VIEW1: only a comment on a whole-slide image can carry a view. The caller gives the kind of the comment's document (the domain
    // sees no other rows); the handler calls this early, for the order of the 400s, and Post calls it again.
    public static Result<Unit, Error> CheckView(ViewRegion? view, Guid? documentId, CaseDocumentKind? documentKind)
    {
        if (view is null)
        {
            return Unit.Value;
        }

        if (documentId is null)
        {
            return CaseErrors.ViewRegionNeedsDocument;
        }

        if (documentKind != CaseDocumentKind.Wsi)
        {
            return CaseErrors.ViewRegionNotOnThisDocument;
        }

        return view.Thumbnail is { } thumbnail && thumbnail.Length > ViewRegion.MaxThumbnailChars
            ? CaseErrors.ViewThumbnailInvalid
            : Unit.Value;
    }

    // CGRACE1: the comment's notification is done (the caller has just made the bell rows) at the end of its grace time, or at once when that is now.
    public void MarkNotified(DateTimeOffset now) => NotifiedOn = now;

    // CGRACE1: a comment is a draft until its grace time is over (EditableUntil): only its author sees it, nobody is told. Published: the time has come and it was
    // not removed as a draft. A draft its author deleted is never published, not even as a tombstone (nobody else ever saw it): RemovedOn before EditableUntil.
    // The queries say the same in SQL (ContentAccess.NotDrafts); this is the one rule for a comment already in memory.
    public bool IsDraft(DateTimeOffset now) => now < EditableUntil && !IsRemoved;

    public bool NeverPublished => RemovedOn is { } removed && removed < EditableUntil;

    public bool IsPublished(DateTimeOffset now) => now >= EditableUntil && !NeverPublished;

    // Locked: the author locked it, or its grace time has ended. In a blind case only a locked opinion counts.
    public bool IsLocked(DateTimeOffset now) => LockedAt is not null || now >= EditableUntil;

    // Who may edit is the caller's decision (ContentAccess.CommentRights); this only changes the content. morphologyCode: null leaves it,
    // "" clears it, anything else is set (the caller has checked it against the value set). answersChanged: the caller replaced the
    // form answers. hasForm: the comment carries a form, so its text may be empty.
    public Result<Unit, Error> Edit(string? text, DateTimeOffset occurredOn, string? morphologyCode = null, bool answersChanged = false, bool hasForm = false)
    {
        if (IsRemoved)
        {
            return CaseErrors.CommentRemoved;
        }

        // A missing text leaves the text of a comment that has a form (the API's "absent leaves it"); an empty one empties it.
        var valid = ValidText(text ?? (hasForm ? Text : null), hasForm);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var code = morphologyCode is null ? MorphologyCode : morphologyCode.Length == 0 ? null : morphologyCode;
        var textChanged = valid.Value != Text;
        var codeChanged = code != MorphologyCode;
        if (!textChanged && !codeChanged && !answersChanged)
        {
            return Unit.Value;
        }

        Text = valid.Value;
        MorphologyCode = code;
        Raise(new CommentEdited(Id, CaseId, occurredOn, textChanged, codeChanged, answersChanged));
        return Unit.Value;
    }

    // K1a: the tombstone. Who may remove is the caller's decision (CommentRights.Delete). The text is dropped, not hidden.
    public Result<Unit, Error> Remove(CommentRemover by, DateTimeOffset now)
    {
        if (IsRemoved)
        {
            return CaseErrors.CommentRemoved;
        }

        Text = string.Empty;
        MorphologyCode = null;
        View = null;
        RemovedOn = now;
        RemovedBy = by;
        Raise(new CommentRemoved(Id, CaseId, by, now));
        return Unit.Value;
    }

    // The legacy import's tombstone for an imported comment that is gone in the old iPath, edited here or not: the same effects as Remove,
    // but no per-row event (the import records one audit entry per run) and no LegacyRemoval (a deletion in legacy is not a removal in iPath).
    // Its CommentResponse, if any, is left alone: nothing reads the answers of a tombstone.
    public void RemoveByImport(DateTimeOffset now)
    {
        Text = string.Empty;
        MorphologyCode = null;
        View = null;
        RemovedOn = now;
        RemovedBy = CommentRemover.Import;
        ImportedOn = now;
    }

    public Result<Unit, Error> Lock(DateTimeOffset now)
    {
        if (IsRemoved)
        {
            return CaseErrors.CommentRemoved;
        }

        if (IsLocked(now))
        {
            return CaseErrors.CommentLocked;
        }

        // CGRACE1: locking an opinion is its publication (the others see it, the author sees theirs): the grace time ends now.
        LockedAt = now;
        EditableUntil = now;
        Raise(new CommentLocked(Id, CaseId, now));
        return Unit.Value;
    }

    private static Result<string, Error> ValidText(string? text, bool optional = false)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return optional ? string.Empty : CaseErrors.CommentRequired;
        }

        return trimmed.Length > TextMaxLength ? CaseErrors.CommentLength : trimmed;
    }

    private static string? Limit(string? legacyType)
    {
        var trimmed = legacyType?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > LegacyTypeMaxLength ? trimmed[..LegacyTypeMaxLength] : trimmed;
    }
}
