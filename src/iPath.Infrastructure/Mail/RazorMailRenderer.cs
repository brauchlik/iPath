using System.Net;
using System.Text.Json;
using iPath.Application.Mail;
using iPath.Infrastructure.Mail.Templates;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Mail;

public sealed class RazorMailRenderer(IServiceProvider services, ILoggerFactory loggerFactory) : IMailRenderer
{
    public static readonly IReadOnlyDictionary<(string Name, string Language), Type> Templates = typeof(MailTemplate<>).Assembly
        .GetTypes()
        .Where(t => t is { IsAbstract: false, Namespace: not null } && TemplateBaseOf(t) is not null)
        .ToDictionary(t => (t.Name, LanguageOf(t)));

    public async Task<RenderedMail> RenderAsync(string templateName, string language, string model, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var template = FindTemplate(templateName, language);
        var modelValue = JsonSerializer.Deserialize(model, ModelTypeOf(template))
            ?? throw new InvalidOperationException($"Mail template '{templateName}' got an empty model.");

        await using var renderer = new HtmlRenderer(services, loggerFactory);
        var subject = WebUtility.HtmlDecode(await RenderPartAsync(renderer, template, modelValue, MailPart.Subject)).Trim();
        var html = await RenderPartAsync(renderer, template, modelValue, MailPart.Html);
        // A template's line breaks depend on how the file was checked out; MimeKit writes CRLF on the wire anyway.
        var text = WebUtility.HtmlDecode(await RenderPartAsync(renderer, template, modelValue, MailPart.Text)).ReplaceLineEndings("\n").Trim();
        return new RenderedMail(subject, html.Trim(), text);
    }

    public static Type ModelTypeOf(Type template) => TemplateBaseOf(template)!.GetGenericArguments()[0];

    private static Type? TemplateBaseOf(Type type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(MailTemplate<>))
            {
                return current;
            }
        }

        return null;
    }

    // English is the only language for now, and the fallback for a language without its own template.
    private static Type FindTemplate(string templateName, string language) =>
        Templates.GetValueOrDefault((templateName, language))
        ?? Templates.GetValueOrDefault((templateName, MailLanguages.English))
        ?? throw new InvalidOperationException($"No mail template '{templateName}' for language '{language}'.");

    private static string LanguageOf(Type template) => template.Namespace![(template.Namespace!.LastIndexOf('.') + 1)..].ToLowerInvariant();

    private static Task<string> RenderPartAsync(HtmlRenderer renderer, Type template, object model, MailPart part) =>
        renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(MailTemplate<>.Model)] = model,
                [nameof(MailTemplate<>.Part)] = part,
            });
            var output = await renderer.RenderComponentAsync(template, parameters);
            return output.ToHtmlString();
        });
}
