using System.Text.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Mail;
using iPath.Domain.Questionnaires;

namespace iPath.Api.Tests.Mail;

// NOTIF4: the new-case mail reads a case's forms with ResponseText, a C# version of the case page's text rules. test/fixtures/case-text/parity.json holds inputs and the outputs of
// the page's TypeScript (ui/tests/unit/responseTextParity.test.ts checks the same file against it), so the mail says what the page says. Break check: change a rule on one side.
public sealed class ResponseTextParityTests
{
    private static readonly string FixturePath = Path.Combine(RepositoryPaths.Root, "test", "fixtures", "case-text", "parity.json");

    [Fact(Timeout = 120_000)]
    public void FormText_EveryFixtureCase_EqualsWhatThePageProduces()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(FixturePath), new JsonDocumentOptions { MaxDepth = 1024 });
        var cases = document.RootElement.GetProperty("cases").EnumerateArray().ToList();
        cases.Should().HaveCountGreaterThan(20);
        var failures = new List<string>();
        foreach (var c in cases)
        {
            var name = c.GetProperty("name").GetString()!;
            var expected = c.GetProperty("expected");
            var language = c.GetProperty("language").GetString()!;
            var response = c.GetProperty("rawResponse").ValueKind == JsonValueKind.String ? c.GetProperty("rawResponse").GetString()! : c.GetProperty("response").GetRawText();
            var templates = c.GetProperty("templates").EnumerateArray()
                .Select(t => new QuestionnaireTextTemplate { Language = t.GetProperty("language").GetString()!, Text = t.GetProperty("text").GetString()! })
                .ToList();
            var result = ResponseText.FormText(
                c.GetProperty("questionnaire").GetRawText(),
                response,
                Enum.Parse<QuestionnaireTextMode>(c.GetProperty("mode").GetString()!),
                templates,
                language,
                TextWords.For(language));

            Check(failures, name, "text", expected.GetProperty("text").GetString(), result.Text);
            Check(failures, name, "mode", expected.GetProperty("mode").GetString(), result.Mode.ToString());
            Check(failures, name, "count", expected.GetProperty("count").GetInt32().ToString(), result.Count.ToString());
            Check(failures, name, "groups", Groups(expected.GetProperty("groups").EnumerateArray().Select(g => (
                g.GetProperty("group").ValueKind == JsonValueKind.String ? g.GetProperty("group").GetString() : null,
                g.GetProperty("rows").EnumerateArray().Select(r => $"{r.GetProperty("question").GetString()}={r.GetProperty("answer").GetString()}")))),
                Groups(result.Groups.Select(g => (g.Group, g.Rows.Select(r => $"{r.Question}={r.Answer}")))));
        }

        failures.Should().BeEmpty("the server's text must equal the page's text for every fixture case:\n" + string.Join("\n", failures));
    }

    [Fact(Timeout = 120_000)]
    public void Words_AreTheLocaleFilesWordsOfThePage()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(FixturePath), new JsonDocumentOptions { MaxDepth = 1024 });
        var words = document.RootElement.GetProperty("words");
        foreach (var language in new[] { "en", "de", "fr" })
        {
            var expected = words.GetProperty(language);
            TextWords.For(language).Should().Be(new TextWords(
                expected.GetProperty("yes").GetString()!,
                expected.GetProperty("no").GetString()!,
                expected.GetProperty("attachment").GetString()!), language);
        }
    }

    private static string Groups(IEnumerable<(string? Group, IEnumerable<string> Rows)> groups) =>
        string.Join(" || ", groups.Select(g => $"[{g.Group ?? "<none>"}] {string.Join(" | ", g.Rows)}"));

    private static void Check(List<string> failures, string name, string what, string? expected, string actual)
    {
        if (expected != actual)
        {
            failures.Add($"{name}: {what}\n  page:   {expected}\n  server: {actual}");
        }
    }
}
