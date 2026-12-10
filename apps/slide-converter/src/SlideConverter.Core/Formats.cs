namespace SlideConverter;

/// <summary>The engine families: the OpenSlide family (.svs, .ndpi, .mrxs: libvips with OpenSlide reads them directly) and Olympus VSI (Bio-Formats).</summary>
public enum SlideFormat
{
    Unknown,
    /// <summary>Aperio and the other OpenSlide formats: libvips with OpenSlide reads them directly.</summary>
    Svs,
    /// <summary>Hamamatsu NDPI: one file, read by OpenSlide like an Aperio file.</summary>
    Ndpi,
    /// <summary>3DHISTECH MIRAX: <c>name.mrxs</c> plus a folder <c>name</c> next to it (Slidedat.ini and the data files), read by OpenSlide.</summary>
    Mrxs,
    /// <summary>Olympus / Evident cellSens: only Bio-Formats reads it, then libvips writes the pyramid.</summary>
    Vsi,
    /// <summary>A converted file that came back from an earlier run (an open upload); never added by the user.</summary>
    DziZip,
}

public static class SlideFormats
{
    public static SlideFormat FromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".svs" => SlideFormat.Svs,
        ".ndpi" => SlideFormat.Ndpi,
        ".mrxs" => SlideFormat.Mrxs,
        ".vsi" => SlideFormat.Vsi,
        _ => SlideFormat.Unknown,
    };

    public static string Label(SlideFormat format) => format switch
    {
        SlideFormat.Svs => "SVS",
        SlideFormat.Ndpi => "NDPI",
        SlideFormat.Mrxs => "MRXS",
        SlideFormat.Vsi => "VSI",
        SlideFormat.DziZip => "DZI",
        _ => "?",
    };

    /// <summary>Slides found in a folder (not in its sub-folders: a .vsi keeps its tiles in a "_name_" sub-folder and a .mrxs in a "name" sub-folder).</summary>
    public static IReadOnlyList<string> FindSlides(string folder) =>
        [.. Directory.EnumerateFiles(folder).Where(f => FromPath(f) != SlideFormat.Unknown).Order(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>
/// The two named quality choices. "Same as the source" never writes more detail than the source had (and never more than WebP 90, the setting
/// accepted with the old tool); "Smaller" takes 10 points off that (the default: smaller uploads are preferred, the maintainer 4 Dec 2026). The WebP number is worked out per file (see <see cref="WebpQuality"/>).
/// </summary>
public enum Quality
{
    Same = 0,
    Smaller = 1,
}

/// <summary>
/// The picture format the person prefers for the tiles. <see cref="Automatic"/> (the default): a scanner file that holds JPEG gets JPEG tiles at its own
/// quality (the same compression), any other file gets WebP. JPEG converts fast and ends up about the size of a JPEG source; WebP is smaller (about a quarter) and
/// slower to convert: people on a slow internet line should choose WebP.
/// </summary>
public enum PictureFormat
{
    Automatic = 0,
    Jpeg = 1,
    Webp = 2,
}

/// <summary>What the converter makes from a slide: the file for iPath (a .dzi.zip, can be sent to a case), or DICOM files for this PC (a folder, one file for each zoom level).</summary>
public enum ResultKind
{
    IPath = 0,
    Dicom = 1,
}

/// <summary>The format of the tiles in one result.</summary>
public enum TileFormat
{
    Webp,
    Jpeg,
}

public static class TileFormats
{
    /// <summary>The tile file extension and the value of the descriptor's Format attribute: webp, or jpg.</summary>
    public static string Extension(TileFormat format) => format == TileFormat.Jpeg ? "jpg" : "webp";

    public static string Label(TileFormat format) => format == TileFormat.Jpeg ? "JPEG" : "WebP";

    public static TileFormat Resolve(PictureFormat choice, SourceInfo source) => choice switch
    {
        PictureFormat.Jpeg => TileFormat.Jpeg,
        PictureFormat.Webp => TileFormat.Webp,
        _ => source.Kind == SourceKind.Jpeg ? TileFormat.Jpeg : TileFormat.Webp,
    };
}
