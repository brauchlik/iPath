using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace iPath.Application.CaseAssist;

// The prompts and schemas of both steps (version AssistPromptTexts.Version). The case is always sent as title, subtitle, case type and text,
// never names, e-mail addresses, group or sender.
internal static partial class AssistPrompts
{
    public static string Instructions => AssistPromptTexts.System;

    public static (string Prompt, JsonObject Schema) Classify(AssistCase @case, IReadOnlyList<SiteCandidate> sites, IReadOnlyList<FormCandidate> forms)
    {
        var siteCodes = new JsonArray();
        foreach (var site in sites)
        {
            siteCodes.Add(site.Code);
        }

        var formIds = new JsonArray();
        foreach (var form in forms)
        {
            formIds.Add(form.QuestionnaireId.ToString());
        }

        formIds.Add(null);
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("bodySite", "questionnaireId"),
            ["properties"] = new JsonObject
            {
                ["bodySite"] = new JsonObject
                {
                    ["type"] = new JsonArray("object", "null"),
                    ["additionalProperties"] = false,
                    ["required"] = new JsonArray("code", "confidence", "evidence"),
                    ["properties"] = new JsonObject
                    {
                        ["code"] = new JsonObject { ["type"] = "string", ["enum"] = siteCodes },
                        ["confidence"] = new JsonObject { ["type"] = "number" },
                        ["evidence"] = new JsonObject { ["type"] = "string" },
                    },
                },
                ["questionnaireId"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["enum"] = formIds },
            },
        };
        var prompt = Fill(AssistPromptTexts.Classify, CaseValues(@case, new Dictionary<string, string>
        {
            ["sites"] = string.Join('\n', sites.Select(s => $"{s.Code} - {s.Title}")),
            ["forms"] = string.Join('\n', forms.Select(f => $"{f.QuestionnaireId} - {f.Name} - {string.Join(", ", f.BodySites)}")),
        }));
        return (prompt, schema);
    }

    public static (string Prompt, JsonObject Schema) FillForm(AssistCase @case, AssistForm form)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        var lines = new List<string>();
        foreach (var question in form.Questions)
        {
            properties[question.Id] = new JsonObject
            {
                ["type"] = new JsonArray("object", "null"),
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("value", "confidence", "evidence"),
                ["properties"] = new JsonObject
                {
                    ["value"] = ValueSchema(question),
                    ["confidence"] = new JsonObject { ["type"] = "number" },
                    ["evidence"] = new JsonObject { ["type"] = "string" },
                },
            };
            required.Add(question.Id);
            lines.Add($"{question.Id} - {Shown(question.Path)} - {TypeDescription(question)}{Condition(question, form)}");
        }

        var schema = new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["required"] = required, ["properties"] = properties };
        var prompt = Fill(AssistPromptTexts.Fill, CaseValues(@case, new Dictionary<string, string>
        {
            ["formname"] = form.Name,
            ["questions"] = string.Join('\n', lines),
        }));
        return (prompt, schema);
    }

    private static Dictionary<string, string> CaseValues(AssistCase @case, Dictionary<string, string> more)
    {
        more["title"] = @case.Title;
        more["subtitle"] = @case.Subtitle;
        more["casetype"] = @case.CaseType;
        more["text"] = @case.Text;
        return more;
    }

    // One pass over the template: a placeholder in a value (the case text may hold "{sites}") is never replaced again.
    private static string Fill(string template, Dictionary<string, string> values) =>
        Placeholder().Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);

    [GeneratedRegex(@"\{([a-z]+)\}")]
    private static partial Regex Placeholder();

    // A long path drops its first segment (the form's top group), as the evaluation does.
    private static string Shown(string path)
    {
        if (path.Length <= 70)
        {
            return path;
        }

        var cut = path.IndexOf(" > ", StringComparison.Ordinal);
        return cut < 0 ? path : path[(cut + 3)..];
    }

    private static JsonObject ValueSchema(AssistQuestion question)
    {
        switch (question.Type)
        {
            case "boolean":
                return new JsonObject { ["type"] = "boolean" };
            case "integer":
                return new JsonObject { ["type"] = "integer" };
            case "decimal":
                return new JsonObject { ["type"] = "number" };
            case "string" or "text" or "date":
                return new JsonObject { ["type"] = "string" };
            case "quantity":
                var properties = new JsonObject { ["number"] = new JsonObject { ["type"] = "number" } };
                var required = new JsonArray("number");
                if (question.Units.Count > 0)
                {
                    properties["unit"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(question.Units.Select(u => (JsonNode?)u.Code).ToArray()) };
                    required.Add("unit");
                }

                return new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["required"] = required, ["properties"] = properties };
            default:
                var one = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(question.Options.Select(o => (JsonNode?)o.Label).ToArray()) };
                return question.Repeats ? new JsonObject { ["type"] = "array", ["items"] = one } : one;
        }
    }

    private static string TypeDescription(AssistQuestion question)
    {
        if (question.Type == "quantity")
        {
            return question.Units.Count > 0 ? "quantity, units: " + string.Join(", ", question.Units.Select(u => u.Code)) : "quantity";
        }

        if (question.IsChoice)
        {
            var values = string.Join("; ", question.Options.Select(o => o.Display == o.Label ? o.Label : $"{o.Label} ({o.Display})"));
            return (question.Repeats ? "list, any of: " : "one of: ") + values;
        }

        return question.Type switch
        {
            "boolean" => "true/false",
            "integer" => "whole number",
            "decimal" => "number",
            "string" or "text" => "short text",
            "date" => "date yyyy-mm-dd",
            _ => question.Type,
        };
    }

    // The condition names the controlling question by its qN, the id the model knows (the evaluation prints the raw linkId).
    private static string Condition(AssistQuestion question, AssistForm form)
    {
        if (question.Enable.Count == 0)
        {
            return string.Empty;
        }

        var parts = question.Enable.Select(c =>
        {
            var controller = form.Questions.First(q => q.LinkId == c.LinkId).Id;
            return $"{controller} {c.Operator} {c.Expected ?? "?"}";
        });
        return $" [only if {string.Join(question.EnableAny ? " or " : "; ", parts)}]";
    }
}
