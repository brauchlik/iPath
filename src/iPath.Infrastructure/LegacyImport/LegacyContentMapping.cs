using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Infrastructure.LegacyImport;

public sealed record LegacyImageFields(string? FileName, string? OriginalName, string? ContentType);

public sealed record LegacyFileFields(string OriginalFileName, string ContentType, string? Description);

// The rules that turn legacy content into iPath's, one function per decision (the maintainer's answers of 2026-10-31), so a
// changed answer is a change in one place. Status bits from object.module.php (1 public, 2 deleted, 16 hidden),
// user.module.php (group member 4 = moderator) and annotation.module.php (2 deleted, 4 object deleted).
public static partial class LegacyContentMapping
{
    public const int ObjectDeleted = 2;
    public const int ObjectHidden = 16;
    public const int GroupModerator = 4;
    public const int AnnotationDeleted = 2;
    public const int AnnotationOfDeletedObject = 4;

    public const string UntitledCase = "(no title)";
    public const string UntitledFolder = "(folder)";

    private static readonly Dictionary<string, string> TypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".jpe"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".bmp"] = "image/bmp",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
        [".webp"] = "image/webp",
    };

    // Only types whose name fits the content type column (the Office XML types do not and stay neutral).
    private static readonly Dictionary<string, string> FileTypesByExtension = new(TypesByExtension, StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".htm"] = "text/html",
        [".html"] = "text/html",
        [".doc"] = "application/msword",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".xls"] = "application/vnd.ms-excel",
        [".zip"] = "application/zip",
        [".gz"] = "application/gzip",
        [".mp4"] = "video/mp4",
    };

    // Decision 1: deleted objects are not imported; hidden (16) becomes Unpublished; everything else Published. The old
    // "public" bit has no meaning in iPath and is dropped.
    public static bool IsDeleted(int status) => (status & ObjectDeleted) != 0;

    public static CaseState CaseStateOf(int status) => IsHidden(status) ? CaseState.Unpublished : CaseState.Published;

    // P1b fix round, decision 3: a hidden folder or image inside a case is not imported (a hidden folder takes its
    // contents with it); only a case itself can be Unpublished.
    public static bool SkipsHiddenChild(int status) => IsHidden(status);

    private static bool IsHidden(int status) => (status & ObjectHidden) != 0;

    // Legacy moderators were members as well; both rows are imported.
    public static bool IsModerator(int memberStatus) => (memberStatus & GroupModerator) != 0;

    public static bool IsDeletedAnnotation(int status) => (status & (AnnotationDeleted | AnnotationOfDeletedObject)) != 0;

    // The iPath 0.4 migration (ipath04_to_ipath2.php) wrote the comment's date into status, which MySQL kept as the
    // year (2001 to 2005 in the real database, always the year of "entered"): such a status carries no bits.
    public static int AnnotationStatusOf(int status, DateTime? entered) => entered is { } date && status == date.Year ? 0 : status;

    // The payload's elements by name, first occurrence (as the PHP code read them: getElementsByTagName(key)->item(0)),
    // with PHP's stripslashes applied as getDataVal did.
    public static Dictionary<string, string> Fields(int legacyId, LegacyText data, List<LegacyProblem> problems)
    {
        var xml = LegacyUserMapping.Decode(legacyId, "data", data, problems);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return fields;
        }

        try
        {
            foreach (var element in XDocument.Parse(xml).Root?.Descendants() ?? [])
            {
                fields.TryAdd(element.Name.LocalName, StripSlashes(element.Value));
                if (element.Attribute("html") is not null)
                {
                    fields.TryAdd(HtmlMarker(element.Name.LocalName), string.Empty);
                }
            }
        }
        catch (XmlException)
        {
            problems.Add(new LegacyProblem(legacyId, "data", LegacyProblemKinds.NotXml));
            foreach (Match match in ElementPattern().Matches(xml))
            {
                var value = match.Groups["value"].Value;
                var cdata = CdataPattern().Match(value);
                fields.TryAdd(match.Groups["name"].Value, StripSlashes(cdata.Success ? cdata.Groups["text"].Value : WebUtility.HtmlDecode(value)));
            }
        }

        return fields;
    }

    // Title and accession no. are the admin fields. The description is legacy HTML (served sanitised) when it holds
    // HTML, else plain text; the subtitle is its own field (SUB1). The old free-text "type" goes to
    // LegacyType, never to CaseType (P1d: its values are session and series numbers as often as types).
    public static (CaseValues Values, LegacyCaseFields Legacy) CaseValuesOf(int legacyId, Dictionary<string, string> fields, List<LegacyProblem> problems)
    {
        var title = Limit(legacyId, "title", Text(fields, "title"), Case.TitleMaxLength, problems);
        if (title is null)
        {
            problems.Add(new LegacyProblem(legacyId, "title", "Missing"));
        }

        var (description, format) = DescriptionOf(fields);
        var values = new CaseValues(
            title ?? UntitledCase,
            Limit(legacyId, "specimen_code", Text(fields, "specimen_code"), Case.AccessionNoMaxLength, problems),
            description is null ? null : Limit(legacyId, "description", description, Case.DescriptionMaxLength, problems),
            format,
            null,
            null,
            SubtitleOf(legacyId, Text(fields, "subtitle"), problems));
        var legacy = new LegacyCaseFields(
            Limit(legacyId, "type", Text(fields, "type"), Case.LegacyTypeMaxLength, problems),
            PhpTruthy(Text(fields, "option_hidecomments")),
            PhpTruthy(Text(fields, "option_allowadd")));
        return (values, legacy);
    }

    // Line breaks in the legacy subtitle become single spaces (reported as LineBreaksCollapsed); beyond the limit it is cut like any other field.
    private static string? SubtitleOf(int legacyId, string? subtitle, List<LegacyProblem> problems)
    {
        if (subtitle is null)
        {
            return null;
        }

        if (AnyLineBreakPattern().IsMatch(subtitle))
        {
            subtitle = string.Join(' ', AnyLineBreakPattern().Split(subtitle).Select(line => line.Trim()).Where(line => line.Length > 0));
            problems.Add(new LegacyProblem(legacyId, "subtitle", LegacyProblemKinds.LineBreaksCollapsed));
        }

        return Limit(legacyId, "subtitle", subtitle, Case.SubtitleMaxLength, problems);
    }

    // P1d, the maintainer's finding 1: the legacy data holds both kinds (newer cases come from a rich-text editor). HTML when the
    // element carries the "html" attribute (the PHP view's marker) or the text holds a complete tag of an HTML element
    // (a fixed list of names, never just a "<"); otherwise plain text with its line breaks.
    public static (string? Text, DescriptionFormat Format) DescriptionOf(Dictionary<string, string> fields)
    {
        var description = Text(fields, "description");
        if (description is null)
        {
            return (null, DescriptionFormat.Plain);
        }

        return fields.ContainsKey(HtmlMarker("description")) || LooksLikeHtml(description)
            ? (description, DescriptionFormat.LegacyHtml)
            : (LineBreakPattern().Replace(description, "\n"), DescriptionFormat.Plain);
    }

    public static bool LooksLikeHtml(string text) => HtmlTagPattern().IsMatch(text);

    // P1d fix round: the PHP view tests option_hidecomments "== 1", the real data holds only 0 and 1 (and absent), so
    // truthiness gives the same; an odd value then hides rather than shows.
    // PHP's truthiness of a string: anything but "" and "0".
    private static bool PhpTruthy(string? value) => value is not (null or "0");

    public static (string Title, string? Description) FolderOf(int legacyId, Dictionary<string, string> fields, List<LegacyProblem> problems) =>
        (Limit(legacyId, "title", Text(fields, "title"), CaseDocument.TitleMaxLength, problems) ?? UntitledFolder,
            Limit(legacyId, "description", Text(fields, "description"), CaseDocument.DescriptionMaxLength, problems));

    // Legacy dotslide (modules/dotslide): title and slideurl; the address is checked by CaseDocument.ExternalSlide.
    public static (string? Title, string? Url) ExternalSlideOf(int legacyId, Dictionary<string, string> fields, List<LegacyProblem> problems) =>
        (Limit(legacyId, "title", Text(fields, "title"), CaseDocument.TitleMaxLength, problems), Text(fields, "slideurl"));

    public static string? GroupRootFolderTitle(Dictionary<string, string> fields) => Text(fields, "title");

    // I1: a group's description is the "purpose" of its legacy info document, in full: line breaks kept, white space within
    // a line made single spaces, each line and the whole trimmed; cut only beyond the group's limit.
    public static string? GroupDescriptionOf(int legacyId, LegacyText info, List<LegacyProblem> problems)
    {
        if (Text(Fields(legacyId, info, problems), "purpose") is not { } purpose)
        {
            return null;
        }

        var lines = LineBreakPattern().Split(purpose).Select(line => WhiteSpacePattern().Replace(line, " ").Trim());
        return Limit(legacyId, "purpose", string.Join('\n', lines).Trim(), iPath.Domain.Groups.Group.DescriptionMaxLength, problems);
    }

    [GeneratedRegex(@"[^\S\n]+")]
    private static partial Regex WhiteSpacePattern();

    public static LegacyImageFields ImageOf(Dictionary<string, string> fields)
    {
        var fileName = Text(fields, "filename");
        var originalName = Text(fields, "origname");
        return new LegacyImageFields(fileName, originalName, ContentTypeOf(Text(fields, "mimetype"), originalName ?? fileName));
    }

    // FILES1: a legacy `file` object. Name: the uploader's, else the stored one, cleaned as a download name is. Type: the declared
    // MIME type when well-formed and short enough for the column, else the extension's, else neutral. Never a stain or magnification.
    public static LegacyFileFields FileOf(int legacyId, Dictionary<string, string> fields, List<LegacyProblem> problems)
    {
        var fileName = Text(fields, "filename");
        var originalName = Text(fields, "origname");
        var name = CaseImage.CleanFileNameText(originalName) ?? CaseImage.CleanFileNameText(fileName);
        if (name is { Length: > CaseImage.OriginalFileNameMaxLength })
        {
            problems.Add(new LegacyProblem(legacyId, "origname", LegacyProblemKinds.Truncated));
            name = TextLimit.Cut(name, CaseImage.OriginalFileNameMaxLength);
        }

        var declared = Text(fields, "mimetype")?.ToLowerInvariant();
        var type = CaseImage.IsValidFileContentType(declared) ? declared
            : name is not null && FileTypesByExtension.TryGetValue(Path.GetExtension(name), out var byName) ? byName
            : CaseImage.NeutralContentType;
        return new LegacyFileFields(
            name ?? $"file-{legacyId}",
            type!,
            Limit(legacyId, "description", Text(fields, "description"), CaseDocument.DescriptionMaxLength, problems));
    }

    // An allowed image type from the stored MIME type, else from the file name's extension; null otherwise (jp2, pdf,
    // unknown): such images are skipped and counted.
    public static string? ContentTypeOf(string? mimeType, string? fileName)
    {
        var declared = mimeType?.Trim().ToLowerInvariant() switch
        {
            "image/jpg" or "image/pjpeg" => "image/jpeg",
            "image/x-ms-bmp" or "image/x-bmp" => "image/bmp",
            "image/tif" => "image/tiff",
            var other => other,
        };
        if (declared is not null && CaseImage.AllowedContentTypes.Contains(declared))
        {
            return declared;
        }

        return fileName is not null && TypesByExtension.TryGetValue(Path.GetExtension(fileName), out var byName) ? byName : null;
    }

    // IMP2A: the legacy image description is the caption. One line of at most the title limit is the Title; a longer or
    // multi-line one is the Description, line breaks as \n (the Title stays null). Never the stain.
    public static (string? Title, string? Description) CaptionOf(int legacyId, Dictionary<string, string> fields, List<LegacyProblem> problems)
    {
        if (Text(fields, "description") is not { } caption)
        {
            return (null, null);
        }

        var lines = AnyLineBreakPattern().Replace(caption, "\n");
        return caption.Length <= CaseDocument.TitleMaxLength && !lines.Contains('\n', StringComparison.Ordinal)
            ? (caption, null)
            : (null, Limit(legacyId, "description", lines, CaseDocument.DescriptionMaxLength, problems));
    }

    // IMP2A: the legacy magnification as the old iPath kept it, trimmed ("." stays); cut at the limit and counted Truncated; empty is null.
    public static string? MagnificationOf(int legacyId, Dictionary<string, string> fields, List<LegacyProblem> problems) =>
        Limit(legacyId, "magnification", Text(fields, "magnification"), CaseDocument.MagnificationMaxLength, problems);

    // IMP2A: the legacy image's own comment (about 1,900 images). EqualsCaption: its text is the caption's (line breaks aside), so
    // the caption already says it and no Comment is made.
    public static (string? Text, bool EqualsCaption) ImageCommentOf(int legacyId, Dictionary<string, string> fields, List<LegacyProblem> problems)
    {
        if (Text(fields, "comment") is not { } comment)
        {
            return (null, false);
        }

        var equal = Text(fields, "description") is { } caption
            && AnyLineBreakPattern().Replace(caption, "\n") == AnyLineBreakPattern().Replace(comment, "\n");
        return (Limit(legacyId, "comment", comment, Comment.TextMaxLength, problems), equal);
    }

    // The original's name as stored on the image row: the original upload name, else the stored one.
    public static string OriginalFileNameOf(int legacyId, LegacyImageFields image)
    {
        var name = image.OriginalName is { Length: > 4 } original ? original : image.FileName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return $"image-{legacyId}";
        }

        name = name.Trim();
        return TextLimit.Cut(name, CaseImage.OriginalFileNameMaxLength);
    }

    public static (string? Text, string? Type) AnnotationOf(int legacyId, Dictionary<string, string> fields, List<LegacyProblem> problems) =>
        (Limit(legacyId, "text", Text(fields, "text"), Comment.TextMaxLength, problems), Text(fields, "type"));

    private static string HtmlMarker(string element) => $"{element}@html";

    private static string? Text(Dictionary<string, string> fields, string name) =>
        fields.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim().Normalize(NormalizationForm.FormC) : null;

    private static string? Limit(int legacyId, string field, string? value, int maxLength, List<LegacyProblem> problems)
    {
        if (value is null || value.Length <= maxLength)
        {
            return value;
        }

        problems.Add(new LegacyProblem(legacyId, field, LegacyProblemKinds.Truncated));
        return TextLimit.Cut(value, maxLength);
    }

    // PHP's stripslashes: a backslash escapes the next character; a lone trailing backslash goes. Unlike PHP, a
    // backslash before 0 gives a plain 0, never NUL, which Postgres text cannot hold.
    private static string StripSlashes(string value)
    {
        if (!value.Contains('\\', StringComparison.Ordinal))
        {
            return value;
        }

        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\')
            {
                if (i + 1 < value.Length)
                {
                    text.Append(value[++i]);
                }

                continue;
            }

            text.Append(value[i]);
        }

        return text.ToString();
    }

    [GeneratedRegex(@"<(?<name>[A-Za-z_][\w\-]*)>(?<value>.*?)</\k<name>>", RegexOptions.Singleline)]
    private static partial Regex ElementPattern();

    [GeneratedRegex(@"^\s*<!\[CDATA\[(?<text>.*?)\]\]>\s*$", RegexOptions.Singleline)]
    private static partial Regex CdataPattern();

    [GeneratedRegex(@"\r\n|\r|\n")]
    private static partial Regex LineBreakPattern();

    // Every kind of line break a caption can hold: CRLF, CR, LF, NEL, VT, FF, LS and PS.
    [GeneratedRegex(@"\r\n|[\r\n\u0085\v\f]|\u2028|\u2029")]
    private static partial Regex AnyLineBreakPattern();

    // An opening, closing or self-closing tag of an element the legacy descriptions use (P1d census), with
    // attributes only after white space and no "<" inside: "x<5 mm" or "a <b and c" (no ">" after it) stay text.
    [GeneratedRegex(
        @"</?(?:p|br|div|span|b|strong|i|em|u|s|strike|ul|ol|li|a|font|table|thead|tbody|tfoot|tr|td|th|caption|h[1-6]|hr|sub|sup|blockquote|pre|code|img|iframe|script|style|object|embed|center|small|big|tt|dl|dt|dd|meta|link|o:p|xml)(?:\s[^<>]*)?/?>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagPattern();
}
