using System.Globalization;

namespace SlideConverter;

/// <summary>
/// One file per day, kept 14 days. Holds job number, format family, size bucket, stage, duration, exit code and error
/// class. It never holds file names, folder names, patient data or engine output (plan section 7).
/// </summary>
public sealed class AppLog
{
    private readonly string _folder;
    private readonly object _lock = new();
    private readonly Func<DateTimeOffset> _now;

    public AppLog(string folder, Func<DateTimeOffset>? now = null)
    {
        _folder = folder;
        _now = now ?? (() => DateTimeOffset.Now);
    }

    public void Info(string message) => Write("info", message);

    public void Error(string message) => Write("error", message);

    /// <summary>"under 100 MB", "1 to 4 GB" ...: enough to see what happened, not enough to identify a slide.</summary>
    public static string SizeBucket(long bytes) => bytes switch
    {
        < 100L << 20 => "under 100 MB",
        < 1L << 30 => "100 MB to 1 GB",
        < 4L << 30 => "1 to 4 GB",
        < 16L << 30 => "4 to 16 GB",
        _ => "over 16 GB",
    };

    /// <summary>The last <paramref name="max"/> lines of the newest log files (for the report the person may copy).</summary>
    public IReadOnlyList<string> Tail(int max)
    {
        var lines = new List<string>();
        try
        {
            if (!Directory.Exists(_folder))
            {
                return lines;
            }
            foreach (var file in Directory.EnumerateFiles(_folder, "converter-*.log").OrderByDescending(f => f, StringComparer.Ordinal).Take(3))
            {
                string[] content;
                lock (_lock)
                {
                    content = File.ReadAllLines(file);
                }
                lines.InsertRange(0, content);
                if (lines.Count >= max)
                {
                    break;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return lines.Count <= max ? lines : lines.GetRange(lines.Count - max, max);
    }

    public void PruneOldFiles(int keepDays = 14)
    {
        if (!Directory.Exists(_folder))
        {
            return;
        }
        var limit = _now().AddDays(-keepDays);
        foreach (var file in Directory.EnumerateFiles(_folder, "converter-*.log"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < limit.UtcDateTime)
                {
                    File.Delete(file);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private void Write(string level, string message)
    {
        var now = _now();
        var line = string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                File.AppendAllText(Path.Combine(_folder, $"converter-{now:yyyyMMdd}.log"), line);
            }
            catch (IOException)
            {
                // A log that cannot be written must never stop a conversion.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
