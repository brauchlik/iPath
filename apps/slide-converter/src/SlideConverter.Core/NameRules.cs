using System.Text;

namespace SlideConverter;

/// <summary>
/// Output file names. The user chooses the name. Since 4 Dec 2026 (decision: names usually stay) the field starts as the
/// original name; a neutral name ("slide-001") is one click, never silent.
/// </summary>
public static class NameRules
{
    private static readonly char[] Forbidden = ['<', '>', ':', '"', '/', '\\', '|', '?', '*', '[', ']'];
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00b9", "COM\u00b2", "COM\u00b3",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00b9", "LPT\u00b2", "LPT\u00b3",
    };

    public const string Extension = ".dzi.zip";
    /// <summary>A DICOM result is a folder named like the slide with this ending (the zoom levels are the files in it).</summary>
    public const string DicomEnding = "-dicom";

    /// <summary>"slide-001", "slide-002", ... skipping numbers already taken (case-insensitive).</summary>
    public static string NeutralSuggestion(IReadOnlyCollection<string> takenBaseNames, int start = 1)
    {
        var taken = new HashSet<string>(takenBaseNames, StringComparer.OrdinalIgnoreCase);
        for (var n = start; ; n++)
        {
            var candidate = $"slide-{n:000}";
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    public static string OriginalBaseName(string sourcePath) => Path.GetFileNameWithoutExtension(sourcePath);

    /// <summary>
    /// Makes a typed name usable on every file system: removes a typed ".dzi.zip", ".zip", ".dzi", ".tif" or ".tiff", the characters Windows
    /// forbids (and the brackets, which libvips reads as options), trailing dots and spaces, reserved device names.
    /// Returns an empty string when nothing usable is left.
    /// </summary>
    public static string Clean(string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed))
        {
            return "";
        }
        var name = typed.Trim();
        foreach (var ext in new[] { ".dzi.zip", ".zip", ".dzi", ".tiff", ".tif" })
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^ext.Length];
                break;
            }
        }
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            // Control and format characters (tab, DEL, the right-to-left override U+202E that turns "gpj.exe" around) are dropped.
            if (char.GetUnicodeCategory(ch) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                || Array.IndexOf(Forbidden, ch) >= 0)
            {
                continue;
            }
            sb.Append(ch);
        }
        var cleaned = sb.ToString().Trim().TrimEnd('.', ' ');
        if (cleaned.Length > 150)
        {
            cleaned = cleaned[..150].TrimEnd('.', ' ');
        }
        return cleaned.Length == 0 || IsReserved(cleaned) ? "" : cleaned;
    }

    /// <summary>Windows treats "CON.txt" like "CON": only the part before the first dot counts.</summary>
    private static bool IsReserved(string name) => ReservedWindowsNames.Contains(name.Split('.')[0].TrimEnd(' '));

    /// <summary>
    /// The full output path in <paramref name="folder"/>. When the file exists, or another job of the same batch
    /// uses it, " (2)", " (3)" ... is added: a conversion never overwrites a file silently.
    /// </summary>
    public static string UniquePath(string folder, string baseName, Func<string, bool> inUse)
    {
        for (var n = 1; ; n++)
        {
            var candidate = Path.Combine(folder, (n == 1 ? baseName : $"{baseName} ({n})") + Extension);
            if (!inUse(candidate) && !File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>The folder for the DICOM files of one slide in <paramref name="folder"/>, with the same rule as <see cref="UniquePath"/>: never an existing name.</summary>
    public static string UniqueDicomFolder(string folder, string baseName, Func<string, bool> inUse)
    {
        for (var n = 1; ; n++)
        {
            var candidate = Path.Combine(folder, (n == 1 ? baseName : $"{baseName} ({n})") + DicomEnding);
            if (!inUse(candidate) && !File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }
}
