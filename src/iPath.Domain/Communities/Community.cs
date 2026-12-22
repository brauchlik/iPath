using iPath.Domain.Notifications;
using iPath.Domain.Questionnaires;
using iPath.Domain.TaskAssignments;
using System.Text;
using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Domain.Communities;

// What a create or an edit sets. Slug: the community's address in URLs (/c/{slug}); stored lower-case, so it is unique
// in every spelling. PortalText: Markdown, stored as typed; the UI renders it.
public sealed record CommunityValues(
    string? Name,
    string? Description,
    string? Slug,
    string? PortalText,
    bool AcceptsRegistrations,
    string? ApplicationAlertAddress = null);

// One changed field of an edit. The audit mapping decides which values it records.
public sealed record CommunityFieldChange(string Field, string? Old, string? New);

public sealed class Community : AuditableEntity
{
    public const int NameMinLength = 3;
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 2000;
    public const int SlugMinLength = 3;
    public const int SlugMaxLength = 50;
    public const int PortalTextMaxLength = 20_000;
    public const int ApplicationAlertAddressMaxLength = 200;

    private Community(Guid id, string name, string slug)
        : base(id)
    {
        Name = name;
        NormalizedName = Normalize(name);
        Slug = slug;
    }

    public string Name { get; private set; }

    // Persisted upper-invariant copy of Name; its unique index enforces case-insensitive uniqueness on every provider.
    public string NormalizedName { get; private set; }

    public string? Description
    {
        get => Settings.Description;
        private set => Settings = Settings with { Description = value };
    }

    public string Slug { get; private set; }

    public string? PortalText
    {
        get => Settings.PortalText;
        private set => Settings = Settings with { PortalText = value };
    }

    public bool AcceptsRegistrations
    {
        get => Settings.AcceptsRegistrations;
        private set => Settings = Settings with { AcceptsRegistrations = value };
    }

    // REG1: one optional contact address that gets the "new application" notice (the link to the Applications tab, nothing about the person)
    // instead of the community's admins. None: the admins do. Format checked only; never written to the audit trail (see DomainEventMappings).
    public string? ApplicationAlertAddress
    {
        get => Settings.ApplicationAlertAddress;
        private set => Settings = Settings with { ApplicationAlertAddress = value };
    }

    // Whether cases in this community's groups may hold folders; a group may override it. No API yet.
    public bool FoldersAllowed => Settings.FoldersAllowed;

    // D1: how long authors may edit their own comments here; null: the system default (Comments:GraceTime). Set by the
    // system admin, like the storage profile.
    public int? CommentGraceMinutes { get; private set; }

    public CommunitySettingsData Settings { get; private set; } = new();

    public Guid? GeneralFormQuestionnaireId => Settings.GeneralFormQuestionnaireId;

    // Concurrency token for the settings json: EF writes the whole column, so every writer of it increments this and a stale save fails.
    public int Version { get; private set; }

    // The community's id in the old iPath (the import); unique.
    public int? LegacyId { get; private set; }

    // The last time the legacy import wrote this row. A later ModifiedOn means someone changed it here since; a
    // re-import then keeps it.
    public DateTimeOffset? ImportedOn { get; private set; }

    public bool ChangedSinceImport => ImportedOn is { } imported && ModifiedOn > imported;

    public static Result<Community, Error> Create(Guid id, CommunityValues values, DateTimeOffset occurredOn)
    {
        var valid = Validate(values);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var v = valid.Value;
        var community = new Community(id, v.Name!, v.Slug!)
        {
            Description = v.Description,
            PortalText = v.PortalText,
            AcceptsRegistrations = v.AcceptsRegistrations,
            ApplicationAlertAddress = v.ApplicationAlertAddress,
        };
        community.Raise(new CommunityCreated(community.Id, community.Name, community.Slug, occurredOn));
        return community;
    }

    // A legacy community, created by the import with registrations closed. Audited like any new community.
    public static Result<Community, Error> Import(Guid id, CommunityValues values, int legacyId, DateTimeOffset occurredOn)
    {
        var created = Create(id, values with { AcceptsRegistrations = false }, occurredOn);
        if (created.IsSuccess)
        {
            created.Value.LegacyId = legacyId;
            created.Value.ImportedOn = occurredOn;
        }

        return created;
    }

    public void SetFoldersAllowed(bool allowed)
    {
        Settings = Settings with { FoldersAllowed = allowed };
        Version++;
    }

    // The caller has checked that the questionnaire exists, is active and is a CaseDescription form.
    public void SetGeneralForm(Guid? questionnaireId, DateTimeOffset occurredOn)
    {
        if (questionnaireId == GeneralFormQuestionnaireId)
        {
            return;
        }

        Raise(new CommunityGeneralFormChanged(Id, GeneralFormQuestionnaireId, questionnaireId, occurredOn));
        Settings = Settings with { GeneralFormQuestionnaireId = questionnaireId };
        Version++;
    }

    // The caller has replaced the community's link rows of one usage (QuestionnaireLinks.Check); the owner's Version moves so a stale
    // writer of the same settings fails.
    public void RecordQuestionnaireLinks(QuestionnaireUsage usage, IReadOnlyList<Guid> questionnaireIds, DateTimeOffset occurredOn)
    {
        Raise(new CommunityQuestionnaireLinksChanged(Id, usage, questionnaireIds, occurredOn));
        Version++;
    }

    public void RecordQuestionnaireText(Guid questionnaireId, CommunityTextOverride text, DateTimeOffset occurredOn)
    {
        Raise(new CommunityQuestionnaireTextChanged(Id, questionnaireId, text.TextMode, (text.Templates ?? []).Select(t => t.Language).ToList(), occurredOn));
        Version++;
    }

    public bool? CommentTypeActive(CommentType type) => Settings.ActiveOf(type);

    // K1a: null returns the community to the default (Comment on, the other two off). The caller has checked IsConfigurable.
    // K1c: the community's own toggle "the morphology field is on" per type; null inherits (the default: off).
    public bool? CommentTypeMorphology(CommentType type) => Settings.MorphologyOf(type);

    public Result<Unit, Error> SetCommentTypeMorphology(CommentType type, bool? on, DateTimeOffset occurredOn)
    {
        if (!CommentTypeSettings.IsConfigurable(type))
        {
            return CaseErrors.CommentUnknownType;
        }

        if (on != CommentTypeMorphology(type))
        {
            Raise(new CommunityMorphologyChanged(Id, type, on, occurredOn));
            Settings = Settings.WithMorphology(type, on);
            Version++;
        }

        return Unit.Value;
    }

    // K1c: the community's chosen value set id of a kind; null = the system default. The caller has checked that the catalog holds it.
    public string? ValueSetOf(ValueSetKind kind) => kind == ValueSetKind.Morphology ? Settings.MorphologyValueSet : Settings.TopographyValueSet;

    public void SetValueSet(ValueSetKind kind, string? id, DateTimeOffset occurredOn)
    {
        if (id == ValueSetOf(kind))
        {
            return;
        }

        Raise(new CommunityValueSetChanged(Id, kind, id, occurredOn));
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
            Raise(new CommunityCommentTypeChanged(Id, type, active, occurredOn));
            Settings = Settings.WithActive(type, active);
            Version++;
        }

        return Unit.Value;
    }

    // TASK1a: null returns a value to the default. The caller has checked the values (TaskSettings.Check).
    public AssignmentStrategy? TaskStrategy => Settings.TaskStrategy;

    public int? TaskTimeoutHours => Settings.TaskTimeoutHours;

    public int? TaskMaxAttempts => Settings.TaskMaxAttempts;

    public void SetTaskSettings(AssignmentStrategy? strategy, int? timeoutHours, int? maxAttempts, DateTimeOffset occurredOn)
    {
        if (strategy == TaskStrategy && timeoutHours == TaskTimeoutHours && maxAttempts == TaskMaxAttempts)
        {
            return;
        }

        Raise(new CommunityTaskSettingsChanged(Id, strategy, timeoutHours, maxAttempts, occurredOn));
        Settings = Settings with { TaskStrategy = strategy, TaskTimeoutHours = timeoutHours, TaskMaxAttempts = maxAttempts };
        Version++;
    }

    public const int CommentGraceMaxMinutes = 7 * 24 * 60;

    public Result<Unit, Error> SetCommentGraceMinutes(int? minutes, DateTimeOffset occurredOn)
    {
        if (minutes is < 0 or > CommentGraceMaxMinutes)
        {
            return CommunityErrors.InvalidCommentGrace;
        }

        if (minutes == CommentGraceMinutes)
        {
            return Unit.Value;
        }

        Raise(new CommunityEdited(
            Id,
            [new CommunityFieldChange(nameof(CommentGraceMinutes), CommentGraceMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture), minutes?.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            occurredOn));
        CommentGraceMinutes = minutes;
        Version++;
        return Unit.Value;
    }

    // WSI1: Slide Scan upload; default off, a new community starts off. The caller has checked who may switch it.
    public bool SlideScanUpload => Settings.SlideScanUpload;

    public void SetSlideScanUpload(bool on, DateTimeOffset occurredOn)
    {
        if (on == SlideScanUpload)
        {
            return;
        }

        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(SlideScanUpload), SlideScanUpload ? "On" : "Off", on ? "On" : "Off")], occurredOn));
        Settings = Settings with { SlideScanUpload = on };
        Version++;
    }

    // CFIELD1: whether the case wizard and case edit offer a case type and a subtitle; default ON (an absent property reads as on). A group may override each (null = as the community).
    public bool ShowCaseType => Settings.ShowCaseType ?? true;

    public bool ShowSubtitle => Settings.ShowSubtitle ?? true;

    public void SetShowCaseType(bool on, DateTimeOffset occurredOn)
    {
        if (on == ShowCaseType)
        {
            return;
        }

        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(ShowCaseType), ShowCaseType ? "On" : "Off", on ? "On" : "Off")], occurredOn));
        Settings = Settings with { ShowCaseType = on };
        Version++;
    }

    public void SetShowSubtitle(bool on, DateTimeOffset occurredOn)
    {
        if (on == ShowSubtitle)
        {
            return;
        }

        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(ShowSubtitle), ShowSubtitle ? "On" : "Off", on ? "On" : "Off")], occurredOn));
        Settings = Settings with { ShowSubtitle = on };
        Version++;
    }

    // NOTIF2: whether the new-case mail's subject names the body site and the case type; default ON (an absent property reads as on), OFF gives "New case in <group>".
    public bool CaseDetailsInMailSubject => Settings.CaseDetailsInMailSubject ?? true;

    public void SetCaseDetailsInMailSubject(bool on, DateTimeOffset occurredOn)
    {
        if (on == CaseDetailsInMailSubject)
        {
            return;
        }

        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(CaseDetailsInMailSubject), CaseDetailsInMailSubject ? "On" : "Off", on ? "On" : "Off")], occurredOn));
        Settings = Settings with { CaseDetailsInMailSubject = on };
        Version++;
    }

    // NOTIF4: whether the new-case mail's subject names the case title (the title is cut first when the subject gets long). The default is MailContentDefaults.
    public bool CaseTitleInMailSubject => Settings.CaseTitleInMailSubject ?? MailContentDefaults.CommunityCaseTitleInSubject;

    public void SetCaseTitleInMailSubject(bool on, DateTimeOffset occurredOn)
    {
        if (on == CaseTitleInMailSubject)
        {
            return;
        }

        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(CaseTitleInMailSubject), CaseTitleInMailSubject ? "On" : "Off", on ? "On" : "Off")], occurredOn));
        Settings = Settings with { CaseTitleInMailSubject = on };
        Version++;
    }

    // SUMTPL1: community overrides of the summary/title templates; null = the system default (or old title switch fallback).
    public string? SummaryTemplate => Settings.SummaryTemplate;

    public string? TitleTemplate => Settings.TitleTemplate;

    public void SetSummaryTemplate(string? template, DateTimeOffset occurredOn)
    {
        var value = string.IsNullOrWhiteSpace(template) ? null : template.Trim();
        if (value == Settings.SummaryTemplate) return;
        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(SummaryTemplate), Settings.SummaryTemplate, value)], occurredOn));
        Settings = Settings with { SummaryTemplate = value };
        Version++;
    }

    public void SetTitleTemplate(string? template, DateTimeOffset occurredOn)
    {
        var value = string.IsNullOrWhiteSpace(template) ? null : template.Trim();
        if (value == Settings.TitleTemplate) return;
        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(TitleTemplate), Settings.TitleTemplate, value)], occurredOn));
        Settings = Settings with { TitleTemplate = value };
        Version++;
    }

    // NOTIF4: whether the new-case mail may carry the case description (for the people who want it, see MailContentDefaults); off: a link-only mail.
    public bool CaseContentInMails => Settings.CaseContentInMails ?? MailContentDefaults.CommunityCaseContentInMails;

    public void SetCaseContentInMails(bool on, DateTimeOffset occurredOn)
    {
        if (on == CaseContentInMails)
        {
            return;
        }

        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(CaseContentInMails), CaseContentInMails ? "On" : "Off", on ? "On" : "Off")], occurredOn));
        Settings = Settings with { CaseContentInMails = on };
        Version++;
    }

    public string? StorageProfile => Settings.StorageProfile;

    // The caller has checked that the id is a configured storage profile; null: the server default. New uploads only, files stay.
    public void SetStorageProfile(string? profileId, DateTimeOffset occurredOn)
    {
        if (profileId == StorageProfile)
        {
            return;
        }

        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(StorageProfile), StorageProfile, profileId)], occurredOn));
        Settings = Settings with { StorageProfile = profileId };
        Version++;
    }

    // The import's rename of a community it wrote earlier; the caller has checked ChangedSinceImport and that the name is
    // valid and free. Audited like an edit. False: the name was the same.
    public bool Reimport(string name, DateTimeOffset now)
    {
        if (string.Equals(Name, name, StringComparison.Ordinal))
        {
            return false;
        }

        Raise(new CommunityEdited(Id, [new CommunityFieldChange(nameof(Name), Name, name)], now));
        Name = name;
        NormalizedName = Normalize(name);
        ImportedOn = now;
        Version++;
        return true;
    }

    // The values as they will be stored (trimmed, NFC, slug lower-case), or why they cannot be; the handler checks
    // uniqueness on these before anything changes.
    public static Result<CommunityValues, Error> Validate(CommunityValues values)
    {
        var name = values.Name?.Trim().Normalize(NormalizationForm.FormC);
        if (string.IsNullOrEmpty(name))
        {
            return CommunityErrors.NameRequired;
        }

        if (name.Length is < NameMinLength or > NameMaxLength)
        {
            return CommunityErrors.NameLength;
        }

        var description = Clean(values.Description);
        if (description?.Length > DescriptionMaxLength)
        {
            return CommunityErrors.DescriptionLength;
        }

        var slug = NormalizeSlug(values.Slug);
        if (!IsValidSlug(slug))
        {
            return CommunityErrors.InvalidSlug;
        }

        var portalText = Clean(values.PortalText);
        if (portalText?.Length > PortalTextMaxLength)
        {
            return CommunityErrors.PortalTextLength;
        }

        var alertAddress = Clean(values.ApplicationAlertAddress);
        if (alertAddress is not null && (alertAddress.Length > ApplicationAlertAddressMaxLength || !EmailAddress.IsValid(alertAddress)))
        {
            return CommunityErrors.ApplicationAlertAddress;
        }

        return new CommunityValues(name, description, slug, portalText, values.AcceptsRegistrations, alertAddress);
    }

    // Takes validated values (Validate). Raises one event listing the fields that changed; nothing if none did.
    public void Edit(CommunityValues values, DateTimeOffset occurredOn)
    {
        var changes = new List<CommunityFieldChange>();
        Track(changes, nameof(Name), Name, values.Name);
        Track(changes, nameof(Slug), Slug, values.Slug);
        Track(changes, nameof(Description), Description, values.Description);
        Track(changes, nameof(PortalText), PortalText, values.PortalText);
        Track(changes, nameof(AcceptsRegistrations), AcceptsRegistrations.ToString(), values.AcceptsRegistrations.ToString());
        Track(changes, nameof(ApplicationAlertAddress), ApplicationAlertAddress, values.ApplicationAlertAddress);
        if (changes.Count == 0)
        {
            return;
        }

        Name = values.Name!;
        NormalizedName = Normalize(Name);
        Slug = values.Slug!;
        Description = values.Description;
        PortalText = values.PortalText;
        AcceptsRegistrations = values.AcceptsRegistrations;
        ApplicationAlertAddress = values.ApplicationAlertAddress;
        Version++;
        Raise(new CommunityEdited(Id, changes, occurredOn));
    }

    // Records that an admin of this community looked up an address no account has; nothing about the community changes.
    public void MemberLookupFailed(string addressHash, DateTimeOffset occurredOn) =>
        Raise(new MemberLookupFailed(Id, addressHash, occurredOn));

    public static string Normalize(string name) => name.Trim().ToUpperInvariant();

    // Slugs are compared and stored lower-case; anything that is not [a-z0-9-] after that is not a slug.
    public static string NormalizeSlug(string? slug) => slug?.Trim().ToLowerInvariant() ?? string.Empty;

    private static bool IsValidSlug(string slug) =>
        slug.Length is >= SlugMinLength and <= SlugMaxLength
        && slug.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
        && slug[0] != '-'
        && slug[^1] != '-'
        && !slug.Contains("--", StringComparison.Ordinal);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void Track(List<CommunityFieldChange> changes, string field, string? old, string? @new)
    {
        if (!string.Equals(old, @new, StringComparison.Ordinal))
        {
            changes.Add(new CommunityFieldChange(field, old, @new));
        }
    }
}

// One json column, like the group's: later community settings join it without a migration. A writer replaces one field with
// `with`, never the whole value, so the legacy structure re-import (which never touches it) and every other setter keep the rest.
public sealed record CommunitySettingsData
{
    public string? Description { get; init; }

    public string? PortalText { get; init; }

    public bool AcceptsRegistrations { get; init; }

    // REG1. Absent = none.
    public string? ApplicationAlertAddress { get; init; }

    public bool FoldersAllowed { get; init; }

    // The community's General form (mockup 17): a questionnaire of usage CaseDescription, inherited by the community's groups.
    public Guid? GeneralFormQuestionnaireId { get; init; }

    // K1a: which case-level comment types are on; null = unset (a group inherits the community, the community the default).
    public bool? CommentActive { get; init; }

    public bool? FinalAssessmentActive { get; init; }

    public bool? FollowUpActive { get; init; }

    // S1: the id of a configured storage profile that takes this community's new files; null: the server default.
    public string? StorageProfile { get; init; }

    // K1c: the chosen value set ids (null = the system default) and whether a type has the morphology field (null = unset).
    public string? MorphologyValueSet { get; init; }

    public string? TopographyValueSet { get; init; }

    public bool? CommentMorphologyOn { get; init; }

    public bool? FinalAssessmentMorphologyOn { get; init; }

    public bool? FollowUpMorphologyOn { get; init; }

    // TASK1a: the community's task settings, which its groups inherit unless they set their own; null = the default.
    public AssignmentStrategy? TaskStrategy { get; init; }

    public int? TaskTimeoutHours { get; init; }

    public int? TaskMaxAttempts { get; init; }

    public bool? MorphologyOf(CommentType type) => type switch
    {
        CommentType.Comment => CommentMorphologyOn,
        CommentType.FinalAssessment => FinalAssessmentMorphologyOn,
        CommentType.FollowUp => FollowUpMorphologyOn,
        _ => null,
    };

    public CommunitySettingsData WithMorphology(CommentType type, bool? on) => type switch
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

    // WSI1: whether Slide Scan files (kind Wsi) may be uploaded into the community's groups; a group may override it. An absent property (every row stored before) reads as off.
    public bool SlideScanUpload { get; init; }

    // CFIELD1: null (absent, every row stored before) and true: the wizard and case edit show the case type (the subtitle); false: they do not. Saved values stay and stay visible in the case view.
    public bool? ShowCaseType { get; init; }

    public bool? ShowSubtitle { get; init; }

    // NOTIF2: null (absent, every row stored before) and true: the new-case mail's subject names body site and case type; false: it does not.
    public bool? CaseDetailsInMailSubject { get; init; }

    // NOTIF4: null (absent, every row stored before) reads as MailContentDefaults; true or false is the community's choice.
    public bool? CaseTitleInMailSubject { get; init; }

    public bool? CaseContentInMails { get; init; }

    // SUMTPL1: null/blank = no override (system default).
    public string? SummaryTemplate { get; init; }

    public string? TitleTemplate { get; init; }

    public CommunitySettingsData WithActive(CommentType type, bool? active) => type switch
    {
        CommentType.Comment => this with { CommentActive = active },
        CommentType.FinalAssessment => this with { FinalAssessmentActive = active },
        _ => this with { FollowUpActive = active },
    };
}
