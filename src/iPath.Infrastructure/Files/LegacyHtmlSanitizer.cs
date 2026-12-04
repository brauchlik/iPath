using AngleSharp.Dom;
using Ganss.Xss;
using iPath.Application.Files;

namespace iPath.Infrastructure.Files;

// HtmlSanitizer (MIT) with the maintainer's allow-list for the old iPath's descriptions (P1d): paragraphs, line breaks, bold,
// italic, underline, lists and links. div stays as a paragraph (a deliberate addition: the rich-text editor wrote one div
// per line, and removing them would run the lines together). A tag outside the list goes and its text stays (span, font,
// tables, headings), except the tags whose content is code or an embedded document, which go with their content.
// Links keep http and https only; an anchor without such an address is unwrapped to its text. Every link opens in a new
// tab without opener or referrer, and its title is its host: target, rel and title are always set here, never taken from
// the input.
public sealed class LegacyHtmlSanitizer : ILegacyHtmlSanitizer
{
    public static readonly IReadOnlyList<string> Tags = ["p", "div", "br", "b", "strong", "i", "em", "u", "ul", "ol", "li", "a"];

    public const string LinkRel = "noopener noreferrer";

    private static readonly HashSet<string> RemovedWithContent = new(
        ["script", "style", "iframe", "object", "embed", "noscript", "template", "frameset", "frame", "applet", "xml", "head", "title"],
        StringComparer.OrdinalIgnoreCase);

    private readonly HtmlSanitizer _sanitizer = Create();

    public string Sanitize(string html) => _sanitizer.Sanitize(html);

    private static HtmlSanitizer Create()
    {
        var options = new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(Tags, StringComparer.OrdinalIgnoreCase),
            AllowedAttributes = new HashSet<string>(["href"], StringComparer.OrdinalIgnoreCase),
            AllowedSchemes = new HashSet<string>(["http", "https"], StringComparer.OrdinalIgnoreCase),
            UriAttributes = new HashSet<string>(["href"], StringComparer.OrdinalIgnoreCase),
            AllowedCssProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            AllowedAtRules = new HashSet<AngleSharp.Css.Dom.CssRuleType>(),
        };
        var sanitizer = new HtmlSanitizer(options) { KeepChildNodes = true };
        sanitizer.RemovingTag += (_, e) =>
        {
            if (RemovedWithContent.Contains(e.Tag.LocalName))
            {
                e.Tag.Remove();
                e.Cancel = true;
            }
        };
        sanitizer.PostProcessDom += (_, e) =>
        {
            foreach (var anchor in e.Document.QuerySelectorAll("a").ToList())
            {
                Link(anchor);
            }
        };
        return sanitizer;
    }

    private static void Link(IElement anchor)
    {
        if (!Uri.TryCreate(anchor.GetAttribute("href"), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            Unwrap(anchor);
            return;
        }

        anchor.SetAttribute("href", uri.AbsoluteUri);
        anchor.SetAttribute("target", "_blank");
        anchor.SetAttribute("rel", LinkRel);
        anchor.SetAttribute("title", uri.IdnHost);
    }

    private static void Unwrap(IElement element)
    {
        var parent = element.Parent;
        if (parent is null)
        {
            return;
        }

        while (element.FirstChild is { } child)
        {
            parent.InsertBefore(child, element);
        }

        element.Remove();
    }
}
