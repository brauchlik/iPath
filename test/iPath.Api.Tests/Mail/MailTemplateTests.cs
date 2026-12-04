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

    private static RazorMailRenderer CreateRenderer() =>
        new(new ServiceCollection().BuildServiceProvider(), NullLoggerFactory.Instance);
}
