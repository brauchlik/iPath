namespace SlideConverter;

/// <summary>
/// Space a conversion needs, estimated before any work starts. Deliberately on the high side: a refused start is cheaper than a full disk.
/// The result is about the size of the scanner file (the converter lowers the quality when it would be bigger), so that size is the main guide;
/// the pixel count only caps the estimate for a file whose size says little (a mostly empty slide canvas).
/// </summary>
public static class DiskEstimate
{
    // WebP 90 on tissue is about 0.1 byte per pixel (public NDPI sample); the pyramid adds a third.
    private const double WebpBytesPerPixel = 0.12;
    private const double PyramidFactor = 1.34;
    // The lossless (zlib) intermediate of the VSI path: about 0.6 of the raw bytes for tissue.
    private const double IntermediateBytesPerPixelAndBand = 0.6;
    private const double Margin = 1.10;

    /// <summary>
    /// The finished zip. For a JPEG source the guard keeps it near the scanner file, so that size is the guide (at most what the pixels allow); for a source
    /// whose quality is not known, or a lossless one, the file size says nothing about the result (the guard is the very reason this estimate must be high),
    /// so the pixels decide.
    /// </summary>
    public static long OutputBytes(long width, long height, long sourceBytes, SourceKind kind)
    {
        var byPixels = width * height * WebpBytesPerPixel * PyramidFactor * Margin;
        if (kind != SourceKind.Jpeg)
        {
            return (long)byPixels;
        }
        var bySource = Math.Max(sourceBytes, 64L << 20) * 1.25;
        return (long)Math.Min(byPixels, bySource);
    }

    /// <summary>The tile folder that vips writes before the zip is made: as big as the zip.</summary>
    public static long TileFolderBytes(long width, long height, long sourceBytes, SourceKind kind) => OutputBytes(width, height, sourceBytes, kind);

    public static long IntermediateBytes(long width, long height) =>
        (long)(width * height * 3 * IntermediateBytesPerPixelAndBand * Margin);

    // JPEG tiles of a pyramid written at the quality of the source: about 0.35 byte per pixel (public slide, quality 90, pyramid included); noisy slides and quality 95 take more.
    private const double JpegBytesPerPixel = 0.6;

    /// <summary>
    /// The DICOM files (JPEG tiles, the whole pyramid). The picture file that is made first and the DICOM files exist side by side for a while,
    /// and both are about this big.
    /// </summary>
    public static long DicomBytes(long width, long height, long sourceBytes, SourceKind kind)
    {
        var byPixels = width * height * JpegBytesPerPixel * Margin;
        if (kind != SourceKind.Jpeg)
        {
            return (long)byPixels;
        }
        return (long)Math.Min(byPixels, Math.Max(sourceBytes, 64L << 20) * 1.5);
    }
}
