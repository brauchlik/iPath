using System.Text;
using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// Decision 22 §3.1: who sees a case follows from this state alone; Removed carries a reason.
public enum CaseState
{
    Draft,
    Published,
    Unpublished,
    Removed,
}

// Plain: text typed in the new system. LegacyHtml: the old iPath's HTML, kept as imported and only ever served sanitised.
public enum DescriptionFormat
{
    Plain,
    LegacyHtml,
}

// Title, subtitle (one line, free text) and accession no. are the admin fields (concept 24); CaseType and BodySiteCode are the normalised secondary
// fields that the questionnaire will fill later.
public sealed record CaseValues(
    string? Title,
    string? AccessionNo,
    string? Description,
    DescriptionFormat DescriptionFormat,
    string? CaseType,
    string? BodySiteCode,
    string? Subtitle = null);

// What only the import sets: the old free-text "type" (a session or series number as often as a case type, so never
// CaseType), and the old per-case options. CommentsHiddenUntilOwnComment is legacy option_hidecomments ("blind
// opinions"); LegacyAllowAdd is option_allowadd (others may add documents), stored for a later decision.
public sealed record LegacyCaseFields(string? LegacyType, bool CommentsHiddenUntilOwnComment, bool LegacyAllowAdd)
{
    public static LegacyCaseFields None { get; } = new(null, false, false);
}

// The case's content fields, stored as one json column. Only Description and Subtitle are queried (the case search); the title,
// which is sorted and paged on, stays a column of the case. DescriptionFormat is stored by name.
// BSQ1: one optional qualifier of the body site (axis + code + code system), stored in the case's Content JSON.
public sealed record BodySiteQualifier(string Axis, string Code, string System);

public sealed record CaseContent
{
    public string? Description { get; init; }

    public string? Subtitle { get; init; }

    public string? AccessionNo { get; init; }

    public string? CaseType { get; init; }

    public string? BodySiteCode { get; init; }

    // BSQ1: parallel arrays so EF maps them inside the existing JSON complex property (no migration, old rows lack the keys).
    public string[]? BodySiteQualifierAxes { get; init; }

    public string[]? BodySiteQualifierCodes { get; init; }

    public string[]? BodySiteQualifierSystems { get; init; }

    public IReadOnlyList<BodySiteQualifier> Qualifiers()
    {
        var axes = BodySiteQualifierAxes;
        var codes = BodySiteQualifierCodes;
        var systems = BodySiteQualifierSystems;
        if (axes is null || codes is null || systems is null)
        {
            return [];
        }

        var count = Math.Min(axes.Length, Math.Min(codes.Length, systems.Length));
        return Enumerable.Range(0, count).Select(i => new BodySiteQualifier(axes[i], codes[i], systems[i])).ToList();
    }

    public string? LegacyType { get; init; }

    public string? LegacyDescriptionHtml { get; init; }

    public DescriptionFormat DescriptionFormat { get; init; }
}

public sealed class Case : AuditableEntity
{
    public const int TitleMaxLength = 200;
    public const int SubtitleMaxLength = 300;
    public const int AccessionNoMaxLength = 50;
    public const int DescriptionMaxLength = 200_000;
    public const int CaseTypeMaxLength = 50;
    public const int LegacyTypeMaxLength = 100;
    public const int BodySiteCodeMaxLength = 20;
    public const int RemovalReasonMaxLength = 500;
    public const string DeletedInLegacyReason = "Deleted in the old iPath";

    private Case(Guid id, Guid groupId, Guid ownerId, string title, DateTimeOffset enteredOn, int? legacyId) : base(id)
    {
        GroupId = groupId;
        OwnerId = ownerId;
        Title = title;
        EnteredOn = enteredOn;
        LegacyId = legacyId;
        State = CaseState.Draft;
    }

    public Guid GroupId { get; private set; }

    public Guid OwnerId { get; private set; }

    public string Title { get; private set; }

    // The persisted content fields live in one json column (Content); the properties below read and write through it.
    public CaseContent Content { get; private set; } = new();

    public string? AccessionNo
    {
        get => Content.AccessionNo;
        private set => Content = Content with { AccessionNo = value };
    }

    public string? Subtitle
    {
        get => Content.Subtitle;
        private set => Content = Content with { Subtitle = value };
    }

    public string? Description
    {
        get => Content.Description;
        private set => Content = Content with { Description = value };
    }

    public DescriptionFormat DescriptionFormat
    {
        get => Content.DescriptionFormat;
        private set => Content = Content with { DescriptionFormat = value };
    }

    // CE1 fix round (item 7): the old iPath's HTML of a description that was since edited here as plain text, kept
    // untouched; null while the description was never edited (then Description itself holds the legacy HTML). A
    // re-import overwrites the edited text with the legacy one and clears this field (OW1).
    public string? LegacyDescriptionHtml
    {
        get => Content.LegacyDescriptionHtml;
        private set => Content = Content with { LegacyDescriptionHtml = value };
    }

    public string? CaseType
    {
        get => Content.CaseType;
        private set => Content = Content with { CaseType = value };
    }

    public string? BodySiteCode
    {
        get => Content.BodySiteCode;
        private set => Content = Content with { BodySiteCode = value };
    }

    public IReadOnlyList<BodySiteQualifier> BodySiteQualifiers => Content.Qualifiers();

    public string? LegacyType
    {
        get => Content.LegacyType;
        private set => Content = Content with { LegacyType = value };
    }

    // "Blind opinions" (consensus, D1): while set, an opinion counts only once it is locked, and a viewer sees the
    // others' locked opinions only once their own is locked too (ContentAccess.VisibleComments).
    public bool CommentsHiddenUntilOwnComment { get; private set; }

    public bool LegacyAllowAdd { get; private set; }

    public CaseState State { get; private set; }

    public string? RemovalReason { get; private set; }

    // When the case was entered: now for a new case, the original date for an imported one. Lists sort by it; the
    // audit fields say when the row was written.
    public DateTimeOffset EnteredOn { get; private set; }

    public DateTimeOffset? PublishedOn { get; private set; }

    // D1: a draft untouched for a while (Drafts:TrashAfter) is moved to the trash by the daily sweep. Nobody sees it
    // any more, its sender neither; a system admin lists the trash and purges it.
    public DateTimeOffset? TrashedOn { get; private set; }

    public bool IsTrashed => TrashedOn is not null;

    // The case's id in the old iPath, for the import (P1b); unique.
    public int? LegacyId { get; private set; }

    // The last time the legacy import wrote this row. A later ModifiedOn means someone changed it here since; a
    // re-import then overwrites it and reports ChangedHere (OW1).
    public DateTimeOffset? ImportedOn { get; private set; }

    public bool ChangedSinceImport => ImportedOn is { } imported && ModifiedOn > imported;

    // Optimistic concurrency (CE1): every change made in iPath increments it, and the database refuses a save whose
    // loaded value is no longer current. An edit also names the version it was made on. The legacy import's own writes
    // leave it alone: the import has its own guard (row locks), and a user's change that read the
    // case during an import batch must still be saved (P1b fix 6).
    public int Version { get; private set; }

    public bool HasTitle => Title.Length > 0;

    public static Result<Case, Error> Create(
        Guid id,
        Guid groupId,
        Guid ownerId,
        CaseValues values,
        DateTimeOffset enteredOn,
        int? legacyId,
        DateTimeOffset occurredOn)
    {
        var valid = Validate(values);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var v = valid.Value;
        var created = new Case(id, groupId, ownerId, v.Title!, enteredOn, legacyId)
        {
            AccessionNo = v.AccessionNo,
            Subtitle = v.Subtitle,
            Description = v.Description,
            DescriptionFormat = v.DescriptionFormat,
            CaseType = v.CaseType,
            BodySiteCode = v.BodySiteCode,
        };
        created.Raise(new CaseCreated(id, groupId, ownerId, occurredOn));
        return created;
    }

    // A new case entered in the wizard (CE1): a draft from the first step on, so its title may still be empty (stored as
    // ""); the first publication needs a title, text or answers (WIZ3), checked by the handler.
    public static Result<Case, Error> StartDraft(Guid id, Guid groupId, Guid ownerId, CaseValues values, DateTimeOffset now, bool blindOpinions = false)
    {
        var valid = Validate(values with { DescriptionFormat = DescriptionFormat.Plain }, requireTitle: false);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var v = valid.Value;
        var created = new Case(id, groupId, ownerId, v.Title ?? string.Empty, now, null)
        {
            AccessionNo = v.AccessionNo,
            Subtitle = v.Subtitle,
            Description = v.Description,
            DescriptionFormat = DescriptionFormat.Plain,
            CaseType = v.CaseType,
            BodySiteCode = v.BodySiteCode,
            CommentsHiddenUntilOwnComment = blindOpinions,
        };
        created.Raise(new CaseCreated(id, groupId, ownerId, now));
        return created;
    }

    // A legacy case, written by the import in its mapped state (Published or Unpublished) and without per-row events:
    // the import records one audit entry per run.
    public static Result<Case, Error> Import(
        Guid id,
        Guid groupId,
        Guid ownerId,
        CaseValues values,
        LegacyCaseFields legacy,
        CaseState state,
        DateTimeOffset enteredOn,
        int legacyId,
        DateTimeOffset now)
    {
        var valid = Validate(values);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        if (state is not (CaseState.Published or CaseState.Unpublished))
        {
            return CaseErrors.InvalidTransition;
        }

        var imported = new Case(id, groupId, ownerId, valid.Value.Title!, enteredOn, legacyId);
        imported.Apply(valid.Value, Clean(legacy), state, now);
        imported.PublishedOn = enteredOn;
        return imported;
    }

    // OW1, the old system wins: the import's update of a case it wrote earlier, whether or not it was changed here. The
    // owner, the legacy fields and the state follow legacy (a case removed here is back); CaseType and BodySiteCode are
    // iPath's own and never written. Unchanged: the legacy values equal the row. enteredOn null (legacy has no entry date): the stored
    // EnteredOn and PublishedOn stay (the import time is only the date of a case created by the run), so a row does not become new again
    // and "Updated" on every run.
    //
    // hasNativeComments: the case holds comments made here. Their blind opinions stay hidden: a blind flag set here is never switched
    // off by the import while they exist (legacy true still applies).
    public Result<ReimportChange, Error> Reimport(Guid ownerId, CaseValues values, LegacyCaseFields legacy, CaseState state, DateTimeOffset? enteredOn, DateTimeOffset now, bool hasNativeComments = false)
    {
        var valid = Validate(values);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        if (state is not (CaseState.Published or CaseState.Unpublished))
        {
            return CaseErrors.InvalidTransition;
        }

        var v = valid.Value;
        var l = Clean(legacy);
        if (hasNativeComments && CommentsHiddenUntilOwnComment)
        {
            l = l with { CommentsHiddenUntilOwnComment = true };
        }

        if (OwnerId == ownerId && Title == v.Title && AccessionNo == v.AccessionNo && Subtitle == v.Subtitle && Description == v.Description
            && DescriptionFormat == v.DescriptionFormat
            && LegacyType == l.LegacyType && CommentsHiddenUntilOwnComment == l.CommentsHiddenUntilOwnComment
            && LegacyAllowAdd == l.LegacyAllowAdd && State == state && EnteredOn == (enteredOn ?? EnteredOn) && PublishedOn == (enteredOn ?? PublishedOn))
        {
            return ReimportChange.Unchanged;
        }

        var restored = State == CaseState.Removed && RemovalReason != DeletedInLegacyReason;
        OwnerId = ownerId;
        EnteredOn = enteredOn ?? EnteredOn;
        PublishedOn = enteredOn ?? PublishedOn;
        ApplyLegacy(v, l, state, now);
        LegacyDescriptionHtml = null;
        return restored ? ReimportChange.Restored : ReimportChange.Updated;
    }

    public static Result<CaseValues, Error> Validate(CaseValues values, bool requireTitle = true)
    {
        var title = Clean(values.Title);
        if (title is null && requireTitle)
        {
            return CaseErrors.TitleRequired;
        }

        if (title?.Length > TitleMaxLength)
        {
            return CaseErrors.TitleLength;
        }

        var accessionNo = Clean(values.AccessionNo);
        if (accessionNo?.Length > AccessionNoMaxLength)
        {
            return CaseErrors.AccessionNoLength;
        }

        var subtitle = Clean(values.Subtitle);
        if (subtitle?.Length > SubtitleMaxLength)
        {
            return CaseErrors.SubtitleLength;
        }

        if (subtitle is not null && subtitle.Any(IsLineBreak))
        {
            return CaseErrors.SubtitleLineBreak;
        }

        var description = string.IsNullOrWhiteSpace(values.Description) ? null : values.Description;
        if (description?.Length > DescriptionMaxLength)
        {
            return CaseErrors.DescriptionLength;
        }

        if (!Enum.IsDefined(values.DescriptionFormat))
        {
            return CaseErrors.UnknownDescriptionFormat;
        }

        var caseType = Clean(values.CaseType);
        var bodySite = Clean(values.BodySiteCode);
        if (caseType?.Length > CaseTypeMaxLength || bodySite?.Length > BodySiteCodeMaxLength)
        {
            return CaseErrors.CodeLength;
        }

        return new CaseValues(title, accessionNo, description, values.DescriptionFormat, caseType, bodySite, subtitle);
    }

    // The editable fields (CE1): title, accession no., case type and the description as plain text. A legacy (HTML)
    // description is kept when description is null, and replaced by plain text otherwise. Drafts may stay untitled.
    // subtitle null keeps the stored one, blank clears it. blindOpinions null keeps the option; switching it off shows every opinion at once (ContentAccess.VisibleComments).
    public Result<Unit, Error> Edit(
        string? title,
        string? accessionNo,
        string? caseType,
        string? description,
        DateTimeOffset occurredOn,
        bool? blindOpinions = null,
        string? subtitle = null)
    {
        if (State == CaseState.Removed)
        {
            return CaseErrors.InvalidTransition;
        }

        var keepLegacy = DescriptionFormat == DescriptionFormat.LegacyHtml && description is null;
        var values = new CaseValues(
            title,
            accessionNo,
            keepLegacy ? Description : description,
            keepLegacy ? DescriptionFormat.LegacyHtml : DescriptionFormat.Plain,
            caseType,
            BodySiteCode,
            subtitle ?? Subtitle);
        var valid = Validate(values, requireTitle: State != CaseState.Draft && HasTitle);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var v = valid.Value;
        var newTitle = v.Title ?? string.Empty;
        var changed = new List<string>();
        if (newTitle != Title)
        {
            changed.Add(nameof(Title));
        }

        if (v.AccessionNo != AccessionNo)
        {
            changed.Add(nameof(AccessionNo));
        }

        if (v.Subtitle != Subtitle)
        {
            changed.Add(nameof(Subtitle));
        }

        if (v.CaseType != CaseType)
        {
            changed.Add(nameof(CaseType));
        }

        if (v.Description != Description || v.DescriptionFormat != DescriptionFormat)
        {
            changed.Add(nameof(Description));
        }

        if (blindOpinions is { } blind && blind != CommentsHiddenUntilOwnComment)
        {
            changed.Add(nameof(CommentsHiddenUntilOwnComment));
        }

        if (changed.Count == 0)
        {
            return Unit.Value;
        }

        var blindChanged = blindOpinions is { } nowBlind && nowBlind != CommentsHiddenUntilOwnComment;
        Raise(new CaseEdited(Id, changed, occurredOn, blindChanged ? blindOpinions : null));
        CommentsHiddenUntilOwnComment = blindOpinions ?? CommentsHiddenUntilOwnComment;
        if (DescriptionFormat == DescriptionFormat.LegacyHtml && v.DescriptionFormat == DescriptionFormat.Plain)
        {
            LegacyDescriptionHtml ??= Description;
        }

        (Title, Subtitle, AccessionNo, CaseType, Description, DescriptionFormat) = (newTitle, v.Subtitle, v.AccessionNo, v.CaseType, v.Description, v.DescriptionFormat);
        Version++;
        return Unit.Value;
    }

    // W2 (rules B1 to B4): the ICD-O topography code the Forms wizard's first page sets; null clears it. Same access as Edit.
    // BSQ1: qualifiers are passed already validated by the handler; null keeps the stored list (and an empty code clears it).
    public Result<Unit, Error> SetBodySite(string? code, DateTimeOffset occurredOn) => SetBodySite(code, null, occurredOn);

    public Result<Unit, Error> SetBodySite(string? code, IReadOnlyList<BodySiteQualifier>? qualifiers, DateTimeOffset occurredOn)
    {
        if (State == CaseState.Removed)
        {
            return CaseErrors.InvalidTransition;
        }

        var valid = ValidBodySite(code);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var qualifierList = qualifiers is null ? (valid.Value is null ? [] : BodySiteQualifiers.ToList()) : ValidQualifiers(qualifiers);
        if (qualifierList.IsFailure)
        {
            return qualifierList.Error;
        }

        var final = valid.Value is null ? [] : qualifierList.Value;
        if (final.Count == 0)
        {
            final = [];
        }

        var changed = new List<string>();
        if (valid.Value != BodySiteCode)
        {
            changed.Add(nameof(BodySiteCode));
            BodySiteCode = valid.Value;
        }

        if (!final.SequenceEqual(BodySiteQualifiers, QualifierComparer.Instance))
        {
            changed.Add(nameof(BodySiteQualifiers));
            Content = Content with
            {
                BodySiteQualifierAxes = final.Count == 0 ? null : final.Select(q => q.Axis).ToArray(),
                BodySiteQualifierCodes = final.Count == 0 ? null : final.Select(q => q.Code).ToArray(),
                BodySiteQualifierSystems = final.Count == 0 ? null : final.Select(q => q.System).ToArray(),
            };
        }

        if (changed.Count > 0)
        {
            Raise(new CaseEdited(Id, changed, occurredOn));
            Version++;
        }

        return Unit.Value;
    }

    private static Result<List<BodySiteQualifier>, Error> ValidQualifiers(IReadOnlyList<BodySiteQualifier> qualifiers)
    {
        var result = new List<BodySiteQualifier>();
        var axes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in qualifiers)
        {
            var axis = CleanCode(q.Axis);
            var code = CleanCode(q.Code);
            var system = Clean(q.System);
            if (axis is null || code is null || system is null || axis.Length > 50 || code.Length > 64 || system.Length > 300 || !axes.Add(axis))
            {
                return CaseErrors.BodySiteQualifierInvalid;
            }

            result.Add(new BodySiteQualifier(axis, code, system));
        }

        return result;
    }

    private sealed class QualifierComparer : IEqualityComparer<BodySiteQualifier>
    {
        public static readonly QualifierComparer Instance = new();

        public bool Equals(BodySiteQualifier? x, BodySiteQualifier? y) =>
            x is null ? y is null : y is not null && x.Axis == y.Axis && x.Code == y.Code && x.System == y.System;

        public int GetHashCode(BodySiteQualifier obj) => HashCode.Combine(obj.Axis, obj.Code, obj.System);
    }

    // Blank is none; anything else must be a topography code (B3).
    public static Result<string?, Error> ValidBodySite(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return (string?)null;
        }

        return Topography.Parse(code) is { } parsed ? parsed : CaseErrors.BodySiteInvalid;
    }

    // Draft or Unpublished to Published. The first publication date is kept. Whether a draft has anything to publish is the handler's check (WIZ3).
    public Result<Unit, Error> Publish(DateTimeOffset occurredOn)
    {
        if (State is not (CaseState.Draft or CaseState.Unpublished))
        {
            return CaseErrors.InvalidTransition;
        }

        Raise(new CaseStateChanged(Id, State, CaseState.Published, null, occurredOn));
        State = CaseState.Published;
        PublishedOn ??= occurredOn;
        Version++;
        return Unit.Value;
    }

    // Only a draft is discarded (deleted with its documents); a published case is unpublished or removed instead.
    public Result<Unit, Error> Discard(int imageCount, DateTimeOffset occurredOn)
    {
        if (State != CaseState.Draft)
        {
            return CaseErrors.NotADraft;
        }

        Raise(new CaseDiscarded(Id, GroupId, imageCount, occurredOn));
        return Unit.Value;
    }

    // D1: the daily sweep's move of an abandoned draft. The version changes, so an edit or upload that read the draft
    // before conflicts instead of reviving it.
    public Result<Unit, Error> MoveToTrash(int imageCount, DateTimeOffset occurredOn)
    {
        if (State != CaseState.Draft || IsTrashed)
        {
            return CaseErrors.NotADraft;
        }

        Raise(new CaseTrashed(Id, GroupId, OwnerId, imageCount, occurredOn));
        TrashedOn = occurredOn;
        Version++;
        return Unit.Value;
    }

    // D1: a system admin deletes a trashed draft for good (the caller removes its rows; the files go after the commit).
    public Result<Unit, Error> Purge(int imageCount, DateTimeOffset occurredOn)
    {
        if (!IsTrashed)
        {
            return CaseErrors.NotTrashed;
        }

        Raise(new CasePurged(Id, GroupId, OwnerId, imageCount, occurredOn));
        return Unit.Value;
    }

    // D1: a moderator, community admin or the system admin asked for the hidden opinions of this blind case. The case
    // itself does not change; the event is the audit entry.
    public void RecordHiddenOpinionsRevealed(int count, DateTimeOffset occurredOn) =>
        Raise(new HiddenOpinionsRevealed(Id, count, occurredOn));

    // Image changes increment the version too (CE1 fix round, item 2): a discard and an upload of the same draft that
    // overlap then conflict on the case row, instead of the cascade removing the new image silently.
    public void RecordImageAdded(Guid imageId, DateTimeOffset occurredOn)
    {
        Raise(new CaseImageAdded(Id, imageId, occurredOn));
        Version++;
    }

    public void RecordImageRemoved(Guid imageId, DateTimeOffset occurredOn)
    {
        Raise(new CaseImageRemoved(Id, imageId, occurredOn));
        Version++;
    }

    public void RecordFolderAdded(Guid folderId, DateTimeOffset occurredOn)
    {
        Raise(new CaseFolderAdded(Id, folderId, occurredOn));
        Version++;
    }

    public void RecordFolderRemoved(Guid folderId, DateTimeOffset occurredOn)
    {
        Raise(new CaseFolderRemoved(Id, folderId, occurredOn));
        Version++;
    }

    // V1a: editing a file's title or description is no structural change, so the version stays.
    public Result<Unit, Error> RecordDocumentEdited(Guid documentId, IReadOnlyList<string> fields, DateTimeOffset occurredOn)
    {
        if (State == CaseState.Removed)
        {
            return CaseErrors.InvalidTransition;
        }

        if (fields.Count > 0)
        {
            Raise(new CaseDocumentEdited(Id, documentId, fields, occurredOn));
        }

        return Unit.Value;
    }

    // W1: a QuestionnaireResponse is a child of the case, so a save changes the version as an image does.
    public void RecordResponseSaved(Guid questionnaireId, int versionNumber, DateTimeOffset occurredOn)
    {
        Raise(new CaseResponseSaved(Id, questionnaireId, versionNumber, occurredOn));
        Version++;
    }

    // W2 (R11): the sender switched to another form or to free text only; the response row goes with this.
    public void RecordResponseRemoved(Guid questionnaireId, DateTimeOffset occurredOn)
    {
        Raise(new CaseResponseRemoved(Id, questionnaireId, occurredOn));
        Version++;
    }

    public void RecordImagesReordered(Guid? coverImageId, DateTimeOffset occurredOn)
    {
        Raise(new CaseImagesReordered(Id, coverImageId, occurredOn));
        Version++;
    }

    public Result<Unit, Error> Unpublish(DateTimeOffset occurredOn)
    {
        if (State != CaseState.Published)
        {
            return CaseErrors.InvalidTransition;
        }

        Raise(new CaseStateChanged(Id, State, CaseState.Unpublished, null, occurredOn));
        State = CaseState.Unpublished;
        Version++;
        return Unit.Value;
    }

    public Result<Unit, Error> Remove(string? reason, DateTimeOffset occurredOn)
    {
        var cleaned = Clean(reason);
        if (cleaned is null || cleaned.Length > RemovalReasonMaxLength)
        {
            return CaseErrors.RemovalReasonRequired;
        }

        if (State == CaseState.Removed)
        {
            return CaseErrors.InvalidTransition;
        }

        Raise(new CaseStateChanged(Id, State, CaseState.Removed, cleaned, occurredOn));
        State = CaseState.Removed;
        RemovalReason = cleaned;
        Version++;
        return Unit.Value;
    }

    // The import's removal of a case deleted in the old iPath since it was imported (P1b fix round, decision 2), edited
    // here or not (OW1). Audited like any removal; a later undelete in legacy publishes it again.
    public Result<Unit, Error> RemoveDeletedInLegacy(DateTimeOffset now)
    {
        var removed = Remove(DeletedInLegacyReason, now);
        if (removed.IsSuccess)
        {
            ImportedOn = now;
        }

        return removed;
    }

    // The import removed or hid a document of this case. The caller marks the row modified (its audit stamp is what the phone's sync
    // watches); a case changed here since the import stays marked as changed, anything else moves its import time to the same
    // instant as the stamp, so a later run does not take the touch for an edit. No Version: an open edit form must not conflict.
    public void DocumentsChangedByImport(DateTimeOffset now)
    {
        if (ImportedOn is not null && !ChangedSinceImport)
        {
            ImportedOn = now;
        }
    }

    private void Apply(CaseValues v, LegacyCaseFields legacy, CaseState state, DateTimeOffset now)
    {
        ApplyLegacy(v, legacy, state, now);
        CaseType = v.CaseType;
        BodySiteCode = v.BodySiteCode;
    }

    private void ApplyLegacy(CaseValues v, LegacyCaseFields legacy, CaseState state, DateTimeOffset now)
    {
        LegacyType = legacy.LegacyType;
        CommentsHiddenUntilOwnComment = legacy.CommentsHiddenUntilOwnComment;
        LegacyAllowAdd = legacy.LegacyAllowAdd;
        RemovalReason = null;
        Title = v.Title!;
        AccessionNo = v.AccessionNo;
        Subtitle = v.Subtitle;
        Description = v.Description;
        DescriptionFormat = v.DescriptionFormat;
        State = state;
        ImportedOn = now;
    }

    private static LegacyCaseFields Clean(LegacyCaseFields legacy)
    {
        var type = Clean(legacy.LegacyType);
        return legacy with { LegacyType = type is { Length: > LegacyTypeMaxLength } ? TextLimit.Cut(type, LegacyTypeMaxLength) : type };
    }

    // How the case's own short codes (case type, body site) are cleaned before they are compared or stored.
    public static string? CleanCode(string? value) => Clean(value);

    private static bool IsLineBreak(char c) => c is '\r' or '\n' or '\u0085' or '\v' or '\f' or '\u2028' or '\u2029';

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Normalize(NormalizationForm.FormC);
}
