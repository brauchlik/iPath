using System.Text.Json.Nodes;

namespace iPath.Application.CaseAssist;

// What goes to the model about the case: title, subtitle, case type and text (the maintainer's rule: always all four). Already cut to the limits.
public sealed record AssistCase(string Title, string Subtitle, string CaseType, string Text)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Title) && string.IsNullOrWhiteSpace(Subtitle) && string.IsNullOrWhiteSpace(CaseType) && string.IsNullOrWhiteSpace(Text);
}

public sealed record SiteCandidate(string Code, string Title);

// Fhir: the active version's Questionnaire as text (empty in the list offered to the classify step).
public sealed record FormCandidate(Guid QuestionnaireId, Guid VersionId, string Name, IReadOnlyList<string> BodySites, string Fhir);

// The forms the product offers for a body site (FormMatching, then the community's General form): the caller's database read, so the core
// itself needs none. A null site is the case without a body site.
public interface IAssistForms
{
    Task<IReadOnlyList<FormCandidate>> ForSiteAsync(string? site, CancellationToken ct);
}

// Sites: the complete list of pickable codes the model may choose from (three-character group codes included). Forms: every questionnaire the
// group offers for case descriptions (names and body sites, for the classify prompt). SavedSite: the draft's own site, used when the model's is
// not valid. FillOnly: skip step 1 and fill this questionnaire (it must be offered for the site).
public sealed record AssistInput(
    AssistCase Case,
    IReadOnlyList<SiteCandidate> Sites,
    IReadOnlyList<FormCandidate> Forms,
    IAssistForms FormSource,
    string? SavedSite,
    IReadOnlyList<ReadOnlyMemory<byte>> Jpegs,
    Guid? FillOnly);

public enum AssistStep
{
    Classify,
    Fill,
}

// One model call, without any content: what the audit entry records.
public sealed record ModelCall(
    AssistStep Step,
    string Provider,
    string Model,
    string? ModelVersion,
    int InputTokens,
    int OutputTokens,
    int Images,
    TimeSpan Elapsed,
    ModelOutcome Outcome,
    bool KeptSite,
    bool KeptForm,
    int KeptAnswers,
    int Dropped);

public sealed record AssistResult(
    string? BodySite,
    FormCandidate? Form,
    JsonObject? Response,
    IReadOnlyList<ModelCall> Calls,
    IReadOnlyDictionary<string, int> Dropped);
