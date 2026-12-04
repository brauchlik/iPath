using System.Text.RegularExpressions;
using iPath.Domain.Common;

namespace iPath.Domain.Content;

// A named page (CT1): /p/<name>. The front page is the page named "front" (its title is the headline). Body is Markdown,
// stored as typed. The name never changes.
public sealed partial class Page : AuditableEntity
{
    public const int NameMaxLength = 40;
    public const int TitleMaxLength = 200;
    public const int BodyMaxLength = 50_000;
    public const string FrontName = "front";

    private static readonly HashSet<string> Reserved = [FrontName, "new", "edit", "admin", "api", "login", "news", "p"];

    private Page(Guid id, string name, string title, string body) : base(id)
    {
        Name = name;
        Title = title;
        Body = body;
    }

    public string Name { get; private set; }

    public string Title { get; private set; }

    public string Body { get; private set; }

    public string Version => VersionToken.Of(ModifiedOn);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex NamePattern();

    public static string Normalize(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant();

    // The stored (lower-case) name, or the error. Reserved names are refused unless the caller is the front page's own save.
    public static Result<string, Error> ValidName(string? name, bool allowReserved = false)
    {
        var normalized = Normalize(name);
        if (normalized.Length is 0 or > NameMaxLength || !NamePattern().IsMatch(normalized))
        {
            return ContentErrors.PageNameInvalid;
        }

        return !allowReserved && Reserved.Contains(normalized) ? ContentErrors.PageReserved : normalized;
    }

    public static Result<(string Title, string Body), Error> ValidText(string? title, string? body)
    {
        var cleanTitle = DisplayText.Clean(title);
        if (cleanTitle is null)
        {
            return ContentErrors.PageTitleInvalid;
        }

        if (cleanTitle.Length == 0)
        {
            return ContentErrors.PageTitleRequired;
        }

        if (cleanTitle.Length > TitleMaxLength)
        {
            return ContentErrors.PageTitleLength;
        }

        var cleanBody = MarkdownText.Clean(body);
        if (cleanBody is null)
        {
            return ContentErrors.PageBodyInvalid;
        }

        if (string.IsNullOrWhiteSpace(cleanBody))
        {
            return ContentErrors.PageBodyRequired;
        }

        return cleanBody.Length > BodyMaxLength ? ContentErrors.PageBodyLength : (cleanTitle, cleanBody);
    }

    public static Page Create(Guid id, string validName, string validTitle, string validBody, DateTimeOffset now)
    {
        var page = new Page(id, validName, validTitle, validBody);
        page.Raise(new PageChanged(id, "Created", validName, now));
        return page;
    }

    public bool Edit(string validTitle, string validBody, DateTimeOffset now)
    {
        if (Title == validTitle && Body == validBody)
        {
            return false;
        }

        Title = validTitle;
        Body = validBody;
        Raise(new PageChanged(Id, "Edited", Name, now));
        return true;
    }

    public void RaiseDeleted(DateTimeOffset now) => Raise(new PageChanged(Id, "Deleted", Name, now));
}
