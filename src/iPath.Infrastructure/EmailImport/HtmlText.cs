using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace iPath.Infrastructure.EmailImport;

// The text of an HTML mail body: tags, scripts, styles and the head are dropped; paragraphs, lists and line breaks stay as lines. The parser loads nothing: no
// image, style sheet or script is fetched, and nothing is run.
internal static class HtmlText
{
    private static readonly HashSet<string> Dropped = new(["script", "style", "head", "title", "noscript", "template", "iframe", "object", "embed", "svg", "applet"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Blocks = new(["p", "div", "ul", "ol", "li", "table", "tr", "blockquote", "pre", "h1", "h2", "h3", "h4", "h5", "h6", "section", "article", "header", "footer", "hr"], StringComparer.OrdinalIgnoreCase);

    public static string From(string html)
    {
        var body = new HtmlParser().ParseDocument(html).Body;
        var text = new StringBuilder();
        if (body is not null)
        {
            Walk(body, text);
        }

        var lines = text.ToString().Split('\n').Select(l => l.Trim()).ToList();
        var result = new StringBuilder();
        var blank = 0;
        foreach (var line in lines)
        {
            blank = line.Length == 0 ? blank + 1 : 0;
            if (blank <= 1)
            {
                result.Append(line).Append('\n');
            }
        }

        return result.ToString().Trim();
    }

    private static void Walk(INode node, StringBuilder text)
    {
        foreach (var child in node.ChildNodes)
        {
            switch (child)
            {
                case IText run:
                    text.Append(System.Text.RegularExpressions.Regex.Replace(run.Data, @"[ \t\r\n ]+", " "));
                    break;
                case IElement element when Dropped.Contains(element.LocalName):
                    break;
                case IElement { LocalName: "br" }:
                    text.Append('\n');
                    break;
                case IElement element:
                    var block = Blocks.Contains(element.LocalName);
                    if (block)
                    {
                        text.Append('\n');
                    }

                    if (element.LocalName == "li")
                    {
                        text.Append("- ");
                    }

                    Walk(element, text);
                    if (block)
                    {
                        text.Append('\n');
                    }

                    break;
            }
        }
    }
}
