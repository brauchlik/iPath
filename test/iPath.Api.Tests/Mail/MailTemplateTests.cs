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

    // NOTIF5: the new-comment mail in each language: subject by the new-case rule, the commenter, the comment's text escaped line by line in the HTML and unchanged in the text,
    // exactly two links; no author: the neutral word; nothing in the subject: "New comment in <group>".
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("en", "New comment: A <b> & C · Breast (C50.4) · Histology", "Open the case", "A colleague commented")]
    [InlineData("de", "Neuer Kommentar: A <b> & C · Breast (C50.4) · Histology", "Fall öffnen", "Eine Kollegin oder ein Kollege hat")]
    [InlineData("fr", "Nouveau commentaire : A <b> & C · Breast (C50.4) · Histology", "Ouvrir le cas", "Un ou une collègue a commenté")]
    public async Task RenderAsync_NewComment_SubjectAuthorAndText_EscapedInHtml_UnchangedInText(string language, string subject, string openWords, string colleague)
    {
        var mail = new NewCommentMail("Group <g>", "Community & Co", "https://example.org/cases/1", "https://example.org/my/notification-settings", "Dr <i>Who</i>", "Breast", "Histology", "A <b> & C", "C50.4", "<script>alert(1)</script> & \"x\"\nsecond line");

        var rendered = await CreateRenderer().RenderAsync(NewCommentMail.TemplateName, language, System.Text.Json.JsonSerializer.Serialize(mail), Ct);

        rendered.Subject.Should().Be(subject);
        rendered.HtmlBody.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt; &amp; &quot;x&quot;").And.Contain("<br>").And.NotContain("<script").And.NotContain("<b>").And.NotContain("<i>");
        rendered.HtmlBody.Should().Contain("Dr &lt;i&gt;Who&lt;/i&gt;").And.Contain("Group &lt;g&gt;").And.Contain(openWords);
        System.Text.RegularExpressions.Regex.Matches(rendered.HtmlBody, "href=\"").Count.Should().Be(2);
        rendered.TextBody.Should().Contain("<script>alert(1)</script> & \"x\"\nsecond line\n\n" + openWords + ": https://example.org/cases/1").And.StartWith("Dr <i>Who</i>");

        var plain = await CreateRenderer().RenderAsync(NewCommentMail.TemplateName, language, System.Text.Json.JsonSerializer.Serialize(mail with { Author = null, Text = null, Title = null, BodySite = null, BodySiteCode = null, Material = null }), Ct);
        plain.Subject.Should().EndWith("Group <g>").And.NotContain("·");
        plain.TextBody.Should().StartWith(colleague).And.NotContain("script");
    }

    // NOTIF5: the comment's text for the mail: control and invisible characters gone, line breaks kept, cut at 1,500 characters with an ellipsis, never inside a surrogate pair.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void NewCommentText_CleansAndCuts()
    {
        NewCommentText.Of(null).Should().BeNull();
        NewCommentText.Of(" \u0007 ").Should().BeNull();
        NewCommentText.Of("one\r\ntwo\u202Ethree\u0000").Should().Be("one\ntwothree");
        var cut = NewCommentText.Of(string.Concat(Enumerable.Repeat("word ", 400)))!;
        cut.Length.Should().BeLessThanOrEqualTo(NewCommentText.MaxLength);
        cut.Should().EndWith("word…");
        var emoji = NewCommentText.Of(new string('x', NewCommentText.MaxLength - 2) + "\U0001F600\U0001F600")!;
        emoji.Should().EndWith("…");
        char.IsHighSurrogate(emoji[^2]).Should().BeFalse();
        NewCommentText.Of(new string('y', NewCommentText.MaxLength))!.Length.Should().Be(NewCommentText.MaxLength, "a text of exactly the limit is not cut");
    }

    private static RazorMailRenderer CreateRenderer() =>
        new(new ServiceCollection().BuildServiceProvider(), NullLoggerFactory.Instance);
}
