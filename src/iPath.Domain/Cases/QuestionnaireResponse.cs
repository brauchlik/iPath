using System.Text.Json;
using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// What a sender answered in a case's form: one row per case and questionnaire, linked to the questionnaire VERSION it was made
// on (a retired version stays readable). Json is untrusted text exactly as the client sent it, shown only through the UI's
// LhcForm and responseToText, never as HTML. A discard of the draft removes it with the case (cascade); the content import
// writes none.
public sealed class QuestionnaireResponse : AuditableEntity
{
    public const int MaxBytes = 256 * 1024;
    public const int MaxDepth = 32;

    private QuestionnaireResponse(Guid id, Guid caseId, Guid questionnaireId, Guid versionId, string json) : base(id)
    {
        CaseId = caseId;
        QuestionnaireId = questionnaireId;
        VersionId = versionId;
        Json = json;
    }

    public Guid CaseId { get; private set; }

    public Guid QuestionnaireId { get; private set; }

    public Guid VersionId { get; private set; }

    public string Json { get; private set; }

    // The text to store, or why it is refused: an object with resourceType "QuestionnaireResponse", size and depth capped.
    public static Result<string, Error> Validate(string? text, int maxBytes = MaxBytes)
    {
        if (string.IsNullOrWhiteSpace(text) || System.Text.Encoding.UTF8.GetByteCount(text) > maxBytes)
        {
            return CaseErrors.ResponseInvalid;
        }

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = MaxDepth });
            var root = document.RootElement;
            return root is { ValueKind: JsonValueKind.Object }
                && root.TryGetProperty("resourceType", out var type)
                && type.ValueKind == JsonValueKind.String
                && type.GetString() == "QuestionnaireResponse"
                ? text
                : CaseErrors.ResponseInvalid;
        }
        catch (JsonException)
        {
            return CaseErrors.ResponseInvalid;
        }
    }

    // K1b: whether any item (at any depth) carries an answer; the text of a comment may be empty only then.
    public static bool HasAnswers(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
            return AnyAnswer(document.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }

        static bool AnyAnswer(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("item", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && ((item.TryGetProperty("answer", out var answers) && answers.ValueKind == JsonValueKind.Array && answers.GetArrayLength() > 0) || AnyAnswer(item)))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static QuestionnaireResponse Create(Guid id, Guid caseId, Guid questionnaireId, Guid versionId, string json) =>
        new(id, caseId, questionnaireId, versionId, json);

    public void Replace(Guid versionId, string json)
    {
        VersionId = versionId;
        Json = json;
    }
}
