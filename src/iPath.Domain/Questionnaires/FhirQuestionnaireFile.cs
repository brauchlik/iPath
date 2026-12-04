using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using iPath.Domain.Common;

namespace iPath.Domain.Questionnaires;

// An uploaded FHIR R4 Questionnaire after validation. The file is untrusted: a size cap and a nesting limit bound what the
// parser reads, and a repeated property name is refused (other parsers would read it differently). A valid id is lower case
// always: it is normalised here, and the Json is rewritten when that changed it. Json is otherwise the text as uploaded.
public sealed partial class FhirQuestionnaireFile
{
    public const int MaxDepth = 64;

    private readonly JsonObject _root;

    private FhirQuestionnaireFile(JsonObject root, string json, string uploadedId, string id, string? title, int itemCount)
    {
        _root = root;
        Json = json;
        UploadedId = uploadedId;
        Id = id;
        Title = title;
        ItemCount = itemCount;
    }

    public string Json { get; }

    // The id as the uploaded file spelled it; Id is the normalised (and perhaps overridden) one the Json carries.
    public string UploadedId { get; }

    // Not necessarily valid: Questionnaire.Create and AddVersion decide, because a valid override can replace it.
    public string Id { get; }

    public bool IdRewritten => Id != UploadedId;

    public string? Title { get; }

    public int ItemCount { get; }

    // Only A-Z fold, so a non-ASCII look-alike (the Kelvin sign) stays and fails IsValidId.
    public static string Normalize(string id)
    {
        var trimmed = id.Trim();
        return string.Create(trimmed.Length, trimmed, static (span, source) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = source[i] is >= 'A' and <= 'Z' ? (char)(source[i] + 32) : source[i];
            }
        });
    }

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public static Result<FhirQuestionnaireFile, Error> Parse(byte[] bytes, long maxBytes)
    {
        if (bytes.Length == 0)
        {
            return QuestionnaireErrors.FileRequired;
        }

        if (bytes.Length > maxBytes)
        {
            return QuestionnaireErrors.TooLarge(maxBytes);
        }

        string text;
        JsonNode? node;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿');
            node = JsonNode.Parse(text, null, new JsonDocumentOptions { MaxDepth = MaxDepth, AllowDuplicateProperties = false });
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return QuestionnaireErrors.NotJson;
        }

        if (node is not JsonObject root)
        {
            return QuestionnaireErrors.NotAQuestionnaire;
        }

        if (root["resourceType"] is not JsonValue type || !type.TryGetValue<string>(out var resourceType) || resourceType != "Questionnaire")
        {
            return QuestionnaireErrors.NotAQuestionnaire;
        }

        if (root["id"] is not JsonValue idValue || !idValue.TryGetValue<string>(out var id) || string.IsNullOrWhiteSpace(id))
        {
            return QuestionnaireErrors.IdMissing;
        }

        var normalized = Normalize(id);
        if (root["item"] is not JsonArray items)
        {
            return QuestionnaireErrors.ItemMissing;
        }

        var title = root["title"] is JsonValue titleValue && titleValue.TryGetValue<string>(out var t) && !string.IsNullOrWhiteSpace(t) ? t.Trim() : null;
        var file = new FhirQuestionnaireFile(root, text, id, id, title, CountItems(items));
        return normalized == id || !IsValidId(normalized) ? file : file.WithId(normalized);
    }

    public FhirQuestionnaireFile WithId(string id)
    {
        var copy = (JsonObject)_root.DeepClone();
        copy["id"] = id;
        return new FhirQuestionnaireFile(copy, copy.ToJsonString(), UploadedId, id, Title, ItemCount);
    }

    private static int CountItems(JsonArray items)
    {
        var count = 0;
        foreach (var item in items)
        {
            if (item is not JsonObject obj)
            {
                continue;
            }

            count++;
            if (obj["item"] is JsonArray children)
            {
                count += CountItems(children);
            }
        }

        return count;
    }

    [GeneratedRegex("^[a-z0-9.-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
