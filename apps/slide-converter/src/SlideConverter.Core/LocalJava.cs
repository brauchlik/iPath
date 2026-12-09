using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SlideConverter;

/// <summary>
/// Looks for a Java the user already has (so the 50 MB download is not needed): JAVA_HOME, the PATH and, on Windows, the usual
/// install folders. Only <c>java -version</c> is run, on the program found, with the arguments as a list (no shell). The
/// version must be at least <see cref="MinimumMajor"/>; the first suitable one wins. The result is remembered for this run.
/// </summary>
public sealed partial class LocalJava(
    Func<string, string?>? env = null,
    Func<IEnumerable<string>>? programFolders = null,
    Func<string, string?>? versionOutput = null)
{
    public const int MinimumMajor = 17;

    private readonly Func<string, string?> _env = env ?? Environment.GetEnvironmentVariable;
    private readonly Func<IEnumerable<string>> _programFolders = programFolders ?? DefaultProgramFolders;
    private readonly Func<string, string?> _versionOutput = versionOutput ?? RunVersion;
    private readonly object _gate = new();
    private string? _found;
    private bool _searched;
    private int? _foundMajor;

    public static LocalJava Default { get; } = new();

    /// <summary>The java program of a suitable local Java, or null. Searched once per run (<see cref="Forget"/> searches again).</summary>
    public string? Find()
    {
        lock (_gate)
        {
            if (_searched && (_found is null || File.Exists(_found)))
            {
                return _found;
            }
            _found = Search();
            _searched = true;
            return _found;
        }
    }

    /// <summary>The main version of the Java that was found (after <see cref="Find"/>), or null.</summary>
    public int? FoundMajor
    {
        get
        {
            lock (_gate)
            {
                return _found is null ? null : _foundMajor;
            }
        }
    }

    public void Forget()
    {
        lock (_gate)
        {
            _searched = false;
            _found = null;
            _foundMajor = null;
        }
    }

    private string? Search()
    {
        var exe = OperatingSystem.IsWindows() ? "java.exe" : "java";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in Candidates(exe))
        {
            if (!seen.Add(candidate) || !File.Exists(candidate))
            {
                continue;
            }
            if (MajorOf(_versionOutput(candidate)) is { } major && major >= MinimumMajor)
            {
                _foundMajor = major;
                return candidate;
            }
        }
        return null;
    }

    private IEnumerable<string> Candidates(string exe)
    {
        if (_env("JAVA_HOME") is { Length: > 0 } home && !home.Contains('"'))
        {
            yield return Path.Combine(home, "bin", exe);
        }
        foreach (var dir in (_env("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!dir.Contains('"'))
            {
                yield return Path.Combine(dir, exe);
            }
        }
        foreach (var root in _programFolders())
        {
            foreach (var jdk in SafeDirectories(root))
            {
                yield return Path.Combine(jdk, "bin", exe);
            }
        }
    }

    /// <summary>The usual vendor folders under Program Files, newest name first (jdk-21 before jdk-17).</summary>
    private static IEnumerable<string> DefaultProgramFolders()
    {
        if (!OperatingSystem.IsWindows())
        {
            yield break;
        }
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (string.IsNullOrEmpty(programFiles))
        {
            yield break;
        }
        foreach (var vendor in new[] { "Eclipse Adoptium", "Java", "Microsoft", "Zulu", "BellSoft", "Amazon Corretto", "Semeru", "Eclipse Foundation" })
        {
            yield return Path.Combine(programFiles, vendor);
        }
    }

    private static IEnumerable<string> SafeDirectories(string root)
    {
        try
        {
            return Directory.Exists(root) ? Directory.EnumerateDirectories(root).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).ToList() : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The main version of the text <c>java -version</c> prints: "17.0.2" and "21" are 17 and 21, the old "1.8.0_391" is 8. Null when no version line is found.</summary>
    public static int? MajorOf(string? output)
    {
        if (string.IsNullOrEmpty(output))
        {
            return null;
        }
        foreach (var line in output.Split('\n'))
        {
            // Other lines ("Picked up JAVA_TOOL_OPTIONS: ...") are not looked at.
            var m = VersionLine().Match(line.Trim());
            if (!m.Success)
            {
                continue;
            }
            var first = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (first == 1 && m.Groups[2].Success)
            {
                return int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            return first;
        }
        return null;
    }

    [GeneratedRegex(@"^[\w .\-]*version ""(\d{1,3})(?:\.(\d{1,3}))?[^""]*""", RegexOptions.IgnoreCase)]
    private static partial Regex VersionLine();

    private static string? RunVersion(string java)
    {
        try
        {
            var info = new ProcessStartInfo(java)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            info.ArgumentList.Add("-version");
            // Options other programs set for every Java would print into the answer or change it.
            foreach (var name in new[] { "JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "CLASSPATH" })
            {
                info.Environment.Remove(name);
            }
            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }
            var err = process.StandardError.ReadToEndAsync();
            var outText = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(8)))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
                return null;
            }
            return err.GetAwaiter().GetResult() + "\n" + outText.GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
