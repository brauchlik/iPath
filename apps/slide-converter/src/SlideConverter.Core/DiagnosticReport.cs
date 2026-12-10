using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SlideConverter;

/// <summary>One part of the converter in the report: its name, version and plain state ("installed", "not installed", "the PC's own Java is used").</summary>
public sealed record ReportPart(string Title, string Version, string State);

/// <summary>What the report is made of. Everything is built by the program; the page only asks for it (and may name a row by its number).</summary>
public sealed record ReportInput(
    string Version,
    string Os,
    string Framework,
    string UserName,
    IReadOnlyList<ReportPart> Parts,
    string Java,
    string Quality,
    string PictureFormat,
    bool OutputFolderSet,
    int Cases,
    IReadOnlyList<string> RowLines,
    string? ThisRow,
    IReadOnlyList<string> Detail,
    IReadOnlyList<string> Log);

/// <summary>
/// The text a person may copy and send when something goes wrong (CONVREPORT). It holds the version, the Windows version, the state of
/// the parts, the Java version, the settings, the state of the Slide Scan in question and the last log lines. It NEVER holds an upload
/// link, a ticket, a token, the name or path of a slide file or folder, an address of a server, an id, or the name of the person:
/// the log lines and the details go through <see cref="ScrubLine"/> and <see cref="ScrubDetail"/>: a line is kept only when it is exactly one of the
/// program's own sentences, everything else is dropped as a whole.
/// The person sees the text before copying it.
/// </summary>
public static partial class DiagnosticReport
{
    public const string PartsFolder = @"%LOCALAPPDATA%\iPathSlideConverterData\engines";
    public const string LineRemoved = "[line removed: it could hold a name, a path, a link or an address]";

    private const string Bucket = "(under 100 MB|100 MB to 1 GB|1 to 4 GB|4 to 16 GB|over 16 GB)";

    // The program writes its log from a short list of fixed sentences whose free parts are numbers, enum names, a size class and a code
    // from the server (letters, digits and dots only). A log line is kept only when it is exactly one of these sentences: a name in
    // prose, a path, a link or anything else a log might hold by mistake or by an attack does not fit any of them and is dropped.
    [GeneratedRegex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d (info|error) (" +
        @"start version=\d[\w.+\-]{0,30}" +
        @"|deleted \d+ partial file\(s\) of an earlier run" +
        @"|took over \d+ file\(s\) of an earlier version" +
        @"|(state not sent to the window|worker stopped|sender stopped|engine setup) kind=\w{1,60}" +
        @"|engine setup problem=\w{1,60}" +
        @"|engines installed" +
        @"|could not keep the upload links" +
        @"|(sending stopped|upload not sent) reason=\w{1,60}" +
        @"|upload done size=" + Bucket +
        @"|upload started size=" + Bucket + @" pieces=\d+" +
        @"|upload link accepted" +
        @"|upload link not accepted code=[A-Za-z0-9.]{1,60} status=\d{1,3}" +
        @"|upload problem code=[A-Za-z0-9.]{1,60} status=\d{1,3}" +
        @"|upload stored but differs" +
        @"|check problem=\w{1,60}" +
        @"|failed kind=\w{1,60} format=\w{1,20} size=" + Bucket +
        @"|done format=\w{1,20} tiles=\w{1,20} levels=\d+ count=\d+ quality=\d+ out=" + Bucket + @" lowered=\w+ bigger=\w+ seconds=\d+" +
        @"|result bigger than the limit: again lower from quality=\d+" +
        @"|source kind=\w{1,30} jpegQuality=(\d+|-) chromaReduced=(\w+|-) writing \w{1,20} quality=\d+ tile=\d+" +
        @"|start format=\w{1,20} size=" + Bucket + @" quality=\w{1,30}" +
        @"|dicom done levels=\d+ quality=\d+ out=" + Bucket + @" seconds=\d+" +
        @"|stop reason=[\w-]{1,30} pixels=\d+" +
        @"|blank tiles skipped=\d+ of=\d+" +
        @"|again without skipping blank tiles" +
        @"|piece size lowered to \d{1,2} MiB after 413" +
        @"|local file (deleted after upload|could not be deleted)" +
        @"|update check (no newer version|newer version found)" +
        @"|update install (started|failed)" +
        @"|browser link (received|used|cancelled|refused reason=\w{1,30}|switched off)" +
        @"|url handler (registered|removed|registration failed)" +
        @"|preview not made" +
        @")$", RegexOptions.CultureInvariant)]
    private static partial Regex AllowedLine();

    // A second net over the allowed sentences: the free parts must not look like a link, a ticket, a secret, an id or an address.
    [GeneratedRegex(@"://|\bipu_|\b(token|ticket|secret|password|authorization|bearer|cookie)\b|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[A-Za-z0-9_\-+/=]{24,}|@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Forbidden();

    // The detail of a sending problem is "<code> (<status>)": the only free text of the report besides the log.
    [GeneratedRegex(@"^[A-Za-z0-9.]{1,60} \(\d{1,3}\)$", RegexOptions.CultureInvariant)]
    private static partial Regex AllowedDetail();

    /// <summary>The log line as it is, or <see cref="LineRemoved"/> when it is not exactly one of the program's own sentences (or holds the user's name or anything that looks like a link, ticket, secret, id or address).</summary>
    public static string ScrubLine(string line, string userName)
    {
        var text = line.Replace('\t', ' ').Trim();
        if (text.Length == 0)
        {
            return "";
        }
        if (userName.Length >= 3 && text.Contains(userName, StringComparison.OrdinalIgnoreCase))
        {
            return LineRemoved;
        }
        return AllowedLine().IsMatch(text) && !Forbidden().IsMatch(text) ? text : LineRemoved;
    }

    /// <summary>A detail line of a Slide Scan: only the form "code (status)" is kept.</summary>
    public static string ScrubDetail(string line, string userName)
    {
        var text = line.Trim();
        if (text.Length == 0)
        {
            return "";
        }
        return AllowedDetail().IsMatch(text) && !Forbidden().IsMatch(text) && !(userName.Length >= 3 && text.Contains(userName, StringComparison.OrdinalIgnoreCase)) ? text : LineRemoved;
    }

    public static string Build(ReportInput i, DateTimeOffset now)
    {
        var b = new StringBuilder();
        b.AppendLine("iPath Slide Converter report");
        b.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Made on {now:yyyy-MM-dd HH:mm} (UTC{now:zzz})"));
        b.AppendLine();
        b.AppendLine($"Version: {i.Version}");
        b.AppendLine($"System: {i.Os}");
        b.AppendLine($"Runtime: {i.Framework}");
        b.AppendLine();
        b.AppendLine($"Parts (kept in {PartsFolder}):");
        foreach (var p in i.Parts)
        {
            b.AppendLine($"  {p.Title} {p.Version}: {p.State}");
        }
        b.AppendLine($"  Java used: {i.Java}");
        b.AppendLine();
        b.AppendLine($"Settings: quality {i.Quality}; picture format {i.PictureFormat}; output {(i.OutputFolderSet ? "in a folder of its own" : "next to the original")}");
        b.AppendLine($"Cases connected: {i.Cases}");
        foreach (var line in i.RowLines)
        {
            b.AppendLine($"  {line}");
        }
        if (i.ThisRow is not null)
        {
            b.AppendLine();
            b.AppendLine($"This Slide Scan: {i.ThisRow}");
            foreach (var d in i.Detail)
            {
                if (ScrubDetail(d, i.UserName) is { Length: > 0 } clean)
                {
                    b.AppendLine($"  {clean}");
                }
            }
        }
        b.AppendLine();
        b.AppendLine(i.Log.Count == 0
            ? "Log: no lines yet"
            : $"Log (the last {i.Log.Count} lines; a line that is not one of the program's own sentences is removed):");
        foreach (var l in i.Log)
        {
            if (ScrubLine(l, i.UserName) is { Length: > 0 } clean)
            {
                b.AppendLine($"  {clean}");
            }
        }
        return b.ToString();
    }
}
