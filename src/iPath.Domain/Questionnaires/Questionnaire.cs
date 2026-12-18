using System.Linq.Expressions;
using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Domain.Questionnaires;

public enum QuestionnaireUsage
{
    CaseDescription,
    Annotation,
    FollowUp,
    FinalAssessment,
}

// How the answers become the readable text (mockup 16, the maintainer 6 Nov): "question: answer" lines, or the template of the reader's
// language (the answer list when there is none), or (QPREV1) the short summary, one line per section. Stored as a string
// (HasConversion<string>), so adding a value needs no migration. The UI turns the text; the server only keeps the choice.
public enum QuestionnaireTextMode
{
    AnswerList,
    Template,
    Summary,
}

// Plain text with {linkId} placeholders, never HTML; one per UI language.
public sealed record QuestionnaireTextTemplate
{
    public required string Language { get; init; }

    public required string Text { get; init; }
}

public enum QuestionnaireVersionStatus
{
    Active,
    Retired,
}

public sealed record QuestionnaireSettingsData
{
    // ICD-O topography codes; empty means every body site.
    public string[] BodySites { get; init; } = [];

    public QuestionnaireTextMode TextMode { get; init; } = QuestionnaireTextMode.Summary;

    public List<QuestionnaireTextTemplate> Templates { get; init; } = [];

    // W2: the order in the Forms wizard ("first in admin order"), ascending; null (a row saved before W2) is 0.
    public int? SortOrder { get; init; }
}

public sealed record QuestionnaireTemplateInput(string? Language, string? Text);

public sealed record NewQuestionnaire(Questionnaire Questionnaire, QuestionnaireVersion Version);

// One row per FHIR id. Its settings are not versioned; only an upload adds a QuestionnaireVersion. Revision is the optimistic
// concurrency token and changes with every change of the row, CurrentVersionNumber is the number of the active version.
public sealed class Questionnaire : AuditableEntity
{
    public const int FhirIdMaxLength = 64;
    public const int NameMaxLength = 200;
    public const int MaxBodySites = 50;
    public const int TemplateMaxLength = 4000;
    public const int SortOrderMax = 9999;

    // The UI languages; a template for any other language could never be shown.
    public static readonly IReadOnlyList<string> TemplateLanguages = ["en", "de", "fr"];

    private Questionnaire(Guid id, string fhirId, string name, QuestionnaireUsage usage) : base(id)
    {
        FhirId = fhirId;
        Name = name;
        Usage = usage;
    }

    // The slug; fixed once the questionnaire is saved. The id inside the stored JSON always equals it.
    public string FhirId { get; private set; }

    public string Name { get; private set; }

    // The main usage: where the form is listed first and what the wizard does with it.
    public QuestionnaireUsage Usage { get; private set; }

    // CTPL1: the other usages the form may also be linked for (never the main one, never CaseDescription). Stored as ",Annotation,FollowUp,"
    // (empty: none) so that a query can ask for a usage with a plain text match on both databases.
    private string AlsoUsagesText { get; set; } = string.Empty;

    public IReadOnlyList<QuestionnaireUsage> AlsoUsages => ParseAlsoUsages(AlsoUsagesText);

    public QuestionnaireSettingsData Settings { get; private set; } = new();

    public bool Active { get; private set; }

    public int CurrentVersionNumber { get; private set; }

    public int Revision { get; private set; }

    public int SortOrder => Settings.SortOrder ?? 0;

    // CTPL1: the one rule "this form is offered for usage U" (the main usage or an additional one). Every place that selects forms by
    // usage, in memory or in a query, goes through one of these two.
    public bool OffersFor(QuestionnaireUsage usage) => Usage == usage || AlsoUsages.Contains(usage);

    public static Expression<Func<Questionnaire, bool>> Offering(QuestionnaireUsage usage)
    {
        var token = $",{usage},";
        return q => q.Usage == usage || q.AlsoUsagesText.Contains(token);
    }

    // The usages a form can be offered for besides its main one.
    public static readonly IReadOnlyList<QuestionnaireUsage> AdditionalUsages =
        [QuestionnaireUsage.Annotation, QuestionnaireUsage.FollowUp, QuestionnaireUsage.FinalAssessment];

    // A valid upload is a new active questionnaire. fhirId and name override the file's id and title; when
    // the id is overridden, the stored JSON takes it too.
    public static Result<NewQuestionnaire, Error> Create(
        Guid id,
        Guid versionId,
        FhirQuestionnaireFile file,
        string? fhirId,
        string? name,
        QuestionnaireUsage usage,
        string? fileName,
        DateTimeOffset now)
    {
        var chosenId = string.IsNullOrWhiteSpace(fhirId) ? file.Id : FhirQuestionnaireFile.Normalize(fhirId);
        if (!FhirQuestionnaireFile.IsValidId(chosenId))
        {
            return QuestionnaireErrors.FhirIdInvalid;
        }

        var chosenName = string.IsNullOrWhiteSpace(name) ? DefaultName(file, chosenId) : name;
        var validName = ValidName(chosenName);
        if (validName.IsFailure)
        {
            return validName.Error;
        }

        if (!Enum.IsDefined(usage))
        {
            return QuestionnaireErrors.UnknownUsage;
        }

        var stored = chosenId == file.Id ? file : file.WithId(chosenId);
        var questionnaire = new Questionnaire(id, chosenId, validName.Value, usage) { CurrentVersionNumber = 1, Active = true };
        var version = QuestionnaireVersion.First(versionId, id, stored, fileName);
        questionnaire.Raise(new QuestionnaireCreated(id, chosenId, questionnaire.Name, usage, now));
        return new NewQuestionnaire(questionnaire, version);
    }

    // current: the active version, which the caller has loaded. A file with another id is refused unless importAnyway, which
    // stores it with this questionnaire's id.
    public Result<QuestionnaireVersion, Error> AddVersion(
        Guid versionId,
        QuestionnaireVersion current,
        FhirQuestionnaireFile file,
        bool importAnyway,
        string? fileName,
        DateTimeOffset now)
    {
        if (current.QuestionnaireId != Id || current.Status != QuestionnaireVersionStatus.Active || current.Number != CurrentVersionNumber)
        {
            throw new InvalidOperationException("The version passed in is not the questionnaire's active version.");
        }

        if (!FhirQuestionnaireFile.IsValidId(file.Id))
        {
            return QuestionnaireErrors.FhirIdInvalid;
        }

        var rewrite = file.Id != FhirId;
        if (rewrite && !importAnyway)
        {
            return QuestionnaireErrors.FhirIdMismatch(file.Id, FhirId);
        }

        current.Retire();
        CurrentVersionNumber++;
        Revision++;
        var version = QuestionnaireVersion.Next(versionId, Id, CurrentVersionNumber, rewrite ? file.WithId(FhirId) : file, fileName);
        Raise(new QuestionnaireVersionAdded(Id, CurrentVersionNumber, FhirId != file.UploadedId, now));
        return version;
    }

    // expectedRevision: the revision the settings were loaded at; another one answers 409.
    public Result<Unit, Error> ChangeSettings(
        int? expectedRevision,
        string? name,
        QuestionnaireUsage usage,
        IReadOnlyList<string>? bodySites,
        QuestionnaireTextMode textMode,
        IReadOnlyList<QuestionnaireTemplateInput>? templates,
        DateTimeOffset now,
        int? sortOrder = null,
        IReadOnlyList<QuestionnaireUsage>? alsoUsages = null)
    {
        if (expectedRevision != Revision)
        {
            return QuestionnaireErrors.RevisionConflict;
        }

        var validName = ValidName(name);
        if (validName.IsFailure)
        {
            return validName.Error;
        }

        if (!Enum.IsDefined(usage))
        {
            return QuestionnaireErrors.UnknownUsage;
        }

        if (!Enum.IsDefined(textMode))
        {
            return QuestionnaireErrors.UnknownTextMode;
        }

        var sites = CleanBodySites(bodySites);
        if (sites.IsFailure)
        {
            return sites.Error;
        }

        var texts = CleanTemplates(templates);
        if (texts.IsFailure)
        {
            return texts.Error;
        }

        if (sortOrder is < 0 or > SortOrderMax)
        {
            return QuestionnaireErrors.SortOrderInvalid;
        }

        var order = sortOrder ?? SortOrder;

        // null keeps the current set; the new main usage is never also an additional one.
        var also = CleanAlsoUsages(alsoUsages ?? AlsoUsages, usage);
        if (also.IsFailure)
        {
            return also.Error;
        }

        var changed = new List<string>();
        if (validName.Value != Name)
        {
            changed.Add(nameof(Name));
        }

        if (usage != Usage)
        {
            changed.Add(nameof(Usage));
        }

        if (!also.Value.SequenceEqual(AlsoUsages))
        {
            changed.Add(nameof(AlsoUsages));
        }

        if (!sites.Value.SequenceEqual(Settings.BodySites))
        {
            changed.Add(nameof(QuestionnaireSettingsData.BodySites));
        }

        if (textMode != Settings.TextMode)
        {
            changed.Add(nameof(QuestionnaireSettingsData.TextMode));
        }

        if (!texts.Value.SequenceEqual(Settings.Templates))
        {
            changed.Add(nameof(QuestionnaireSettingsData.Templates));
        }

        if (order != SortOrder)
        {
            changed.Add(nameof(QuestionnaireSettingsData.SortOrder));
        }

        if (changed.Count > 0)
        {
            Name = validName.Value;
            Usage = usage;
            AlsoUsagesText = also.Value.Count == 0 ? string.Empty : $",{string.Join(',', also.Value)},";
            Settings = new QuestionnaireSettingsData { BodySites = sites.Value, TextMode = textMode, Templates = texts.Value, SortOrder = order };
            Revision++;
            Raise(new QuestionnaireSettingsChanged(Id, changed, now));
        }

        return Unit.Value;
    }

    public void SetActive(bool active, DateTimeOffset now)
    {
        if (active != Active)
        {
            Active = active;
            Revision++;
            Raise(new QuestionnaireActiveChanged(Id, active, now));
        }
    }

    public static Result<string, Error> ValidName(string? name)
    {
        var cleaned = DisplayText.Clean(name);
        if (name is not null && cleaned is null)
        {
            return QuestionnaireErrors.NameInvalid;
        }

        if (string.IsNullOrEmpty(cleaned))
        {
            return QuestionnaireErrors.NameRequired;
        }

        return cleaned.Length > NameMaxLength ? QuestionnaireErrors.NameLength : cleaned;
    }

    // The usages the form loses with this change (its old main usage or additional ones that are not offered any more): a link of one of
    // them would no longer be valid, so the caller refuses the change while such links exist. Nothing is lost by a request ChangeSettings
    // refuses anyway (invalid additional usages).
    public IReadOnlyList<QuestionnaireUsage> UsagesLostBy(QuestionnaireUsage newUsage, IReadOnlyList<QuestionnaireUsage>? newAlsoUsages)
    {
        var kept = CleanAlsoUsages(newAlsoUsages ?? AlsoUsages, newUsage);
        if (kept.IsFailure)
        {
            return [];
        }

        var after = kept.Value.Append(newUsage).ToHashSet();
        return AlsoUsages.Prepend(Usage).Where(u => !after.Contains(u)).ToList();
    }

    public static Result<QuestionnaireUsage, Error> ParseUsage(string? usage) => ParseEnum<QuestionnaireUsage>(usage, QuestionnaireErrors.UnknownUsage);

    public static Result<QuestionnaireTextMode, Error> ParseTextMode(string? mode) => ParseEnum<QuestionnaireTextMode>(mode, QuestionnaireErrors.UnknownTextMode);

    private static Result<List<QuestionnaireUsage>, Error> CleanAlsoUsages(IReadOnlyList<QuestionnaireUsage> usages, QuestionnaireUsage main)
    {
        if (usages.Any(u => !AdditionalUsages.Contains(u)))
        {
            return QuestionnaireErrors.AlsoUsageInvalid;
        }

        return AdditionalUsages.Where(u => u != main && usages.Contains(u)).ToList();
    }

    private static List<QuestionnaireUsage> ParseAlsoUsages(string text) =>
        AdditionalUsages.Where(u => text.Contains($",{u},", StringComparison.Ordinal)).ToList();

    private static string DefaultName(FhirQuestionnaireFile file, string fhirId)
    {
        if (file.Title is null)
        {
            return fhirId;
        }

        var cleaned = DisplayText.Clean(file.Title);
        if (cleaned is null)
        {
            return file.Title;
        }

        return cleaned.Length == 0 ? fhirId : TextLimit.CutAtTextElement(cleaned, NameMaxLength);
    }

    private static Result<string[], Error> CleanBodySites(IReadOnlyList<string>? bodySites)
    {
        var cleaned = new List<string>();
        foreach (var site in bodySites ?? [])
        {
            var code = Topography.Parse(site);
            if (code is null)
            {
                return QuestionnaireErrors.BodySiteInvalid;
            }

            if (!cleaned.Contains(code))
            {
                cleaned.Add(code);
            }
        }

        return cleaned.Count > MaxBodySites ? QuestionnaireErrors.TooManyBodySites : cleaned.ToArray();
    }

    // In the order sent; an empty text drops its language. Markup is kept as written: the text is only ever shown as text.
    // QCOMM1: also the rule for a community's own templates (CommunityTextOverride.Check), so both are checked alike.
    public static Result<List<QuestionnaireTextTemplate>, Error> CleanTemplates(IReadOnlyList<QuestionnaireTemplateInput>? templates)
    {
        var cleaned = new List<QuestionnaireTextTemplate>();
        foreach (var template in templates ?? [])
        {
            var language = template?.Language?.Trim();
            if (language is null || !TemplateLanguages.Contains(language))
            {
                return QuestionnaireErrors.TemplateLanguageInvalid;
            }

            if (cleaned.Any(t => t.Language == language))
            {
                return QuestionnaireErrors.TemplateLanguageTwice;
            }

            var text = DisplayText.CleanLines(template!.Text);
            if (text is null)
            {
                return QuestionnaireErrors.TemplateInvalid;
            }

            if (text.Length > TemplateMaxLength)
            {
                return QuestionnaireErrors.TemplateLength;
            }

            if (text.Length > 0)
            {
                cleaned.Add(new QuestionnaireTextTemplate { Language = language, Text = text });
            }
        }

        return cleaned;
    }

    // Only the names of the values, in any case; never a number.
    private static Result<TEnum, Error> ParseEnum<TEnum>(string? text, Error unknown)
        where TEnum : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<TEnum>())
        {
            if (string.Equals(candidate.ToString(), text?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return unknown;
    }
}

// A stored upload. Only an upload creates one; the previous active version of the questionnaire is retired and kept (answers
// will refer to their version). CreatedOn and CreatedBy are when and by whom it was uploaded.
public sealed class QuestionnaireVersion : AuditableEntity
{
    // For EF Core: the file the public constructor takes is not a mapped property.
    private QuestionnaireVersion() : base(Guid.Empty) => Json = string.Empty;

    private QuestionnaireVersion(
        Guid id,
        Guid questionnaireId,
        int number,
        FhirQuestionnaireFile file,
        string? fileName)
        : base(id)
    {
        QuestionnaireId = questionnaireId;
        Number = number;
        Json = file.Json;
        ItemCount = file.ItemCount;
        FileName = CaseImage.CleanFileNameText(fileName) is { } cleaned ? TextLimit.CutAtTextElement(cleaned, FileNameMaxLength) : null;
        Status = QuestionnaireVersionStatus.Active;
    }

    public const int FileNameMaxLength = 255;

    public Guid QuestionnaireId { get; private set; }

    public int Number { get; private set; }

    // The FHIR JSON as text, kept in the row: it is small (capped), needs no storage profile and commits with the rest.
    public string Json { get; private set; }

    // As the client sent it, only for display.
    public string? FileName { get; private set; }

    public int ItemCount { get; private set; }

    public QuestionnaireVersionStatus Status { get; private set; }

    internal static QuestionnaireVersion First(Guid id, Guid questionnaireId, FhirQuestionnaireFile file, string? fileName) =>
        new(id, questionnaireId, 1, file, fileName);

    internal static QuestionnaireVersion Next(Guid id, Guid questionnaireId, int number, FhirQuestionnaireFile file, string? fileName) =>
        new(id, questionnaireId, number, file, fileName);

    internal void Retire() => Status = QuestionnaireVersionStatus.Retired;
}
