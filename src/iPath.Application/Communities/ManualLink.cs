namespace iPath.Application.Communities;

// MANLINK1: the address of the user manual, set per installation in the configuration (App:ManualUrl, environment variable App__ManualUrl) and never stored
// in the database. The signed-in menu and the About page link to it. Only an absolute http or https address with no spaces or control characters is
// used (at most 200 characters); anything else, and empty, is null: no link is shown. The address reaches the page as an href, never as markup.
public static class ManualLink
{
    public const string Key = "App:ManualUrl";
    public const int MaxLength = 200;

    public static string? From(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return null;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(uri.Host)
            ? text
            : null;
    }
}
