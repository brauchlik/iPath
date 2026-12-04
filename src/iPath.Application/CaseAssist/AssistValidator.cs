using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace iPath.Application.CaseAssist;

// The model's JSON is untrusted: a value survives only when it passes every rule (the rules of the evaluation, v4). Anything else is dropped
// and counted by reason, never shown.
internal static partial class AssistValidator
{
    public const string SiteNotInSet = "site_not_in_set";
    public const string SiteLowConfidence = "site_low_confidence";
    public const string SiteNoEvidence = "site_no_evidence";
    public const string FormNotInList = "form_not_in_list";
    public const string AnswerWrongTypeOrOption = "answer_wrong_type_or_option";
    public const string AnswerLowConfidence = "answer_low_confidence";
    public const string AnswerNoEvidence = "answer_no_evidence";
    public const string AnswerEnableWhenNotMet = "answer_enablewhen_not_met";

    // Whitespace collapsed, lower case: the quote is looked up in the text that was sent.
    public static string Normalize(string text) => Whitespace().Replace(text.ToLowerInvariant(), " ").Trim();

    public static string Haystack(AssistCase @case) => Normalize(string.Join('\n', @case.Title, @case.Subtitle, @case.CaseType, @case.Text));

    // The site code, or null (also when the model gave none).
    public static string? Site(JsonNode? answer, ISet<string> allowed, string haystack, double minConfidence, Dictionary<string, int> dropped)
    {
        if (answer is not JsonObject root || root["bodySite"] is not JsonObject site)
        {
            return null;
        }

        if (Text(site["code"]) is not { } code || !allowed.Contains(code))
        {
            Count(dropped, SiteNotInSet);
            return null;
        }

        if (!ConfidenceReached(site["confidence"], minConfidence))
        {
            Count(dropped, SiteLowConfidence);
            return null;
        }

        if (!QuoteFound(site["evidence"], haystack))
        {
            Count(dropped, SiteNoEvidence);
            return null;
        }

        return code;
    }

    // The questionnaire the model picked, when it is one of the offered ids.
    public static Guid? Form(JsonNode? answer, IReadOnlyCollection<Guid> offered, Dictionary<string, int> dropped)
    {
        if (answer is not JsonObject root || Text(root["questionnaireId"]) is not { } id)
        {
            return null;
        }

        if (Guid.TryParse(id, out var guid) && offered.Contains(guid))
        {
            return guid;
        }

        Count(dropped, FormNotInList);
        return null;
    }

    // linkId to the cleaned value: bool, integer, decimal, text, a choice's label (a list of labels when it repeats) or {number, unit}.
    public static Dictionary<string, JsonNode> Fill(JsonNode? answer, AssistForm form, string haystack, double minConfidence, Dictionary<string, int> dropped)
    {
        var kept = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        if (answer is not JsonObject root)
        {
            return kept;
        }

        foreach (var question in form.Questions)
        {
            if (root[question.Id] is not JsonObject given || given["value"] is not { } raw)
            {
                continue;
            }

            if (Value(question, raw) is not { } value)
            {
                Count(dropped, AnswerWrongTypeOrOption);
                continue;
            }

            if (!ConfidenceReached(given["confidence"], minConfidence))
            {
                Count(dropped, AnswerLowConfidence);
                continue;
            }

            if (!QuoteFound(given["evidence"], haystack))
            {
                Count(dropped, AnswerNoEvidence);
                continue;
            }

            kept[question.LinkId] = value;
        }

        // A question whose condition is not met by the surviving answers goes too; removing one can unmet another.
        bool removed;
        do
        {
            removed = false;
            foreach (var question in form.Questions.Where(q => kept.ContainsKey(q.LinkId) && q.Enable.Count > 0 && !EnabledBy(q, kept)))
            {
                kept.Remove(question.LinkId);
                Count(dropped, AnswerEnableWhenNotMet);
                removed = true;
            }
        }
        while (removed);

        return kept;
    }

    private static JsonNode? Value(AssistQuestion question, JsonNode raw)
    {
        switch (question.Type)
        {
            case "boolean":
                return raw is JsonValue b && b.TryGetValue<bool>(out var flag) ? JsonValue.Create(flag) : null;
            case "integer":
                return raw is JsonValue i && i.TryGetValue<long>(out var whole) ? JsonValue.Create(whole) : null;
            case "decimal":
                return Number(raw) is { } number ? JsonValue.Create(number) : null;
            case "string" or "text":
                return Text(raw) is { } text && !string.IsNullOrWhiteSpace(text) ? JsonValue.Create(Cut(ControlCharacters().Replace(text, " "))) : null;
            case "date":
                return Text(raw) is { } date && DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? JsonValue.Create(date) : null;
            case "quantity":
                return Quantity(question, raw);
            default:
                return Choice(question, raw);
        }
    }

    private static JsonNode? Quantity(AssistQuestion question, JsonNode raw)
    {
        if (raw is not JsonObject quantity || Number(quantity["number"]) is not { } number)
        {
            return null;
        }

        var unit = Text(quantity["unit"]);
        if (question.Units.Count > 0 && question.Units.All(u => u.Code != unit))
        {
            return null;
        }

        return new JsonObject { ["number"] = number, ["unit"] = unit };
    }

    private static JsonNode? Choice(AssistQuestion question, JsonNode raw)
    {
        if (!question.Repeats)
        {
            return Text(raw) is { } one && question.Options.Any(o => o.Label == one) ? JsonValue.Create(one) : null;
        }

        if (raw is not JsonArray list || list.Count == 0)
        {
            return null;
        }

        var labels = new List<string>();
        foreach (var entry in list)
        {
            if (Text(entry) is not { } label || question.Options.All(o => o.Label != label))
            {
                return null;
            }

            if (!labels.Contains(label))
            {
                labels.Add(label);
            }
        }

        return new JsonArray(labels.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray());
    }

    // enableWhen: every row must hold (any row with enableBehavior "any"). A controller without an answer never enables, except "exists false".
    private static bool EnabledBy(AssistQuestion question, Dictionary<string, JsonNode> answers)
    {
        var rows = question.Enable.Select(c => Holds(c, answers.GetValueOrDefault(c.LinkId)));
        return question.EnableAny ? rows.Any(r => r) : rows.All(r => r);
    }

    private static bool Holds(AssistCondition condition, JsonNode? have)
    {
        if (condition.Operator == "exists")
        {
            return (condition.Expected == "true") == (have is not null);
        }

        if (have is null || condition.Expected is null)
        {
            return false;
        }

        var values = have switch
        {
            JsonArray list => list.Select(AssistForm.ScalarText).ToList(),
            JsonObject quantity => [AssistForm.ScalarText(quantity["number"])],
            _ => [AssistForm.ScalarText(have)],
        };
        switch (condition.Operator)
        {
            case "=":
                return values.Contains(condition.Expected);
            case "!=":
                return !values.Contains(condition.Expected);
            default:
                if (!double.TryParse(condition.Expected, NumberStyles.Float, CultureInfo.InvariantCulture, out var want)
                    || values.FirstOrDefault() is not { } first || !double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var got))
                {
                    return false;
                }

                return condition.Operator switch
                {
                    ">" => got > want,
                    ">=" => got >= want,
                    "<" => got < want,
                    "<=" => got <= want,
                    _ => false,
                };
        }
    }

    private static bool ConfidenceReached(JsonNode? confidence, double minimum) => Number(confidence) is { } value && value >= minimum;

    // A verbatim quote of the text that was sent (whitespace and case do not matter).
    private static bool QuoteFound(JsonNode? evidence, string haystack) =>
        Text(evidence) is { } quote && !string.IsNullOrWhiteSpace(quote) && haystack.Contains(Normalize(quote), StringComparison.Ordinal);

    private static double? Number(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Cut(string text) => text.Length > 200 ? text[..200] : text;

    private static void Count(Dictionary<string, int> dropped, string reason) => dropped[reason] = dropped.GetValueOrDefault(reason) + 1;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[\x00-\x1f]")]
    private static partial Regex ControlCharacters();
}
