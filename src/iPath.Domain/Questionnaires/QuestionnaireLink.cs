using System.Text.Json;
using iPath.Domain.Common;

namespace iPath.Domain.Questionnaires;

public abstract class QuestionnaireLink : AuditableEntity
{
    // For EF Core.
    protected QuestionnaireLink() : base(Guid.Empty)
    {
    }

    protected QuestionnaireLink(Guid id, Guid questionnaireId, QuestionnaireUsage usage, int priority)
        : base(id)
    {
        QuestionnaireId = questionnaireId;
        Usage = usage;
        Priority = priority;
    }

    public Guid QuestionnaireId { get; private set; }

    public QuestionnaireUsage Usage { get; private set; }

    public int Priority { get; private set; }

    internal void Set(int priority) => Priority = priority;
}

public sealed class CommunityQuestionnaireLink : QuestionnaireLink
{
    private CommunityQuestionnaireLink()
    {
    }

    private CommunityQuestionnaireLink(Guid id, Guid communityId, CheckedLink link, QuestionnaireUsage usage)
        : base(id, link.QuestionnaireId, usage, link.Priority)
    {
        CommunityId = communityId;
        BodySiteFilter = link.BodySiteFilter;
    }

    public Guid CommunityId { get; private set; }

    // Narrows the questionnaire's own body sites for this community; null leaves them as they are.
    public string[]? BodySiteFilter { get; private set; }

    // QCOMM1: how the answers read in this community; null (each field on its own) leaves the questionnaire's global setting. The same values on
    // every row of one (community, questionnaire) pair: SetText writes all of them, a new row copies its siblings' (QuestionnaireText.LinkFor).
    public QuestionnaireTextMode? TextMode { get; private set; }

    // The templates as JSON text (null: none of its own); read through Templates.
    private string? TemplatesJson { get; set; }

    public IReadOnlyList<QuestionnaireTextTemplate>? Templates =>
        TemplatesJson is null ? null : JsonSerializer.Deserialize<List<QuestionnaireTextTemplate>>(TemplatesJson);

    public CommunityTextOverride Text => new(TextMode, Templates);

    public static CommunityQuestionnaireLink Create(Guid id, Guid communityId, QuestionnaireUsage usage, CheckedLink link) => new(id, communityId, link, usage);

    public void Apply(CheckedLink link)
    {
        Set(link.Priority);
        BodySiteFilter = link.BodySiteFilter;
    }

    // The caller has checked the values (CommunityTextOverride.Check) and records the change on the community.
    public void SetText(CommunityTextOverride text)
    {
        TextMode = text.TextMode;
        TemplatesJson = text.Templates is { Count: > 0 } templates ? JsonSerializer.Serialize(templates) : null;
    }
}

// QCOMM1: a community's own text mode and templates for one questionnaire. Null is "the global setting", each field on its own.
public sealed record CommunityTextOverride(QuestionnaireTextMode? TextMode, IReadOnlyList<QuestionnaireTextTemplate>? Templates)
{
    public static readonly CommunityTextOverride None = new(null, null);

    public bool IsEmpty => TextMode is null && Templates is null;

    // A blank mode is "global"; an empty template list (or one whose texts are all empty) is "global". The templates follow the global rules
    // (Questionnaire.CleanTemplates: UI languages only, once each, length, clean text).
    public static Result<CommunityTextOverride, Error> Check(string? textMode, IReadOnlyList<QuestionnaireTemplateInput>? templates)
    {
        QuestionnaireTextMode? mode = null;
        if (!string.IsNullOrWhiteSpace(textMode))
        {
            var parsed = Questionnaire.ParseTextMode(textMode);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            mode = parsed.Value;
        }

        var cleaned = Questionnaire.CleanTemplates(templates);
        if (cleaned.IsFailure)
        {
            return cleaned.Error;
        }

        return new CommunityTextOverride(mode, cleaned.Value.Count == 0 ? null : cleaned.Value);
    }

    public bool SameAs(CommunityTextOverride other) =>
        TextMode == other.TextMode && (Templates ?? []).SequenceEqual(other.Templates ?? []);
}

// QCOMM1: the text mode and templates that apply. One function for every place that turns answers into text (case page, comment forms,
// wizard, new-case mail, the admin preview): the community's value where it has one, else the questionnaire's global one, field by field.
public sealed record EffectiveQuestionnaireText(QuestionnaireTextMode TextMode, IReadOnlyList<QuestionnaireTextTemplate> Templates);

public static class QuestionnaireText
{
    // communityLink: the link row of the community that decides (the case's group's home community); null when it has none for the
    // questionnaire (the form reached the case another way): then the global setting.
    public static EffectiveQuestionnaireText EffectiveText(Questionnaire questionnaire, CommunityQuestionnaireLink? communityLink) =>
        new(communityLink?.TextMode ?? questionnaire.Settings.TextMode, communityLink?.Templates ?? questionnaire.Settings.Templates);

    // The row that carries a pair's values. All rows of the pair hold the same values; the first by usage is taken so the choice is stable.
    public static CommunityQuestionnaireLink? LinkFor(IEnumerable<CommunityQuestionnaireLink> rowsOfOnePair) =>
        rowsOfOnePair.OrderBy(l => l.Usage).ThenBy(l => l.Id).FirstOrDefault();
}

public sealed class GroupQuestionnaireLink : QuestionnaireLink
{
    private GroupQuestionnaireLink()
    {
    }

    private GroupQuestionnaireLink(Guid id, Guid groupId, CheckedLink link, QuestionnaireUsage usage)
        : base(id, link.QuestionnaireId, usage, link.Priority) => GroupId = groupId;

    public Guid GroupId { get; private set; }

    public static GroupQuestionnaireLink Create(Guid id, Guid groupId, QuestionnaireUsage usage, CheckedLink link) => new(id, groupId, link, usage);

    public void Apply(CheckedLink link) => Set(link.Priority);
}

public sealed record LinkRequest(Guid QuestionnaireId, IReadOnlyList<string>? BodySiteFilter);

public sealed record CheckedLink(Guid QuestionnaireId, int Priority, string[]? BodySiteFilter);

public static class QuestionnaireLinks
{
    public const int MaxPerUsage = 50;

    // The list is the whole new set of one usage, in offer order (the index is the priority). A questionnaire that is already linked
    // may be inactive and stay; a new one must be active. The body site filter is only read for a community's links.
    public static Result<IReadOnlyList<CheckedLink>, Error> Check(
        QuestionnaireUsage usage,
        IReadOnlyList<LinkRequest>? requested,
        IReadOnlyDictionary<Guid, Questionnaire> questionnaires,
        IReadOnlySet<Guid> alreadyLinked,
        bool withBodySiteFilter)
    {
        if (!Enum.IsDefined(usage))
        {
            return QuestionnaireLinkErrors.UnknownUsage;
        }

        requested ??= [];
        if (requested.Count > MaxPerUsage)
        {
            return QuestionnaireLinkErrors.TooManyLinks;
        }

        var seen = new HashSet<Guid>();
        var checkedLinks = new List<CheckedLink>();
        foreach (var request in requested)
        {
            if (!seen.Add(request.QuestionnaireId))
            {
                return QuestionnaireLinkErrors.Duplicate;
            }

            if (!questionnaires.TryGetValue(request.QuestionnaireId, out var questionnaire))
            {
                return QuestionnaireLinkErrors.QuestionnaireNotFound;
            }

            if (!questionnaire.OffersFor(usage))
            {
                return QuestionnaireLinkErrors.UsageMismatch;
            }

            if (!questionnaire.Active && !alreadyLinked.Contains(questionnaire.Id))
            {
                return QuestionnaireLinkErrors.Inactive;
            }

            var filter = withBodySiteFilter ? CleanFilter(request.BodySiteFilter) : Result<string[]?, Error>.Success(null);
            if (filter.IsFailure)
            {
                return filter.Error;
            }

            checkedLinks.Add(new CheckedLink(questionnaire.Id, checkedLinks.Count, filter.Value));
        }

        return checkedLinks;
    }

    private static Result<string[]?, Error> CleanFilter(IReadOnlyList<string>? sites)
    {
        var cleaned = new List<string>();
        foreach (var site in sites ?? [])
        {
            var code = Topography.Parse(site);
            if (code is null)
            {
                return QuestionnaireLinkErrors.BodySiteInvalid;
            }

            if (!cleaned.Contains(code))
            {
                cleaned.Add(code);
            }
        }

        return cleaned.Count > Questionnaire.MaxBodySites
            ? QuestionnaireLinkErrors.BodySiteInvalid
            : Result<string[]?, Error>.Success(cleaned.Count == 0 ? null : cleaned.ToArray());
    }
}

public static class QuestionnaireLinkErrors
{
    public static readonly Error UnknownUsage = Error.Validation(
        "QuestionnaireLink.UnknownUsage",
        "usage",
        "The usage must be CaseDescription, Annotation, FollowUp or FinalAssessment.");

    public static readonly Error TooManyLinks = Error.Validation(
        "QuestionnaireLink.TooManyLinks",
        "links",
        $"At most {QuestionnaireLinks.MaxPerUsage} questionnaires per usage.");

    public static readonly Error Duplicate = Error.Validation(
        "QuestionnaireLink.Duplicate",
        "links",
        "A questionnaire can be linked once per usage.");

    public static readonly Error QuestionnaireNotFound = Error.Validation(
        "QuestionnaireLink.QuestionnaireNotFound",
        "links",
        "A linked questionnaire does not exist.");

    public static readonly Error UsageMismatch = Error.Validation(
        "QuestionnaireLink.UsageMismatch",
        "links",
        "A questionnaire can only be linked for its main usage or one of its additional usages.");

    public static readonly Error Inactive = Error.Conflict(
        "QuestionnaireLink.Inactive",
        "An inactive questionnaire cannot be newly linked.");

    public static readonly Error NotLinked = Error.Conflict(
        "QuestionnaireLink.NotLinked",
        "Link the questionnaire to the community first; its text can only be set for a linked questionnaire.");

    public static readonly Error BodySiteInvalid = Error.Validation(
        "QuestionnaireLink.BodySiteInvalid",
        "links",
        "A body site filter holds ICD-O topography codes such as C77 or C42.2.");
}
