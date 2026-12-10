namespace iPath.Application.Communities;

// CONVURL1: the address of the Slide Converter's download page, set per installation in the configuration (App:ConverterUrl, environment variable
// App__ConverterUrl) and never stored in the database. There is no default: not set, blank, "none" or "null", or an invalid value means the installation
// offers no Slide Converter and the pages show nothing about it. A valid value is an absolute http or https address with no spaces or control characters
// (at most 200 characters). The address reaches the page as an href, never as markup.
public static class ConverterLink
{
    public const string Key = "App:ConverterUrl";
    public const int MaxLength = 200;

    public static string? Resolve(string? configured)
    {
        var text = configured?.Trim();
        if (string.IsNullOrEmpty(text) || text.Equals("none", StringComparison.OrdinalIgnoreCase) || text.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (text.Length > MaxLength || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return null;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && !string.IsNullOrEmpty(uri.Host)
            ? text
            : null;
    }
}
