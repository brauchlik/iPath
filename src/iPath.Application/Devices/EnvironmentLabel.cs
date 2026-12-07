namespace iPath.Application.Devices;

// ENV1: the installation's own name ("Staging", "My test site"), set per installation in the configuration (App:EnvironmentName, environment variable
// App__EnvironmentName) and never stored in the database, so a cloned database does not carry another site's name. The footer shows it next to the version.
// Trimmed, control characters and line breaks turned into spaces, at most 40 characters; empty is null (nothing shown). It reaches the page as plain text.
public static class EnvironmentLabel
{
    public const string Key = "App:EnvironmentName";
    public const int MaxLength = 40;

    public static string? From(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        if (text.Length > MaxLength)
        {
            var cut = char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
            text = text[..cut].TrimEnd();
        }

        return text.Length == 0 ? null : text;
    }
}
