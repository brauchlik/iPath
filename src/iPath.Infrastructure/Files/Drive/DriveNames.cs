using System.Text;

namespace iPath.Infrastructure.Files.Drive;

// The names iPath gives folders and files in Drive: safe (no path separators, control characters or quotes that trouble people or queries), at most 200
// characters, and unique inside their parent by a short id suffix. A name is made from the live name every time, so the same input gives the same name.
public static class DriveNames
{
    public const int MaxLength = 200;

    // The columns that keep a copy of a live name (ExternalFolder.SourceName, ExternalBlob.Name) hold this many characters; a longer text is cut before the insert, never refused.
    public const int ColumnLength = 300;

    // STORE3: the backup file written into every case folder. Its name is reserved: a user file of that name gets the id suffix.
    public const string CaseJsonName = "case.json";

    // The LAST eight characters: ids are version 7 (time first), so the first ones are the same for everything made in the same minutes.
    public static string ShortId(Guid id) => id.ToString("N")[^8..];

    // Blank (after cleaning): the fallback.
    public static string Safe(string? text, string fallback)
    {
        var builder = new StringBuilder();
        foreach (var rune in (text ?? string.Empty).EnumerateRunes())
        {
            builder.Append(rune.Value is '/' or '\\' ? '_' : Rune.IsControl(rune) || Rune.IsWhiteSpace(rune) ? ' ' : rune.ToString());
        }

        var cleaned = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
        cleaned = Truncate(cleaned.Trim('.'), MaxLength).Trim();
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    // A live name as the folder row keeps it (SourceName): cut to the column, never in the middle of a surrogate pair.
    public static string Source(string? text) => Truncate(text ?? string.Empty, ColumnLength);

    // "yyyy-MM-dd - title"; a case without a title is named by its date and short id.
    public static string CaseFolder(DateTimeOffset date, string? title, Guid caseId) =>
        Truncate($"{date.UtcDateTime:yyyy-MM-dd} - {Safe(title, ShortId(caseId))}", MaxLength);

    // The name with a short id, placed before the extension of a file ("scan [1a2b3c4d].png"), at the end of a folder name.
    public static string WithSuffix(string name, Guid id, bool isFile)
    {
        var suffix = $" [{ShortId(id)}]";
        var extension = isFile ? Path.GetExtension(name) : string.Empty;
        if (extension.Length > 20)
        {
            extension = string.Empty;
        }

        var stem = extension.Length > 0 ? name[..^extension.Length] : name;
        return Truncate(stem, MaxLength - suffix.Length - extension.Length) + suffix + extension;
    }

    // The first of the name and its suffixed form that no sibling has (names compared without regard to case).
    public static string Unique(string name, Guid id, bool isFile, IReadOnlySet<string> siblings) =>
        siblings.Contains(name) ? WithSuffix(name, id, isFile) : name;

    public static IReadOnlySet<string> Set(IEnumerable<string> names) => new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

    private static string Truncate(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        var cut = length;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return text[..cut];
    }
}
