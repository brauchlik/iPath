using System.Text.Json.Nodes;

namespace iPath.Application.CaseAssist;

// The validated values as a FHIR QuestionnaireResponse: only the filled items, answered items inside the group items of the form, the shape
// the wizard's response sanitizer accepts. No question text is copied into it.
internal static class AssistResponse
{
    public static JsonObject? Build(AssistForm form, IReadOnlyDictionary<string, JsonNode> answers)
    {
        var root = new JsonArray();
        var groups = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        foreach (var question in form.Questions.Where(q => answers.ContainsKey(q.LinkId)))
        {
            var parent = root;
            var key = string.Empty;
            foreach (var group in question.Ancestors)
            {
                key += "/" + group;
                if (!groups.TryGetValue(key, out var children))
                {
                    children = [];
                    parent.Add(new JsonObject { ["linkId"] = group, ["item"] = children });
                    groups[key] = children;
                }

                parent = children;
            }

            parent.Add(new JsonObject { ["linkId"] = question.LinkId, ["answer"] = Answers(question, answers[question.LinkId]) });
        }

        return root.Count == 0
            ? null
            : new JsonObject { ["resourceType"] = "QuestionnaireResponse", ["status"] = "in-progress", ["item"] = root };
    }

    private static JsonArray Answers(AssistQuestion question, JsonNode value)
    {
        var list = new JsonArray();
        switch (question.Type)
        {
            case "boolean":
                list.Add(new JsonObject { ["valueBoolean"] = value.GetValue<bool>() });
                break;
            case "integer":
                list.Add(new JsonObject { ["valueInteger"] = value.GetValue<long>() });
                break;
            case "decimal":
                list.Add(new JsonObject { ["valueDecimal"] = value.GetValue<double>() });
                break;
            case "string" or "text":
                list.Add(new JsonObject { ["valueString"] = value.GetValue<string>() });
                break;
            case "date":
                list.Add(new JsonObject { ["valueDate"] = value.GetValue<string>() });
                break;
            case "quantity":
                list.Add(new JsonObject { ["valueQuantity"] = Quantity(question, (JsonObject)value) });
                break;
            default:
                var labels = value is JsonArray many ? many.Select(l => l!.GetValue<string>()) : [value.GetValue<string>()];
                foreach (var label in labels)
                {
                    list.Add(question.Options.First(o => o.Label == label).Answer.DeepClone());
                }

                break;
        }

        return list;
    }

    private static JsonObject Quantity(AssistQuestion question, JsonObject value)
    {
        var quantity = new JsonObject { ["value"] = value["number"]!.GetValue<double>() };
        if (value["unit"]?.GetValue<string>() is { } unit && question.Units.FirstOrDefault(u => u.Code == unit) is { } match)
        {
            var display = match.Coding?["display"]?.GetValue<string>();
            quantity["unit"] = string.IsNullOrEmpty(display) ? unit : display;
            if (match.Coding?["system"]?.GetValue<string>() is { } system)
            {
                quantity["system"] = system;
            }

            quantity["code"] = unit;
        }

        return quantity;
    }
}
