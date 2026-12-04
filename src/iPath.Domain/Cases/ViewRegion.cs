using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// VIEW1: the area of a slide a comment was written on, as fractions (0..1) of the image's own width and height, x and y being the
// top-left corner. Thumbnail: the picture of that area as base64 (a JPEG of at most MaxThumbnailBytes bytes, 150 x 150 px at most),
// or null. Stored as one json value on the comment; a later shape is a change of the json, not of the table.
public sealed record ViewRegion
{
    // The smallest side the viewer can show (deep zoom reaches about 1e-5 on a large slide), and the slack the capture's rounding may exceed 1 by.
    public const double MinSide = 1e-6;

    public const double Slack = 1e-6;

    public const int MaxThumbnailBytes = 24 * 1024;

    // 4 base64 characters carry 3 bytes: a longer string cannot be MaxThumbnailBytes bytes. The one definition of the length limit.
    public const int MaxThumbnailChars = (MaxThumbnailBytes + 2) / 3 * 4;

    public double X { get; init; }

    public double Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    public string? Thumbnail { get; init; }

    // The thumbnail is up to 32 KB of base64: it never goes into a log line or an exception message through ToString.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append($"X = {X}, Y = {Y}, Width = {Width}, Height = {Height}, HasThumbnail = {Thumbnail is not null}");
        return true;
    }

    // The rules of the region (all four finite; 0 <= x, y < 1; MinSide <= width, height <= 1; the area inside the image apart from Slack,
    // which is clamped, but never below MinSide). The thumbnail is the caller's, already checked and re-encoded.
    public static Result<ViewRegion, Error> Create(double x, double y, double width, double height, string? thumbnail = null)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height)
            || x < 0 || y < 0 || x >= 1 || y >= 1
            || width < MinSide || height < MinSide || width > 1 + Slack || height > 1 + Slack
            || x + width > 1 + Slack || y + height > 1 + Slack)
        {
            return CaseErrors.ViewRegionInvalid;
        }

        // The slack is clamped; a side the clamp would take below MinSide is refused, so nothing is stored that the viewer will not open.
        var clampedWidth = Math.Min(width, 1 - x);
        var clampedHeight = Math.Min(height, 1 - y);
        if (clampedWidth < MinSide || clampedHeight < MinSide)
        {
            return CaseErrors.ViewRegionInvalid;
        }

        return new ViewRegion { X = x, Y = y, Width = clampedWidth, Height = clampedHeight, Thumbnail = thumbnail };
    }
}
