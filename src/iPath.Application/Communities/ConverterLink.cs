namespace iPath.Application.Communities;

// CONVURL1: the address of the Slide Converter's download page, set per installation in the configuration (App:ConverterUrl, environment variable
// App__ConverterUrl) and never stored in the database. CONVURL2: not set (or blank) means the project's own download page (Default, the manual's Slide Converter page);
// "none" or "null" switches the Slide Converter hints off completely (case page block, About link); an invalid value shows nothing as well. A valid value is an absolute http or https address with no spaces or control characters
// (at most 200 characters). The address reaches the page as an href, never as markup.
public static class ConverterLink
{
    public const string Key = "App:ConverterUrl";
    public const int MaxLength = 200;
    public const string Default = ManualLink.Default + "slide-converter.html#download";

    public static string? Resolve(string? configured)
    {
        var text = configured?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return Default;
        }

        if (text.Equals("none", StringComparison.OrdinalIgnoreCase) || text.Equals("null", StringComparison.OrdinalIgnoreCase))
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
