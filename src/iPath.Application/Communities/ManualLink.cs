namespace iPath.Application.Communities;

// MANLINK1: the address of the user manual, set per installation in the configuration (App:ManualUrl, environment variable App__ManualUrl) and never stored
// in the database. The signed-in menu and the About page link to it. MANLINK2: not set (or blank) means the project's own manual (Default); "none" or "null"
// switches the link off; any other value must be an absolute http or https address with no spaces or control characters (at most 200 characters), else
// no link is shown. The address reaches the page as an href, never as markup.
public static class ManualLink
{
    public const string Key = "App:ManualUrl";
    public const int MaxLength = 200;
    public const string Default = "https://docs.ipath-network.com/";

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

    // What the installation shows: the default when the setting is absent or blank, nothing for "none" / "null", else the address if it is valid.
    public static string? Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return Default;
        }

        var text = configured.Trim();
        return text.Equals("none", StringComparison.OrdinalIgnoreCase) || text.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : From(text);
    }
}
