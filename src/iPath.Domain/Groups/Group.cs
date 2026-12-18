using iPath.Domain.Questionnaires;
using iPath.Domain.TaskAssignments;
using System.Globalization;
using System.Text;
using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Domain.Groups;

// Decision 21 §2. Inherit + delta: the community's members plus the group's own Member and Moderator rows, minus its Banned rows.
public enum GroupMembershipMode
{
    Own,
    Inherit,
    InheritDelta,
}

// One role per membership row (M1). Moderator implies membership; Banned excludes the user from the group.
public enum GroupRole
{
    Member,
    Moderator,
    Banned,
}

public enum BlindOpinionsMode
{
    Never,
    Optional,
    Default,
}

// A group lives in exactly one home community. Who its members are is never read from the rows directly: the
// effective-members resolver applies the mode. Secondary-community links are their own rows (GroupCommunityLink).
public sealed class Group : AuditableEntity
{
    public const int NameMinLength = 3;
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 2000;
    public const int CaseTemplateMaxLength = 4000;
    public const int MaxCaseTypes = 20;

    private Group(Guid id, Guid communityId, string name, GroupMembershipMode membershipMode, int? legacyId) : base(id)
    {
        CommunityId = communityId;
        Name = name;
        NormalizedName = Normalize(name);
        MembershipMode = membershipMode;
        LegacyId = legacyId;
    }

    public Guid CommunityId { get; private set; }

    public string Name { get; private set; }

    // Upper-invariant copy of Name; unique per community.
    public string NormalizedName { get; private set; }

    public GroupMembershipMode MembershipMode { get; private set; }

    // The group's id in the old iPath, for the import (P1b); unique.
    public int? LegacyId { get; private set; }

    // A short plain-text description (one or two lines) shown in the group's block; null when there is none.
    public string? Description => Settings.Description;

    // Every writer of the settings json increments Version: EF writes the whole column, so a save from a stale read must fail (W1 review B1).
    // Description and the blind setting live in ONE json column; later group settings join them without a migration.
    public GroupSettingsData Settings { get; private set; } = new();

    // Optimistic concurrency for what depends on the blind setting: switching a case on and setting Never both touch it, so
    // of two that overlap one fails (409 Conflict.Concurrency) instead of leaving a Never group with a blind case.
    public int Version { get; private set; }

    // When someone last set the blind opinions setting by hand; null while it is the import's starting value. The import
    // recomputes the setting only while this is null (a description edit does not stop it).
    public DateTimeOffset? BlindOpinionsSetOn { get; private set; }

    // "Blind opinions" in this group's cases (D1 consensus; the case's own flag decides). Never: the switch is not offered
    // (no case has it on). Optional: offered, new cases start off. Default: offered, new cases start on. Changes no existing
    // case. The group's moderators, the home community's admins and system admins set it (Permission.EditGroupSettings).
    public BlindOpinionsMode BlindOpinions => Settings.BlindOpinions;

    // W1: the text "Insert the group's template" puts into a new case's free text; plain text, null when the group has none.
    public string? CaseTemplate => Settings.CaseTemplate;

    // W2: the case-type chips of the wizard, in the order set; empty when the group has none.
    public IReadOnlyList<string> CaseTypes => Settings.CaseTypes ?? [];

    // Whether cases of this group may hold folders: null takes the home community's setting (FoldersAllowedWith).
    public bool? FoldersAllowed { get; private set; }

    // The last time the legacy import wrote this row. A later ModifiedOn means someone changed it here since; a
    // re-import then keeps it.
    public DateTimeOffset? ImportedOn { get; private set; }

    public bool ChangedSinceImport => ImportedOn is { } imported && ModifiedOn > imported;

    public static Result<Group, Error> Create(
        Guid id,
        Guid communityId,
        string? name,
        GroupMembershipMode membershipMode,
        int? legacyId,
        DateTimeOffset occurredOn)
    {
        var valid = ValidName(name);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        if (!Enum.IsDefined(membershipMode))
        {
            return GroupErrors.UnknownMode;
        }

        var group = new Group(id, communityId, valid.Value, membershipMode, legacyId);
        group.Raise(new GroupCreated(id, communityId, group.Name, membershipMode, occurredOn));
        return group;
    }

    // A legacy group, always Own (decision P1 §1). Audited like any new group.
    public static Result<Group, Error> Import(Guid id, Guid communityId, string? name, int legacyId, DateTimeOffset now)
    {
        var created = Create(id, communityId, name, GroupMembershipMode.Own, legacyId, now);
        if (created.IsSuccess)
        {
            created.Value.ImportedOn = now;
        }

        return created;
    }

    // The import's update of the name; the caller has checked ChangedSinceImport and the name's uniqueness.
    public Result<Unit, Error> Reimport(string? name, DateTimeOffset now)
    {
        var valid = ValidName(name);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        if (valid.Value != Name)
        {
            Name = valid.Value;
            NormalizedName = Normalize(Name);
            ImportedOn = now;
            Version++;
        }

        return Unit.Value;
    }

    // The caller has checked the name's uniqueness within the community.
    public Result<Unit, Error> Rename(string? name, DateTimeOffset occurredOn)
    {
        var valid = ValidName(name);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        if (valid.Value != Name)
        {
            Raise(new GroupRenamed(Id, Name, valid.Value, occurredOn));
            Name = valid.Value;
            NormalizedName = Normalize(Name);
            Version++;
        }

        return Unit.Value;
    }

    // The values as they will be stored, or why they cannot be (the settings request checks all of them before it changes any).
    public static Result<string?, Error> ValidDescription(string? description)
    {
        var cleaned = CleanDescription(description);
        return cleaned?.Length > DescriptionMaxLength ? GroupErrors.DescriptionLength : cleaned;
    }

    public static Result<string?, Error> ValidCaseTemplate(string? text)
    {
        var cleaned = CleanDescription(text);
        return cleaned?.Length > CaseTemplateMaxLength ? GroupErrors.CaseTemplateLength : cleaned;
    }

    // Plain text values, cleaned as display text; blanks dropped, the order kept. Empty clears the list.
    public static Result<IReadOnlyList<string>, Error> ValidCaseTypes(IReadOnlyList<string?>? values)
    {
        var cleaned = new List<string>();
        foreach (var value in values ?? [])
        {
            var text = DisplayText.Clean(value);
            if (text is null || text.Length > Cases.Case.CaseTypeMaxLength)
            {
                return GroupErrors.CaseTypeInvalid;
            }

            if (text.Length == 0)
            {
                continue;
            }

            if (cleaned.Any(c => string.Equals(c, text, StringComparison.OrdinalIgnoreCase)))
            {
                return GroupErrors.CaseTypeInvalid;
            }

            cleaned.Add(text);
        }

        return cleaned.Count > MaxCaseTypes ? GroupErrors.TooManyCaseTypes : cleaned;
    }

    // Blank clears it. Moderators, home-community admins and system admins set it.
    public Result<Unit, Error> SetDescription(string? description, DateTimeOffset occurredOn)
    {
        var valid = ValidDescription(description);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var cleaned = valid.Value;
        if (cleaned != Description)
        {
            Raise(new GroupDescriptionChanged(Id, occurredOn));
            Settings = Settings with { Description = cleaned };
            Version++;
        }

        return Unit.Value;
    }

    // Blank clears it. Plain text, never rendered as HTML.
    public Result<Unit, Error> SetCaseTemplate(string? text, DateTimeOffset occurredOn)
    {
        var valid = ValidCaseTemplate(text);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var cleaned = valid.Value;
        if (cleaned != CaseTemplate)
        {
            Raise(new GroupCaseTemplateChanged(Id, occurredOn));
            Settings = Settings with { CaseTemplate = cleaned };
            Version++;
        }

        return Unit.Value;
    }

    public Result<Unit, Error> SetCaseTypes(IReadOnlyList<string?>? values, DateTimeOffset occurredOn)
    {
        var valid = ValidCaseTypes(values);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var cleaned = valid.Value;
        if (!cleaned.SequenceEqual(CaseTypes, StringComparer.Ordinal))
        {
            Raise(new GroupCaseTypesChanged(Id, cleaned.Count, occurredOn));
            Settings = Settings with { CaseTypes = [.. cleaned] };
            Version++;
        }

        return Unit.Value;
    }

    // K3 (WIZ4: every group): a group with a list takes a case type from that list only (or none).
    public bool AcceptsCaseType(string? caseType) =>
        caseType is null || CaseTypes.Count == 0 || CaseTypes.Contains(caseType, StringComparer.Ordinal);

    public Result<Unit, Error> SetBlindOpinions(BlindOpinionsMode mode, DateTimeOffset occurredOn)
    {
        if (!Enum.IsDefined(mode))
        {
            return GroupErrors.UnknownBlindMode;
        }

        if (mode != BlindOpinions)
        {
            Raise(new GroupBlindOpinionsChanged(Id, BlindOpinions, mode, occurredOn));
            Settings = Settings with { BlindOpinions = mode };
            Version++;
        }

        BlindOpinionsSetOn = occurredOn;

        return Unit.Value;
    }

    // K1a: the group's own value of "type is active"; null inherits the community. Moderators, home-community admins and system
    // admins set it (Permission.EditGroupSettings). The caller has checked IsConfigurable.
    public bool? CommentTypeActive(CommentType type) => Settings.ActiveOf(type);

    // K1c: the group's own toggle "the morphology field is on" per type; null inherits the community.
    public bool? CommentTypeMorphology(CommentType type) => Settings.MorphologyOf(type);

    public Result<Unit, Error> SetCommentTypeMorphology(CommentType type, bool? on, DateTimeOffset occurredOn)
    {
        if (!CommentTypeSettings.IsConfigurable(type))
        {
            return CaseErrors.CommentUnknownType;
        }

        if (on != CommentTypeMorphology(type))
        {
            Raise(new GroupMorphologyChanged(Id, type, on, occurredOn));
            Settings = Settings.WithMorphology(type, on);
            Version++;
        }

        return Unit.Value;
    }

    // K1c: the group's own value set id of a kind; null inherits the community's. The caller has checked that the catalog holds it.
    public string? ValueSetOf(ValueSetKind kind) => kind == ValueSetKind.Morphology ? Settings.MorphologyValueSet : Settings.TopographyValueSet;

    public void SetValueSet(ValueSetKind kind, string? id, DateTimeOffset occurredOn)
    {
        if (id == ValueSetOf(kind))
        {
            return;
        }

        Raise(new GroupValueSetChanged(Id, kind, id, occurredOn));
        Settings = kind == ValueSetKind.Morphology ? Settings with { MorphologyValueSet = id } : Settings with { TopographyValueSet = id };
        Version++;
    }

    public Result<Unit, Error> SetCommentTypeActive(CommentType type, bool? active, DateTimeOffset occurredOn)
    {
        if (!CommentTypeSettings.IsConfigurable(type))
        {
            return CaseErrors.CommentUnknownType;
        }

        if (active != CommentTypeActive(type))
        {
            Raise(new GroupCommentTypeChanged(Id, type, active, occurredOn));
            Settings = Settings.WithActive(type, active);
            Version++;
        }

        return Unit.Value;
    }

    // TASK1a: the group's own values (null inherits the community, then the default). The caller has checked the values (TaskSettings.Check).
    public AssignmentStrategy? TaskStrategy => Settings.TaskStrategy;

    public int? TaskTimeoutHours => Settings.TaskTimeoutHours;

    public int? TaskMaxAttempts => Settings.TaskMaxAttempts;

    public void SetTaskSettings(AssignmentStrategy? strategy, int? timeoutHours, int? maxAttempts, DateTimeOffset occurredOn)
    {
        if (strategy == TaskStrategy && timeoutHours == TaskTimeoutHours && maxAttempts == TaskMaxAttempts)
        {
            return;
        }

        Raise(new GroupTaskSettingsChanged(Id, strategy, timeoutHours, maxAttempts, occurredOn));
        Settings = Settings with { TaskStrategy = strategy, TaskTimeoutHours = timeoutHours, TaskMaxAttempts = maxAttempts };
        Version++;
    }

    // WSI1: null returns the group to its community's value. The caller has checked who may set it (a moderator may only clear it or switch it off).
    public bool? SlideScanUpload => Settings.SlideScanUpload;

    public void SetSlideScanUpload(bool? value, DateTimeOffset occurredOn)
    {
        if (value == SlideScanUpload)
        {
            return;
        }

        Raise(new GroupSlideScanChanged(Id, SlideScanUpload, value, occurredOn));
        Settings = Settings with { SlideScanUpload = value };
        Version++;
    }

    // CFIELD1: the group's own "show case type" / "show subtitle"; null returns the group to its community's value.
    public bool? ShowCaseType => Settings.ShowCaseType;

    public bool? ShowSubtitle => Settings.ShowSubtitle;

    public void SetShowCaseType(bool? value, DateTimeOffset occurredOn)
    {
        if (value == ShowCaseType)
        {
            return;
        }

        Raise(new GroupCaseFieldChanged(Id, nameof(ShowCaseType), ShowCaseType, value, occurredOn));
        Settings = Settings with { ShowCaseType = value };
        Version++;
    }

    public void SetShowSubtitle(bool? value, DateTimeOffset occurredOn)
    {
        if (value == ShowSubtitle)
        {
            return;
        }

        Raise(new GroupCaseFieldChanged(Id, nameof(ShowSubtitle), ShowSubtitle, value, occurredOn));
        Settings = Settings with { ShowSubtitle = value };
        Version++;
    }

    // AI1a: case assist is on only where a system admin switched it on for the group; the model is a configured provider's name (null: the system's choice).
    public bool CaseAssist => Settings.CaseAssist;

    public string? CaseAssistModel => Settings.CaseAssistModel;

    // The caller has checked the model name against the configured providers and that the actor is a system admin.
    public void SetCaseAssist(bool on, string? model, DateTimeOffset occurredOn)
    {
        if (on == CaseAssist && model == CaseAssistModel)
        {
            return;
        }

        Raise(new GroupCaseAssistChanged(Id, on, model, occurredOn));
        Settings = Settings with { CaseAssist = on, CaseAssistModel = model };
        Version++;
    }

    // The caller has replaced the group's link rows of one usage (QuestionnaireLinks.Check); the owner's Version moves so a stale
    // writer of the same settings fails.
    public void RecordQuestionnaireLinks(QuestionnaireUsage usage, IReadOnlyList<Guid> questionnaireIds, DateTimeOffset occurredOn)
    {
        Raise(new GroupQuestionnaireLinksChanged(Id, usage, questionnaireIds, occurredOn));
        Version++;
    }

    // A case is being switched on or created on: of two such changes and a change to Never, one fails.
    public void Touch() => Version++;

    // Control characters out (a line break stays), CRLF as LF, trimmed; blank is none.
    private static string? CleanDescription(string? text)
    {
        var kept = new string((text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Where(c => c == '\n' || !char.IsControl(c)).ToArray());
        var trimmed = kept.Trim().Normalize(NormalizationForm.FormC);
        return trimmed.Length == 0 ? null : trimmed;
    }

    public static BlindOpinionsMode ModeFromLegacyFlags(int flagged, int total) =>
        flagged * 2 > total ? BlindOpinionsMode.Default : flagged > 0 ? BlindOpinionsMode.Optional : BlindOpinionsMode.Never;

    // The import's value from the cases' legacy flags (ModeFromLegacyFlags), only while nobody set it by hand, and never
    // Never while a case of the group here still has blind opinions on (a Never group has no such case). Not audited per
    // group: the import records one entry per run.
    public BlindModeReimport ReimportBlindMode(BlindOpinionsMode mode, bool blindCaseExists, DateTimeOffset now)
    {
        if (BlindOpinionsSetOn is not null)
        {
            return BlindModeReimport.KeptSetByHand;
        }

        if (mode == BlindOpinions)
        {
            return BlindModeReimport.Unchanged;
        }

        if (mode == BlindOpinionsMode.Never && blindCaseExists)
        {
            return BlindModeReimport.KeptBlindCaseExists;
        }

        Settings = Settings with { BlindOpinions = mode };
        Version++;
        MarkImported(now);
        return BlindModeReimport.Updated;
    }

    // The import's description (I1: the legacy purpose), cleaned as SetDescription cleans it and cut to fit; no event. The
    // caller has checked ChangedSinceImport. True when it changed.
    public bool ReimportDescription(string? description, DateTimeOffset now)
    {
        var cleaned = CleanDescription(description);
        if (cleaned is { Length: > DescriptionMaxLength })
        {
            cleaned = TextLimit.Cut(cleaned, DescriptionMaxLength).TrimEnd();
        }

        if (cleaned == Description)
        {
            return false;
        }

        Settings = Settings with { Description = cleaned };
        Version++;
        MarkImported(now);
        return true;
    }

    // A group changed here since the last import stays marked as changed, so a later run still keeps its name.
    private void MarkImported(DateTimeOffset now)
    {
        if (ImportedOn is not null && !ChangedSinceImport)
        {
            ImportedOn = now;
        }
    }

    // Only the names of the modes, in any case; never a number.
    public static Result<BlindOpinionsMode, Error> ParseBlindMode(string? mode)
    {
        foreach (var candidate in Enum.GetValues<BlindOpinionsMode>())
        {
            if (string.Equals(candidate.ToString(), mode?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return GroupErrors.UnknownBlindMode;
    }

    // The import turns folders on for a group whose imported cases hold folders.
    public void AllowFolders(DateTimeOffset now)
    {
        if (FoldersAllowed == true)
        {
            return;
        }

        FoldersAllowed = true;
        ImportedOn = ImportedOn is null ? null : now;
    }

    // Null: take the community's setting again. No API yet.
    public void SetFoldersAllowed(bool? allowed) => FoldersAllowed = allowed;

    public bool FoldersAllowedWith(bool communityFoldersAllowed) => FoldersAllowed ?? communityFoldersAllowed;

    public static Result<string, Error> ValidName(string? name)
    {
        var trimmed = name?.Trim().Normalize(NormalizationForm.FormC);
        if (string.IsNullOrEmpty(trimmed))
        {
            return GroupErrors.NameRequired;
        }

        return trimmed.Length is < NameMinLength or > NameMaxLength ? GroupErrors.NameLength : trimmed;
    }

    // Only the names of the modes, in any case; never a number.
    public static Result<GroupMembershipMode, Error> ParseMode(string? mode)
    {
        foreach (var candidate in Enum.GetValues<GroupMembershipMode>())
        {
            if (string.Equals(candidate.ToString(), mode?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return GroupErrors.UnknownMode;
    }

    public static string Normalize(string name) => name.Trim().ToUpperInvariant();
}

// One user's row in a group: exactly one role. Who is a member is never read from here directly: the resolver applies the
// group's mode and the Banned rows. Consultant is an independent flag, never set on a Banned row.
public sealed class GroupMember : AuditableEntity
{
    public const int BanReasonMaxLength = 500;

    private GroupMember(Guid id, Guid groupId, Guid userId, GroupRole role, bool consultant, string? banReason, DateTimeOffset? importedOn) : base(id)
    {
        GroupId = groupId;
        UserId = userId;
        Role = role;
        Consultant = consultant;
        BanReason = banReason;
        ImportedOn = importedOn;
    }

    public Guid GroupId { get; private set; }

    public Guid UserId { get; private set; }

    public GroupRole Role { get; private set; }

    public bool Consultant { get; private set; }

    // Only while Banned.
    public string? BanReason { get; private set; }

    // Set for a row the legacy import wrote: its CreatedOn is the import's day, not when the person joined (the person card
    // shows no "member since" for it). Null for a row made here, also one made for a moderator without a member row.
    public DateTimeOffset? ImportedOn { get; private set; }

    // From the legacy import: one audit entry per run instead of one per row. Never Banned.
    public static GroupMember Import(Guid id, Guid groupId, Guid userId, GroupRole role, DateTimeOffset? importedOn) =>
        new(id, groupId, userId, role == GroupRole.Banned ? GroupRole.Member : role, false, null, importedOn);

    public static GroupMember Import(Guid id, Guid groupId, Guid userId, DateTimeOffset importedOn) => Import(id, groupId, userId, GroupRole.Member, importedOn);

    public static Result<GroupMember, Error> Create(
        Guid id,
        Guid groupId,
        Guid userId,
        GroupRole role,
        bool consultant,
        string? banReason,
        DateTimeOffset occurredOn)
    {
        var member = new GroupMember(id, groupId, userId, GroupRole.Member, false, null, null);
        var changed = member.Apply(role, consultant, banReason, occurredOn, created: true);
        return changed.IsFailure ? changed.Error : member;
    }

    public static GroupMember Add(Guid id, Guid groupId, Guid userId, DateTimeOffset occurredOn) =>
        Create(id, groupId, userId, GroupRole.Member, false, null, occurredOn).Value;

    // The one transition every write path uses. Banned needs a reason and clears Consultant (the caller passes false for it);
    // Consultant on a Banned row is refused.
    public Result<Unit, Error> Change(GroupRole role, bool consultant, string? banReason, DateTimeOffset occurredOn) =>
        Apply(role, consultant, banReason, occurredOn, created: false);

    // The import's mirror of the legacy role: no event, ImportedOn stays, Consultant is kept. A Banned row is never touched.
    public bool Mirror(GroupRole role)
    {
        if (Role == GroupRole.Banned || role == GroupRole.Banned || Role == role)
        {
            return false;
        }

        Role = role;
        return true;
    }

    // Records the removal; the caller deletes the row in the same unit of work.
    public void Remove(DateTimeOffset occurredOn)
    {
        Raise(new GroupMemberRemoved(GroupId, UserId, occurredOn));
        if (Role == GroupRole.Banned)
        {
            Raise(new GroupMemberUnbanned(GroupId, UserId, occurredOn));
        }
    }

    public static Result<string, Error> CleanBanReason(string? reason)
    {
        var kept = new string((reason ?? string.Empty)
            .Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)
            .ToArray());
        var cleaned = kept.Trim().Normalize(NormalizationForm.FormC);
        if (cleaned.Length == 0)
        {
            return GroupErrors.BanReasonRequired;
        }

        return cleaned.Length > BanReasonMaxLength ? GroupErrors.BanReasonLength : cleaned;
    }

    // What Apply would refuse, without changing anything: for callers that check a whole set before they change a row.
    public static Error? Check(GroupRole? current, GroupRole role, bool consultant, string? banReason)
    {
        if (!Enum.IsDefined(role))
        {
            return GroupErrors.UnknownRole;
        }

        if (role != GroupRole.Banned)
        {
            return null;
        }

        if (consultant && current is null or GroupRole.Banned)
        {
            return GroupErrors.ConsultantOnBanned;
        }

        var cleaned = CleanBanReason(banReason);
        return cleaned.IsFailure ? cleaned.Error : null;
    }

    private Result<Unit, Error> Apply(GroupRole role, bool consultant, string? banReason, DateTimeOffset occurredOn, bool created)
    {
        var old = Role;
        if (Check(created ? null : old, role, consultant, banReason) is { } refused)
        {
            return refused;
        }

        string? reason = null;
        if (role == GroupRole.Banned)
        {
            consultant = false;
            reason = CleanBanReason(banReason).Value;
        }

        if (!created && old == role && Consultant == consultant && BanReason == reason)
        {
            return Unit.Value;
        }

        if (created && role != GroupRole.Banned)
        {
            Raise(new GroupMemberAdded(GroupId, UserId, occurredOn));
        }

        var oldReason = BanReason;
        Role = role;
        BanReason = reason;
        if (!created && old == GroupRole.Banned && role == GroupRole.Banned && oldReason != reason)
        {
            Raise(new GroupMemberBanReasonChanged(GroupId, UserId, occurredOn));
        }

        if (Consultant != consultant)
        {
            Consultant = consultant;
            Raise(new GroupConsultantChanged(GroupId, UserId, consultant, occurredOn));
        }

        if (old != role || created)
        {
            if (role == GroupRole.Moderator)
            {
                Raise(new GroupModeratorAssigned(GroupId, UserId, occurredOn));
            }
            else if (old == GroupRole.Moderator && !created)
            {
                Raise(new GroupModeratorUnassigned(GroupId, UserId, occurredOn));
            }

            if (role == GroupRole.Banned)
            {
                Raise(new GroupMemberBanned(GroupId, UserId, occurredOn));
            }
            else if (old == GroupRole.Banned && !created)
            {
                Raise(new GroupMemberUnbanned(GroupId, UserId, occurredOn));
            }
        }

        return Unit.Value;
    }
}

// A community a group is linked to besides its home community (from the legacy import). No effect yet (P1a decision 6).
public sealed class GroupCommunityLink : AuditableEntity
{
    private GroupCommunityLink(Guid id, Guid groupId, Guid communityId) : base(id)
    {
        GroupId = groupId;
        CommunityId = communityId;
    }

    public Guid GroupId { get; private set; }

    public Guid CommunityId { get; private set; }

    public static GroupCommunityLink Link(Guid id, Guid groupId, Guid communityId) => new(id, groupId, communityId);
}

public enum BlindModeReimport
{
    Unchanged,
    Updated,
    KeptSetByHand,
    KeptBlindCaseExists,
}

public sealed record GroupSettingsData
{
    public string? Description { get; init; }

    public BlindOpinionsMode BlindOpinions { get; init; } = BlindOpinionsMode.Optional;

    public string? CaseTemplate { get; init; }

    // W2: null (missing in a row) means no case types; the re-import never touches them.
    // A row written before WIZ4 may still hold a "WizardKind" key: it is ignored on read and dropped on the next write.
    public string[]? CaseTypes { get; init; }

    // K1a: which case-level comment types are on; null = unset (a group inherits the community, the community the default).
    public bool? CommentActive { get; init; }

    public bool? FinalAssessmentActive { get; init; }

    public bool? FollowUpActive { get; init; }

    // K1c: the chosen value set ids (null = as the community) and whether a type has the morphology field (null = as the community).
    public string? MorphologyValueSet { get; init; }

    public string? TopographyValueSet { get; init; }

    public bool? CommentMorphologyOn { get; init; }

    public bool? FinalAssessmentMorphologyOn { get; init; }

    public bool? FollowUpMorphologyOn { get; init; }

    // TASK1a: the group's own task settings; null = as the community (then the default).
    public AssignmentStrategy? TaskStrategy { get; init; }

    public int? TaskTimeoutHours { get; init; }

    public int? TaskMaxAttempts { get; init; }

    // WSI1: the group's own Slide Scan upload switch; null = as the community (an absent property, every row stored before).
    public bool? SlideScanUpload { get; init; }

    // CFIELD1: the group's own switches; null = as the community (an absent property, every row stored before).
    public bool? ShowCaseType { get; init; }

    public bool? ShowSubtitle { get; init; }

    // AI1a: absent (a row stored before) = off; a null model takes the system's choice.
    public bool CaseAssist { get; init; }

    public string? CaseAssistModel { get; init; }

    public bool? MorphologyOf(CommentType type) => type switch
    {
        CommentType.Comment => CommentMorphologyOn,
        CommentType.FinalAssessment => FinalAssessmentMorphologyOn,
        CommentType.FollowUp => FollowUpMorphologyOn,
        _ => null,
    };

    public GroupSettingsData WithMorphology(CommentType type, bool? on) => type switch
    {
        CommentType.Comment => this with { CommentMorphologyOn = on },
        CommentType.FinalAssessment => this with { FinalAssessmentMorphologyOn = on },
        _ => this with { FollowUpMorphologyOn = on },
    };

    public bool? ActiveOf(CommentType type) => type switch
    {
        CommentType.Comment => CommentActive,
        CommentType.FinalAssessment => FinalAssessmentActive,
        CommentType.FollowUp => FollowUpActive,
        _ => null,
    };

    public GroupSettingsData WithActive(CommentType type, bool? active) => type switch
    {
        CommentType.Comment => this with { CommentActive = active },
        CommentType.FinalAssessment => this with { FinalAssessmentActive = active },
        _ => this with { FollowUpActive = active },
    };
}
