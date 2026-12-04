using System.Text;
using System.Text.Json.Nodes;
using iPath.Domain.Questionnaires;

namespace iPath.Api.Tests.Infrastructure;

// Synthetic FHIR R4 Questionnaire files, generated here; nothing is read from disk.
public static class TestQuestionnaires
{
    public static string NewId(string prefix = "q") => $"{prefix}-{Guid.NewGuid():N}";

    // Items: top-level items, each with one nested child, so the computed count is twice Items.
    public static JsonObject Resource(string id, string? title = "Synthetic form", int items = 2)
    {
        var list = new JsonArray();
        for (var i = 0; i < items; i++)
        {
            list.Add(new JsonObject
            {
                ["linkId"] = $"g{i}",
                ["text"] = $"Group {i}",
                ["type"] = "group",
                ["item"] = new JsonArray(new JsonObject { ["linkId"] = $"g{i}.q", ["text"] = $"Question {i}", ["type"] = "string" }),
            });
        }

        var resource = new JsonObject { ["resourceType"] = "Questionnaire", ["id"] = id, ["status"] = "draft" };
        if (title is not null)
        {
            resource["title"] = title;
        }

        resource["item"] = list;
        return resource;
    }

    public static byte[] Fhir(string id, string? title = "Synthetic form", int items = 2) =>
        Encoding.UTF8.GetBytes(Resource(id, title, items).ToJsonString());

    public static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    public static byte[] Nested(int depth)
    {
        var text = new StringBuilder("{\"resourceType\":\"Questionnaire\",\"id\":\"deep\",\"item\":[],\"x\":");
        for (var i = 0; i < depth; i++)
        {
            text.Append("{\"a\":");
        }

        text.Append('1').Append('}', depth + 1);
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    public static byte[] Padded(long totalBytes)
    {
        var head = "{\"resourceType\":\"Questionnaire\",\"id\":\"padded\",\"item\":[],\"pad\":\"";
        var tail = "\"}";
        return Encoding.UTF8.GetBytes(head + new string('a', (int)(totalBytes - head.Length - tail.Length)) + tail);
    }

    public static MultipartFormDataContent Upload(byte[] bytes, string fileName = "form.json")
    {
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", fileName);
        return form;
    }

    public static Task LinkToCommunityAsync(
        ApiFactory factory,
        Guid communityId,
        Guid questionnaireId,
        QuestionnaireUsage usage,
        CancellationToken ct,
        int priority = 0,
        string[]? bodySiteFilter = null) =>
        factory.SaveAsync(
            db => db.CommunityQuestionnaireLinks.Add(
                CommunityQuestionnaireLink.Create(Guid.CreateVersion7(), communityId, usage, new CheckedLink(questionnaireId, priority, bodySiteFilter))),
            ct);

    public static Task LinkToGroupAsync(
        ApiFactory factory,
        Guid groupId,
        Guid questionnaireId,
        QuestionnaireUsage usage,
        CancellationToken ct,
        int priority = 0) =>
        factory.SaveAsync(
            db => db.GroupQuestionnaireLinks.Add(
                GroupQuestionnaireLink.Create(Guid.CreateVersion7(), groupId, usage, new CheckedLink(questionnaireId, priority, null))),
            ct);

    public static async Task<Guid> SeedAsync(ApiFactory factory, string fhirId, CancellationToken ct)
    {
        var file = FhirQuestionnaireFile.Parse(Fhir(fhirId), 1024 * 1024).Value;
        var created = Questionnaire.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            file,
            null,
            null,
            QuestionnaireUsage.CaseDescription,
            "seed.json",
            factory.Time.GetUtcNow()).Value;
        await factory.SaveAsync(
            db =>
            {
                db.Questionnaires.Add(created.Questionnaire);
                db.QuestionnaireVersions.Add(created.Version);
            },
            ct);
        return created.Questionnaire.Id;
    }
}
