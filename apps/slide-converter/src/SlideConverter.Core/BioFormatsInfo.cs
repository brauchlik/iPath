using System.Globalization;
using System.Text.RegularExpressions;

namespace SlideConverter;

/// <summary>One image series of a scanner file as Bio-Formats lists it.</summary>
public sealed record SlideSeries(int Index, long Width, long Height, bool IsThumbnail)
{
    public long Pixels => Width * Height;
}

/// <summary>
/// Reads the text of <c>ImageInfo -nopix</c> (the old tool's SeriesDetector did the same, [V]). The VSI path takes
/// the largest series that is not a thumbnail; label and overview series are small and fall out by size.
/// </summary>
public static partial class BioFormatsInfo
{
    [GeneratedRegex(@"^Series #(\d+)")]
    private static partial Regex SeriesStart();

    [GeneratedRegex(@"^\s*Width\s*=\s*(\d+)")]
    private static partial Regex WidthLine();

    [GeneratedRegex(@"^\s*Height\s*=\s*(\d+)")]
    private static partial Regex HeightLine();

    [GeneratedRegex(@"^\s*Thumbnail series\s*=\s*(true|false)")]
    private static partial Regex ThumbnailLine();

    public static IReadOnlyList<SlideSeries> ParseSeries(IEnumerable<string> lines)
    {
        var result = new List<SlideSeries>();
        int? index = null;
        long width = 0, height = 0;
        var thumbnail = false;

        void Flush()
        {
            if (index is { } i && width > 0 && height > 0)
            {
                result.Add(new SlideSeries(i, width, height, thumbnail));
            }
        }

        foreach (var line in lines)
        {
            var start = SeriesStart().Match(line);
            if (start.Success)
            {
                Flush();
                index = int.Parse(start.Groups[1].Value, CultureInfo.InvariantCulture);
                width = height = 0;
                thumbnail = false;
                continue;
            }
            if (index is null)
            {
                continue;
            }
            if (WidthLine().Match(line) is { Success: true } w)
            {
                width = long.Parse(w.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            else if (HeightLine().Match(line) is { Success: true } h)
            {
                height = long.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            else if (ThumbnailLine().Match(line) is { Success: true } t)
            {
                thumbnail = t.Groups[1].Value == "true";
            }
        }
        Flush();
        return result;
    }

    /// <summary>The slide picture: the largest series that Bio-Formats does not mark as a thumbnail. Null when there is none.</summary>
    public static SlideSeries? PickSlide(IReadOnlyList<SlideSeries> series) =>
        series.Where(s => !s.IsThumbnail).OrderByDescending(s => s.Pixels).FirstOrDefault()
        ?? series.OrderByDescending(s => s.Pixels).FirstOrDefault();
}
