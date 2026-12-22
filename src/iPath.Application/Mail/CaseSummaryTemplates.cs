using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using iPath.Application.Abstractions;
using iPath.Application.Cases;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Common;
using iPath.Domain.Groups;

namespace iPath.Application.Mail;

// SUMTPL1: the summary line (new-case subject) and the automatic title, with fixed placeholders and no logic.
public sealed record CaseTemplateFields(
    string? Title = null,
    string? Subtitle = null,
    string? Accession = null,
    string? BodySite = null,
    string? BodySiteCode = null,
    string? CaseType = null,
    string? Laterality = null,
    string? Position = null,
    string? BoneSegment = null,
    string? MaterialKind = null,
    string? Age = null,
    string? Sex = null);

public static partial class CaseSummaryTemplates
{
    public const int MaxLength = 120;
    public const int MaxTemplateLength = 500;
    public const string SummaryDefault = "{title} · {bodySite} ({bodySiteCode}) · {materialKind} · {age} {sex}";
    public const string SummaryWithoutTitle = "{bodySite} ({bodySiteCode}) · {materialKind} · {age} {sex}";
    public const string EmptyOverride = "-";
    public const string TitleDefault = "{bodySite} · {materialKind} · {age} {sex}";

    private static readonly HashSet<string> SummaryFields =
        ["title", "subtitle", "accession", "bodySite", "bodySiteCode", "caseType", "laterality", "position", "boneSegment", "materialKind", "age", "sex"];

    private static readonly HashSet<string> TitleFields =
        ["subtitle", "accession", "bodySite", "bodySiteCode", "caseType", "laterality", "position", "boneSegment", "materialKind", "age", "sex"];

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\(\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex EmptyBrackets();

    [GeneratedRegex(@"(\s*·\s*)+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    // Null/blank means the built-in default. Returns the cleaned value, or an error with the given code.
    public static Result<string, Error> Validate(string? template, bool forTitle, string errorCode, string field)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return Result<string, Error>.Success(forTitle ? TitleDefault : SummaryDefault);
        }

        var text = template.Trim();
        if (text.Length > MaxTemplateLength)
        {
            return Error.Validation(errorCode, field, $"A template must not be longer than {MaxTemplateLength} characters.");
        }

        foreach (Match match in Placeholder().Matches(text))
        {
            var name = match.Groups[1].Value;
            if (forTitle && name == "title")
            {
                return Error.Validation(errorCode, field, "The title template cannot use {title}.");
            }

            if (!(forTitle ? TitleFields : SummaryFields).Contains(name))
            {
                return Error.Validation(errorCode, field, $"Unknown placeholder {{{name}}}.");
            }
        }

        return Result<string, Error>.Success(text);
    }

    // SUMTPL1: community override, else the legacy NOTIF4 switches, else the system default.
    public static string EffectiveSummary(iPath.Domain.Communities.SystemSettings? system, Community community)
    {
        if (community.SummaryTemplate == EmptyOverride) return "";
        if (!string.IsNullOrWhiteSpace(community.SummaryTemplate)) return community.SummaryTemplate!;
        var titleOn = community.Settings.CaseTitleInMailSubject != false;
        var detailsOn = community.Settings.CaseDetailsInMailSubject != false;
        if (!detailsOn) return titleOn ? "{title}" : "";
        if (!titleOn) return SummaryWithoutTitle;
        return !string.IsNullOrWhiteSpace(system?.SummaryTemplate) ? system!.SummaryTemplate! : SummaryDefault;
    }

    public static string EffectiveTitle(iPath.Domain.Communities.SystemSettings? system, Community community) =>
        !string.IsNullOrWhiteSpace(community.TitleTemplate) ? community.TitleTemplate!
        : !string.IsNullOrWhiteSpace(system?.TitleTemplate) ? system!.TitleTemplate!
        : TitleDefault;

    public static string Lead(string language) => language switch { "de" => "Neuer Fall:", "fr" => "Nouveau cas :", _ => "New case:" };

    public static string RenderSummary(string? template, CaseTemplateFields fields, int maxLength = MaxLength) =>
        Render(template is null ? SummaryDefault : template.Trim(), fields, shortenTitle: true, maxLength);

    public static string RenderTitle(string? template, CaseTemplateFields fields) =>
        Render(string.IsNullOrWhiteSpace(template) ? TitleDefault : template.Trim(), fields, shortenTitle: false, MaxLength);

    private static string Render(string template, CaseTemplateFields fields, bool shortenTitle, int maxLength)
    {
        var values = Values(fields);
        var text = RenderRaw(template, values);
        if (text.Length <= maxLength)
        {
            return text;
        }

        if (shortenTitle && !string.IsNullOrWhiteSpace(fields.Title))
        {
            var title = fields.Title!.Trim();
            for (var length = Math.Min(title.Length - 1, 80); length >= 1; length--)
            {
                var candidate = title[..length] + "…";
                values["title"] = candidate;
                var rendered = RenderRaw(template, values);
                if (rendered.Length <= maxLength)
                {
                    text = rendered;
                    break;
                }
            }

            if (text.Length > maxLength)
            {
                values["title"] = null;
                text = RenderRaw(template, values);
            }
        }

        return CutEnd(text, maxLength);
    }

    private static Dictionary<string, string?> Values(CaseTemplateFields f) => new(StringComparer.Ordinal)
    {
        ["title"] = f.Title,
        ["subtitle"] = f.Subtitle,
        ["accession"] = f.Accession,
        ["bodySite"] = f.BodySite,
        ["bodySiteCode"] = f.BodySiteCode,
        ["caseType"] = f.CaseType,
        ["laterality"] = f.Laterality,
        ["position"] = f.Position,
        ["boneSegment"] = f.BoneSegment,
        ["materialKind"] = f.MaterialKind,
        ["age"] = f.Age,
        ["sex"] = f.Sex,
    };

    private static string RenderRaw(string template, IReadOnlyDictionary<string, string?> values)
    {
        var text = Placeholder().Replace(template, m => (values.GetValueOrDefault(m.Groups[1].Value) ?? string.Empty).Trim());
        text = Spaces().Replace(text, " ").Trim();
        text = EmptyBrackets().Replace(text, string.Empty);
        text = Spaces().Replace(text, " ").Trim();
        text = Separators().Replace(text, " · ");
        text = text.Trim(' ', '·');
        return Spaces().Replace(text, " ").Trim();
    }

    private static string CutEnd(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var cut = max - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return text[..cut].TrimEnd(' ', '·') + "…";
    }
}

// Resolves the template fields for one case in one language. Questionnaire values are found by item.code (never linkId).
public sealed class CaseTemplateValues(IValueSetCatalog catalog)
{
    public async Task<CaseTemplateFields> ForCaseAsync(Case @case, iPath.Domain.Groups.Group group, Community community, string language, IAppDbContext db, CancellationToken ct)
    {
        var topography = ValueSetChoiceDto.Effective(ValueSetKind.Topography, group, community);
        var bodySite = @case.BodySiteCode is { } code && !string.IsNullOrWhiteSpace(code)
            ? catalog.Titles(topography, [code], language)?.GetValueOrDefault(code)
            : null;
        string? Qualifier(string axis) => @case.BodySiteQualifiers
            .Where(q => q.Axis == axis)
            .Select(q => catalog.QualifierTitle(language, q.Axis, q.Code, q.System))
            .FirstOrDefault();

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var response in await CaseResponseReader.ReadAsync(db, @case.Id, ct))
        {
            Fill(response.Questionnaire, response.Response, values);
        }

        var caseType = CaseTypeNames.Material(@case.CaseType, language, group.CaseTypes);
        return new CaseTemplateFields(
            @case.Title,
            @case.Subtitle,
            @case.AccessionNo,
            bodySite,
            @case.BodySiteCode,
            caseType,
            Qualifier("laterality"),
            Qualifier("position"),
            Qualifier("bone-segment"),
            values.GetValueOrDefault("materialKind") ?? caseType,
            values.GetValueOrDefault("age"),
            values.GetValueOrDefault("sex"));
    }

    private static void Fill(string questionnaireJson, string responseJson, Dictionary<string, string?> values)
    {
        try
        {
            using var form = JsonDocument.Parse(questionnaireJson);
            var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
            CollectQuestionFields(form.RootElement, wanted);
            if (wanted.Count == 0)
            {
                return;
            }

            using var response = JsonDocument.Parse(responseJson);
            CollectAnswers(response.RootElement, wanted, values);
        }
        catch (JsonException)
        {
            // A malformed stored form or answer never breaks the subject/title; it just has no field.
        }
    }

    private static void CollectQuestionFields(JsonElement element, Dictionary<string, string> wanted)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("item", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            WalkItems(items, wanted);
        }
    }

    private static void WalkItems(JsonElement items, Dictionary<string, string> wanted)
    {
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var linkId = Str(item, "linkId");
            if (!string.IsNullOrEmpty(linkId) && FieldOf(item) is { } field)
            {
                wanted.TryAdd(linkId, field);
            }

            if (item.TryGetProperty("item", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                WalkItems(children, wanted);
            }
        }
    }

    private static string? FieldOf(JsonElement item)
    {
        if (!item.TryGetProperty("code", out var codes) || codes.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var coding in codes.EnumerateArray())
        {
            var system = Str(coding, "system");
            var code = Str(coding, "code");
            if (system == "http://loinc.org" && code == "30525-0") return "age";
            if (system == "http://loinc.org" && code == "46098-0") return "sex";
            if (system == "urn:ipath:form-tag" && code == "materialKind") return "materialKind";
        }

        return null;
    }

    private static void CollectAnswers(JsonElement element, IReadOnlyDictionary<string, string> wanted, Dictionary<string, string?> values)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("item", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        WalkAnswers(items, wanted, values);
    }

    private static void WalkAnswers(JsonElement items, IReadOnlyDictionary<string, string> wanted, Dictionary<string, string?> values)
    {
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var linkId = Str(item, "linkId");
            if (!string.IsNullOrEmpty(linkId) && wanted.TryGetValue(linkId, out var field) && !values.ContainsKey(field)
                && item.TryGetProperty("answer", out var answers) && answers.ValueKind == JsonValueKind.Array)
            {
                foreach (var answer in answers.EnumerateArray())
                {
                    if (AnswerValue(answer) is { Length: > 0 } text)
                    {
                        values[field] = text;
                        break;
                    }
                }
            }

            if (item.TryGetProperty("item", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                WalkAnswers(children, wanted, values);
            }
        }
    }

    private static string? AnswerValue(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (answer.TryGetProperty("valueCoding", out var coding) && coding.ValueKind == JsonValueKind.Object)
        {
            return (Str(coding, "display") ?? Str(coding, "code"))?.Trim();
        }

        if (answer.TryGetProperty("valueQuantity", out var quantity) && quantity.ValueKind == JsonValueKind.Object)
        {
            var number = quantity.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null;
            var unit = Str(quantity, "unit") ?? Str(quantity, "code");
            return number is null ? null : string.IsNullOrWhiteSpace(unit) ? number : $"{number} {unit.Trim()}";
        }

        foreach (var name in new[] { "valueString", "valueInteger", "valueDecimal", "valueDate", "valueDateTime", "valueTime", "valueUri" })
        {
            if (answer.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
            {
                var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Trim();
                }
            }
        }

        if (answer.TryGetProperty("valueBoolean", out var b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return b.GetBoolean() ? "true" : "false";
        }

        return null;
    }

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
