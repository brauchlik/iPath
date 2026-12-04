using System.Runtime.InteropServices;
using System.Text;

namespace SlideConverter;

/// <summary>
/// Windows: java.exe decodes its command line with the ANSI code page of the PC, so a file name with characters
/// outside it arrives garbled and Bio-Formats cannot find the file. Folders can be handed over by their 8.3 short
/// name (when the volume has short names); the file name cannot, because Bio-Formats finds the companion folder of a
/// .vsi from the file's own name ("_name_" next to it). A name that cannot be handed over gives null: the caller says so.
/// </summary>
public sealed class JavaPaths(Func<string, bool> encodable, Func<string, string?> shortPath)
{
    /// <summary>The real behaviour: Windows checks against the ANSI code page, everywhere else every name is fine (UTF-8).</summary>
    public static JavaPaths Default { get; } = OperatingSystem.IsWindows()
        ? new JavaPaths(WindowsEncodable, WindowsShortPath)
        : new JavaPaths(_ => true, _ => null);

    /// <summary>The path to give Java for <paramref name="path"/>, or null when it cannot be given.</summary>
    public string? For(string path)
    {
        if (encodable(path))
        {
            return path;
        }
        var folder = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(folder) || !encodable(name))
        {
            return null;
        }
        var shortFolder = shortPath(folder);
        if (shortFolder is null)
        {
            return null;
        }
        var candidate = Path.Combine(shortFolder, name);
        return encodable(candidate) ? candidate : null;
    }

    private static bool WindowsEncodable(string text)
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var codePage = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
            var encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            _ = encoding.GetBytes(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string? WindowsShortPath(string folder)
    {
        var buffer = new StringBuilder(1024);
        var length = GetShortPathNameW(folder, buffer, buffer.Capacity);
        return length > 0 && length < buffer.Capacity ? buffer.ToString() : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetShortPathNameW(string path, StringBuilder shortPath, int bufferLength);
}
