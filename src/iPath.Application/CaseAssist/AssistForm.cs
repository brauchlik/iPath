using System.Globalization;
using System.Text.Json.Nodes;

namespace iPath.Application.CaseAssist;

internal sealed record AssistOption(string Label, string Display, JsonObject Answer);

internal sealed record AssistUnit(string Code, JsonObject? Coding);

// One enableWhen row: the controlling question's linkId, the operator and the expected answer, reduced to text or number.
internal sealed record AssistCondition(string LinkId, string Operator, string? Expected);

// One question the model may answer: id is the "qN" the model sees (linkIds never become JSON property names).
internal sealed record AssistQuestion(
    string Id,
    string LinkId,
    string Path,
    string Type,
    bool Repeats,
    IReadOnlyList<AssistOption> Options,
    IReadOnlyList<AssistUnit> Units,
    IReadOnlyList<AssistCondition> Enable,
    bool EnableAny,
    IReadOnlyList<string> Ancestors)
{
    public bool IsChoice => Type is "choice" or "open-choice" or "coding";
}

// The supported items of one questionnaire version, in the order of the form (v4 "extended" mode of the evaluation: quantity, repeats and
// enableWhen are offered). Skipped, never filled: group and display items themselves (their children are visited), the children of a
// question, answerValueSet items (also #contained), attachment, reference, url, time and dateTime, a choice without options, read-only items,
// the linkId "case-type", items under a group with enableWhen, and items that depend on a question that is not offered.
internal sealed class AssistForm
{
    private AssistForm(string name, IReadOnlyList<AssistQuestion> questions)
    {
        Name = name;
        Questions = questions;
    }

    public string Name { get; }

    public IReadOnlyList<AssistQuestion> Questions { get; }

    public static AssistForm? Parse(string name, string? fhirJson, int maxItems)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(fhirJson ?? string.Empty);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }

        if (root is not JsonObject form || form["item"] is not JsonArray items)
        {
            return null;
        }

        var found = new List<AssistQuestion>();
        Walk(items, string.Empty, [], inGatedGroup: false, found);

        // A condition names its controlling question by linkId. A question whose controller is not offered (or is itself) could never be enabled, so
        // it is left out; the list is cut to the limit first and checked again, because the cut may have removed a controller.
        var offered = Prune(Prune(found).Take(maxItems).ToList());
        return new AssistForm(name, offered.Select((q, i) => q with { Id = $"q{i + 1}" }).ToList());
    }

    private static List<AssistQuestion> Prune(List<AssistQuestion> questions)
    {
        int before;
        do
        {
            before = questions.Count;
            var ids = questions.Select(q => q.LinkId).ToHashSet(StringComparer.Ordinal);
            questions = questions.Where(q => q.Enable.All(c => ids.Contains(c.LinkId) && c.LinkId != q.LinkId)).ToList();
        }
        while (questions.Count != before);
        return questions;
    }

    private static void Walk(JsonArray items, string path, IReadOnlyList<string> groups, bool inGatedGroup, List<AssistQuestion> found)
    {
        foreach (var node in items)
        {
            if (node is not JsonObject item || Text(item["linkId"]) is not { Length: > 0 } linkId)
            {
                continue;
            }

            var type = Text(item["type"]) ?? string.Empty;
            var text = Text(item["text"]) is { Length: > 0 } t ? t : linkId;
            var here = path.Length > 0 ? path + " > " + text : text;
            var children = item["item"] as JsonArray;
            if (type is "group" or "display")
            {
                if (children is not null)
                {
                    Walk(children, here, [.. groups, linkId], inGatedGroup || item["enableWhen"] is JsonArray { Count: > 0 }, found);
                }

                continue;
            }

            // The items below a question are not offered: a response nests them under the answer, which a flat list cannot say.
            if (!inGatedGroup && Supported(item, type, linkId) is { } question)
            {
                found.Add(question with { Path = here, Ancestors = groups });
            }
        }
    }

    private static AssistQuestion? Supported(JsonObject item, string type, string linkId)
    {
        if (linkId == "case-type" || item["answerValueSet"] is not null || item["readOnly"]?.GetValueKind() is System.Text.Json.JsonValueKind.True)
        {
            return null;
        }

        if (type is not ("boolean" or "decimal" or "integer" or "date" or "string" or "text" or "quantity" or "choice" or "open-choice" or "coding"))
        {
            return null;
        }

        var options = new List<AssistOption>();
        foreach (var option in item["answerOption"] as JsonArray ?? [])
        {
            if (OptionOf(option as JsonObject) is { } o && options.All(x => x.Label != o.Label))
            {
                options.Add(o);
            }
        }

        var choice = type is "choice" or "open-choice" or "coding";
        if (choice && options.Count == 0)
        {
            return null;
        }

        var units = new List<AssistUnit>();
        foreach (var extension in item["extension"] as JsonArray ?? [])
        {
            if (extension is JsonObject e && Text(e["url"]) is { } url && url.EndsWith("questionnaire-unitOption", StringComparison.Ordinal)
                && e["valueCoding"] is JsonObject coding && Text(coding["code"]) is { Length: > 0 } code)
            {
                units.Add(new AssistUnit(code, (JsonObject)coding.DeepClone()));
            }
        }

        var enable = new List<AssistCondition>();
        foreach (var row in item["enableWhen"] as JsonArray ?? [])
        {
            if (row is not JsonObject when || Text(when["question"]) is not { Length: > 0 } question)
            {
                return null;
            }

            enable.Add(new AssistCondition(question, Text(when["operator"]) ?? "=", ExpectedOf(when)));
        }

        var any = Text(item["enableBehavior"]) == "any";
        return new AssistQuestion(string.Empty, linkId, string.Empty, type, choice && item["repeats"]?.GetValueKind() is System.Text.Json.JsonValueKind.True, options, units, enable, any, []);
    }

    private static AssistOption? OptionOf(JsonObject? option)
    {
        if (option is null)
        {
            return null;
        }

        if (option["valueCoding"] is JsonObject coding)
        {
            var code = Text(coding["code"]);
            var display = Text(coding["display"]);
            var label = string.IsNullOrEmpty(code) ? display : code;
            return string.IsNullOrEmpty(label)
                ? null
                : new AssistOption(label, string.IsNullOrEmpty(display) ? label : display, new JsonObject { ["valueCoding"] = coding.DeepClone() });
        }

        return Text(option["valueString"]) is { Length: > 0 } s ? new AssistOption(s, s, new JsonObject { ["valueString"] = s }) : null;
    }

    // The first member that starts with "answer" (answerCoding, answerBoolean, ...), as text: a coding by its code, else its display.
    private static string? ExpectedOf(JsonObject row)
    {
        foreach (var (key, value) in row)
        {
            if (!key.StartsWith("answer", StringComparison.Ordinal) || value is null)
            {
                continue;
            }

            if (value is JsonObject coding)
            {
                return Text(coding["code"]) ?? Text(coding["display"]);
            }

            return ScalarText(value);
        }

        return null;
    }

    public static string? ScalarText(JsonNode? value) => value switch
    {
        null => null,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue v when v.TryGetValue<long>(out var l) => l.ToString(CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<double>(out var d) => d.ToString("R", CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => null,
    };

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
