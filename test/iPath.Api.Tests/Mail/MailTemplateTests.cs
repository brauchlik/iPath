using iPath.Application.Mail;
using iPath.Infrastructure.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace iPath.Api.Tests.Mail;

public sealed class MailTemplateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A new language must need only new template files, so every mail model needs its English fallback, and the
    // template must take that model.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Templates_EveryMailModel_HasEnglishTemplateTakingThatModel()
    {
        var models = typeof(IMailModel).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && t.IsAssignableTo(typeof(IMailModel)))
            .ToList();

        models.Should().NotBeEmpty();
        foreach (var model in models)
        {
            var name = (string)model.GetProperty(nameof(IMailModel.TemplateName))!.GetValue(null)!;
            RazorMailRenderer.Templates.Should().ContainKey((name, MailLanguages.English), $"{model.Name} needs an English template");
            RazorMailRenderer.ModelTypeOf(RazorMailRenderer.Templates[(name, MailLanguages.English)]).Should().Be(model);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RenderAsync_LanguageWithoutTemplate_FallsBackToEnglish()
    {
        var model = System.Text.Json.JsonSerializer.Serialize(new TestMailModel("Ann", "Hi"));

        var rendered = await CreateRenderer().RenderAsync(TestMailModel.TemplateName, "de", model, Ct);

        rendered.Subject.Should().Be("iPath test mail");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RenderAsync_ModelWithMarkup_EncodesItInHtmlAndKeepsItInText()
    {
        var model = System.Text.Json.JsonSerializer.Serialize(new TestMailModel("<b>Ann</b>", "a < b & c"));

        var rendered = await CreateRenderer().RenderAsync(TestMailModel.TemplateName, MailLanguages.English, model, Ct);

        rendered.HtmlBody.Should().Contain("Hello &lt;b&gt;Ann&lt;/b&gt;").And.Contain("a &lt; b &amp; c").And.NotContain("<b>Ann</b>");
        rendered.TextBody.Should().Be("Hello <b>Ann</b>\n\na < b & c\n\nThis is a test mail from iPath.");
    }

    // NOTIF4: the new-case template in every language: the subject from the parts, the content as escaped lines in the HTML part and unchanged in the text part, no markup of
    // the case in the HTML, no link but the case and the settings; a row queued before NOTIF4 (only the old fields) renders as it did.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("en", "New case: A <b> & C · Breast (C50.4) · Histology", "Open the case")]
    [InlineData("de", "Neuer Fall: A <b> & C · Breast (C50.4) · Histology", "Fall öffnen")]
    [InlineData("fr", "Nouveau cas : A <b> & C · Breast (C50.4) · Histology", "Ouvrir le cas")]
    public async Task RenderAsync_NewCase_SubjectAndContent_EscapedInHtml_UnchangedInText(string language, string subject, string openWords)
    {
        var mail = new NewCaseMail("Group <g>", "Community & Co", "https://example.org/cases/1", "https://example.org/my/notification-settings", "Breast", "Histology", "A <b> & C", "C50.4", "Body site: Breast (C50.4)\n\n<script>alert(1)</script> & \"x\"\nsecond line");

        var rendered = await CreateRenderer().RenderAsync(NewCaseMail.TemplateName, language, System.Text.Json.JsonSerializer.Serialize(mail), Ct);

        rendered.Subject.Should().Be(subject);
        rendered.HtmlBody.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt; &amp; &quot;x&quot;").And.Contain("<br>").And.NotContain("<script").And.NotContain("<b>");
        rendered.HtmlBody.Should().Contain("Group &lt;g&gt;").And.Contain(openWords);
        System.Text.RegularExpressions.Regex.Matches(rendered.HtmlBody, "href=\"").Count.Should().Be(2);
        rendered.TextBody.Should().Contain("Body site: Breast (C50.4)\n\n<script>alert(1)</script> & \"x\"\nsecond line\n\n" + openWords + ": https://example.org/cases/1");
        rendered.TextBody.Should().Contain("Group <g>");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RenderAsync_NewCase_RowFromBeforeNotif4_RendersAsItDid()
    {
        const string old = """{"GroupName":"Sample group","CommunityName":"Sample community","Link":"https://example.org/cases/1","SettingsLink":"https://example.org/my/notification-settings","BodySite":"Breast","Material":"Biopsy"}""";

        var rendered = await CreateRenderer().RenderAsync(NewCaseMail.TemplateName, "en", old, Ct);

        rendered.Subject.Should().Be("New case: Breast · Biopsy");
        rendered.TextBody.Should().StartWith("A new case was published in the group Sample group (Sample community).\n\nOpen the case: https://example.org/cases/1");
        var none = await CreateRenderer().RenderAsync(NewCaseMail.TemplateName, "en", old.Replace("\"Breast\"", "null").Replace("\"Biopsy\"", "null"), Ct);
        none.Subject.Should().Be("New case in Sample group");
    }

    private static RazorMailRenderer CreateRenderer() =>
        new(new ServiceCollection().BuildServiceProvider(), NullLoggerFactory.Instance);
}
