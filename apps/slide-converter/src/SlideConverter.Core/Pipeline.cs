using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using SlideConverter.Dicom;

namespace SlideConverter;

public enum Outcome
{
    Done,
    Failed,
    Cancelled,
}

/// <param name="Result">What is made: the iPath file (OutputPath is the .dzi.zip) or the DICOM files (OutputPath is the folder that holds them).</param>
/// <param name="SlideName">DICOM only: the name the person chose on purpose (changed from the original file name), written as the slide's identifier. Null while the name is still the scanner file's own: then a neutral identifier is written, because that name can identify a patient.</param>
public sealed record ConversionRequest(string Source, string OutputPath, Quality Quality, PictureFormat Format = PictureFormat.Automatic, ResultKind Result = ResultKind.IPath, string? SlideName = null);

/// <param name="Quality">The quality number (of the tile format) the tiles were written with.</param>
/// <param name="TileFormat">What the tiles are: WebP or JPEG.</param>
/// <param name="Lowered">The first try was bigger than the source and was written again at a lower quality (or still is bigger).</param>
/// <param name="BiggerThanSource">After lowering the quality twice the result is still bigger than the scanner file.</param>
/// <param name="SourceQualityUnknown">The quality of the scanner file could not be read: a middle quality was used.</param>
/// <param name="OverUploadLimit">The zip is bigger than iPath's upload limit (4 GB).</param>

public sealed record StepInfo(int Step, int Steps, string Name, double? Percent);

public sealed record ConversionResult(Outcome Outcome, ErrorKind Error, string Detail, long OutputBytes, int Pages, TimeSpan Elapsed, int Quality = 0, bool Lowered = false, bool BiggerThanSource = false, bool SourceQualityUnknown = false, bool OverUploadLimit = false, TileFormat TileFormat = TileFormat.Webp)
{
    public static ConversionResult Failure(ErrorKind kind, string detail, TimeSpan elapsed) => new(Outcome.Failed, kind, detail, 0, 0, elapsed);
}

public sealed class PipelineOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromHours(3);
    public int JavaMemoryMb { get; init; } = DefaultJavaMemoryMb();
    /// <summary>The tile size of the lossless intermediate of the VSI path (the tiles of the result are chosen from the size of the slide).</summary>
    public int TileSize { get; init; } = 256;
    /// <summary>Below this size of the scanner file the "not bigger than the source" guard is not applied (tests, tiny files).</summary>
    public long GuardMinSourceBytes { get; init; } = 1L << 20;

    /// <summary>
    /// Tiles whose every pixel is within this many levels (of 255) of white are not written by vips (empty glass) and are filled in by the packager with one
    /// shared white tile of the same format: the zip still holds every tile, and the time and the disk work of encoding the glass are saved. 0 switches it off.
    /// </summary>
    public int SkipBlanks { get; init; } = 5;

    /// <summary>Free bytes of the drive holding a path; long.MaxValue when unknown (a network share), then the check is skipped.</summary>
    public Func<string, long> FreeSpace { get; init; } = FreeSpaceOf;

    public static int DefaultJavaMemoryMb()
    {
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024);
        return (int)Math.Clamp(total / 2, 1024, 8192);
    }

    public static long FreeSpaceOf(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? long.MaxValue : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return long.MaxValue;
        }
    }
}

/// <summary>
/// The conversions (plan section 4.3, changed in CONV6): SVS, NDPI and MRXS go through vips openslide (level 0 only, so label and overview never
/// come along), VSI through Bio-Formats first (a lossless intermediate); then vips writes Deep Zoom tiles as WebP, the converter packs them into a
/// stored .dzi.zip from an allow-list, and the check step (own code) decides whether the zip is "done".
/// </summary>
public sealed partial class ConversionPipeline(Func<EngineSet> engineProvider, IProcessRunner runner, AppPaths paths, AppLog log, PipelineOptions? options = null, PartialRegistry? partials = null, JavaPaths? javaPaths = null)
{
    private readonly JavaPaths _javaPaths = javaPaths ?? JavaPaths.Default;

    private readonly PipelineOptions _options = options ?? new PipelineOptions();

    public ConversionPipeline(EngineSet engines, IProcessRunner runner, AppPaths paths, AppLog log, PipelineOptions? options = null, PartialRegistry? partials = null, JavaPaths? javaPaths = null)
        : this(() => engines, runner, paths, log, options, partials, javaPaths)
    {
    }

    /// <summary>Options and class paths other programs may have set for every Java on this PC; Bio-Formats must run with only ours.</summary>
    private static readonly string[] JavaEnvironmentToRemove = ["JAVA_TOOL_OPTIONS", "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS", "CLASSPATH"];

    /// <summary>Java output lines worth keeping for "Details": series structure and error lines. Anything else may be scanner metadata (barcode, case number).</summary>
    [GeneratedRegex(@"^(Series #\d+|Series count|\s*(Width|Height|Thumbnail series)\s*=|Checking file format|Exception in thread|Caused by:|java\.|loci\.|\s+at\s|Converted \d+/\d+ planes|\[done\]|Tile size)")]
    private static partial Regex JavaKeepLine();

    [GeneratedRegex(@"(\d{1,3})% complete")]
    private static partial Regex VipsPercent();

    /// <summary>
    /// Writes the Deep Zoom pyramid as WebP or JPEG tiles into "<paramref name="target"/>.dzi" and "<paramref name="target"/>_files". A scanner file is opened by
    /// OpenSlide with level 0 only (so label and overview never come along) and as RGB; the lossless TIFF that Bio-Formats made for a .vsi is a plain TIFF,
    /// which has none of these options (vips' TIFF loader refuses "level"), so it is opened as it is. No metadata goes into the tiles. JPEG tiles are baseline
    /// with their own Huffman tables (smaller), and the colour sampling is named (never left to the encoder, which would pick full colour from quality 90).
    /// </summary>
    public static IReadOnlyList<string> VipsWriteArguments(string source, string target, TileFormat format, int quality, int tileSize, bool scannerFile, bool reducedColour = true, int skipBlanks = 0, int blankValue = 255, bool keepAlpha = false)
    {
        var arguments = new List<string>
        {
            "dzsave",
            // A MIRAX is opened without "rgb": with "rgb" vips gives BLACK outside the scanned area, without it that area is opaque WHITE (measured on the public sample) and the alpha
            // band is dropped by dzsave for JPEG and WebP tiles alike (tiles have no alpha; the check refuses one), so the empty area is white like the glass of the other formats.
            scannerFile ? (keepAlpha ? $"{source}[level=0]" : $"{source}[level=0,rgb]") : source,
            target,
            "--tile-size", tileSize.ToString(CultureInfo.InvariantCulture),
            "--overlap", DziTiling.Overlap.ToString(CultureInfo.InvariantCulture),
            "--suffix", TileSuffix(format, quality, reducedColour),
            "--keep", "none",
        };
        if (skipBlanks > 0)
        {
            // Tiles that are empty (every pixel within the threshold of the background colour) are not written; the packager fills them in (see MakeBlankTileAsync).
            arguments.AddRange(["--skip-blanks", skipBlanks.ToString(CultureInfo.InvariantCulture), "--background", blankValue.ToString(CultureInfo.InvariantCulture)]);
        }
        else if (keepAlpha)
        {
            arguments.AddRange(["--background", "255"]);     // what dzsave flattens an alpha band onto
        }
        arguments.Add("--vips-progress");
        return arguments;
    }

    /// <summary>The file ending with the encoder options the tiles are written with (and the shared white tile, so that both are the same kind of picture).</summary>
    public static string TileSuffix(TileFormat format, int quality, bool reducedColour) => format == TileFormat.Jpeg
        ? string.Create(CultureInfo.InvariantCulture, $".jpg[Q={quality},keep=none,optimize-coding,interlace=false,subsample-mode={(reducedColour ? "on" : "off")}]")
        : string.Create(CultureInfo.InvariantCulture, $".webp[Q={quality},keep=none]");

    /// <summary>
    /// The shared tile for the tiles vips skipped as blank: a picture of the background colour (white, or black for a MIRAX) of the given size, written by vips
    /// itself with the same encoder options as the real tiles (so it is the same plain JPEG or WebP that the check accepts). Null when vips could not make it.
    /// </summary>
    internal async Task<(string? Path, RunResult? Failure)> MakeBlankTileAsync(string vips, string job, IReadOnlyDictionary<string, string> env, TileFormat format, int quality, bool reducedColour, int width, int height, int blankValue, CancellationToken cancel)
    {
        var w = width.ToString(CultureInfo.InvariantCulture);
        var h = height.ToString(CultureInfo.InvariantCulture);
        var tile = System.IO.Path.Combine(job, string.Create(CultureInfo.InvariantCulture, $"blank-{width}x{height}.{TileFormats.Extension(format)}"));
        var suffix = TileSuffix(format, quality, reducedColour);
        var options = suffix[suffix.IndexOf('[', StringComparison.Ordinal)..];
        var black = System.IO.Path.Combine(job, string.Create(CultureInfo.InvariantCulture, $"blank-{width}x{height}.v"));
        // Black is what vips makes; white is its inverse. The last step saves the tile (by its file name and the options of the real tiles).
        string[][] steps = blankValue == 0
            ? [["black", tile + options, w, h, "--bands", "3"]]
            : [["black", black, w, h, "--bands", "3"], ["invert", black, tile + options]];
        foreach (var arguments in steps)
        {
            var run = await runner.RunAsync(new ProcessSpec(vips, arguments, job, env, TimeSpan.FromMinutes(5)), null, cancel).ConfigureAwait(false);
            if (!run.Success)
            {
                return (null, run);
            }
        }
        DeleteQuietly(black);
        return File.Exists(tile) ? (tile, null) : (null, null);
    }

    /// <summary>
    /// The pixel size (micrometres per pixel, x and y) and the objective magnification of an OpenSlide file (CONV10), as the bytes of slide.json, or null when the file does not
    /// give a plausible pixel size. Only these three numbers are asked for, one field at a time (vipsheader -f), and only parsed as numbers: nothing else of the scanner's
    /// properties is read, and no text is ever copied. A VSI is not asked (nothing here reads Bio-Formats' scale yet).
    /// </summary>
    private async Task<byte[]?> ReadSlideJsonAsync(string vipsHeader, string source, string job, IReadOnlyDictionary<string, string> env, CancellationToken cancel)
    {
        async Task<double?> Field(string name)
        {
            var lines = new List<string>();
            var run = await runner.RunAsync(new ProcessSpec(vipsHeader, ["-f", name, source], job, env, TimeSpan.FromMinutes(2)), lines.Add, cancel).ConfigureAwait(false);
            // The value only when vipsheader printed exactly ONE short line: not the last line of two streams mixed together, and no long text held in memory.
            return run.Success && lines.Count == 1 && lines[0].Length <= 64
                && double.TryParse(lines[0].Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
        }

        var x = await Field("openslide.mpp-x").ConfigureAwait(false);
        var y = await Field("openslide.mpp-y").ConfigureAwait(false);
        var power = await Field("openslide.objective-power").ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        return SlideJson.Render(x, y, power);
    }

    /// <summary>Flattens an alpha channel onto white and keeps the file lossless and tiled (deflate), for the picture that goes to the tiles.</summary>
    public static IReadOnlyList<string> FlattenArguments(string source, string target, int tile, int white = 255) =>
    [
        "flatten",
        source,
        string.Create(CultureInfo.InvariantCulture, $"{target}[tile,tile-width={tile},tile-height={tile},bigtiff,compression=deflate]"),
        "--background", white.ToString(CultureInfo.InvariantCulture),
    ];

    public static IReadOnlyList<string> BioFormatsConvertArguments(int memoryMb, string jar, int series, int tile, string source, string target) =>
    [
        $"-Xmx{memoryMb}m",
        "-Djava.awt.headless=true",
        "-cp", jar,
        "loci.formats.tools.ImageConverter",
        "-no-upgrade", "-overwrite", "-bigtiff",
        "-series", series.ToString(CultureInfo.InvariantCulture),
        "-tilex", tile.ToString(CultureInfo.InvariantCulture),
        "-tiley", tile.ToString(CultureInfo.InvariantCulture),
        "-compression", "zlib",
        source, target,
    ];

    public static IReadOnlyList<string> BioFormatsInfoArguments(int memoryMb, string jar, string source) =>
    [
        $"-Xmx{memoryMb}m",
        "-Djava.awt.headless=true",
        "-cp", jar,
        "loci.formats.tools.ImageInfo",
        "-nopix", "-nometa", "-no-upgrade",
        source,
    ];

    public async Task<ConversionResult> RunAsync(ConversionRequest request, IProgress<StepInfo> progress, CancellationToken cancel)
    {
        var engines = engineProvider();
        var started = DateTime.UtcNow;
        TimeSpan Elapsed() => DateTime.UtcNow - started;
        var format = SlideFormats.FromPath(request.Source);
        var job = Path.Combine(paths.Work, "job-" + Guid.NewGuid().ToString("N"));
        var dicom = request.Result == ResultKind.Dicom;
        var partial = Path.Combine(Path.GetDirectoryName(request.OutputPath)!, "~slideconv-" + Guid.NewGuid().ToString("N")[..8] + (dicom ? PartialRegistry.DicomPartialEnding : ".part.dzi.zip"));
        var steps = format == SlideFormat.Vsi ? 5 : 4;
        var javaNames = new List<string>();
        long sourceBytes = 0;
        try
        {
            if (!File.Exists(request.Source))
            {
                return Fail(ErrorKind.FileMissing, "", Elapsed());
            }
            sourceBytes = new FileInfo(request.Source).Length;
            if (request.Source.Contains('[') || request.Source.Contains(']') || request.OutputPath.Contains('[') || request.OutputPath.Contains(']'))
            {
                return Fail(ErrorKind.NameHasBrackets, "", Elapsed());
            }
            if (format == SlideFormat.Unknown)
            {
                return Fail(ErrorKind.Unsupported, "extension", Elapsed());
            }
            if (!(format == SlideFormat.Vsi ? engines.CanConvertVsi : engines.CanConvertSvs))
            {
                return Fail(ErrorKind.EngineMissing, format == SlideFormat.Vsi ? "vips, java or bioformats" : "vips", Elapsed());
            }
            if (dicom && format == SlideFormat.Vsi)
            {
                // The pixel size of a .vsi is not read yet (Bio-Formats would have to be asked): said at once, not after the long unpacking.
                return Fail(ErrorKind.NoPixelSize, "", Elapsed());
            }
            log.Info($"start format={SlideFormats.Label(format)} size={AppLog.SizeBucket(sourceBytes)} quality={request.Quality}");
            Directory.CreateDirectory(job);
            Directory.CreateDirectory(Path.GetDirectoryName(request.OutputPath)!);
            var env = new Dictionary<string, string> { ["TMPDIR"] = job, ["TEMP"] = job, ["TMP"] = job };

            // Step 1: read the scanner file (size, and for VSI the series).
            progress.Report(new StepInfo(1, steps, "Reading the scanner file", null));
            long width, height;
            byte[]? slideJson = null;
            SlideSeries? series = null;
            if (format == SlideFormat.Vsi)
            {
                var folder = Path.Combine(Path.GetDirectoryName(request.Source)!, "_" + Path.GetFileNameWithoutExtension(request.Source) + "_");
                if (!Directory.Exists(folder))
                {
                    return Fail(ErrorKind.CompanionFolderMissing, "", Elapsed());
                }
                var javaSource = _javaPaths.For(request.Source);
                if (javaSource is null)
                {
                    return Fail(ErrorKind.NameNeedsSimpleCharacters, "", Elapsed());
                }
                javaNames.Add(javaSource);
                var lines = new List<string>();
                var info = await runner.RunAsync(
                    new ProcessSpec(engines.Java!, BioFormatsInfoArguments(_options.JavaMemoryMb, engines.BioFormatsJar!, javaSource), job, env, TimeSpan.FromMinutes(10), JavaEnvironmentToRemove),
                    lines.Add, cancel).ConfigureAwait(false);
                if (Interrupted(info, out var early, Elapsed()))
                {
                    return early!;
                }
                series = BioFormatsInfo.PickSlide(BioFormatsInfo.ParseSeries(lines));
                if (!info.Success || series is null)
                {
                    return Fail(Classify(info, ErrorKind.Unsupported), Redact(info.Tail.Where(l => JavaKeepLine().IsMatch(l)).ToList(), request, job, javaNames), Elapsed());
                }
                (width, height) = (series.Width, series.Height);
            }
            else
            {
                // MIRAX keeps Slidedat.ini and the data files in a folder named like the file, next to it.
                if (format == SlideFormat.Mrxs
                    && !Directory.Exists(Path.Combine(Path.GetDirectoryName(request.Source)!, Path.GetFileNameWithoutExtension(request.Source))))
                {
                    return Fail(ErrorKind.MrxsFolderMissing, "", Elapsed());
                }
                var lines = new List<string>();
                var info = await runner.RunAsync(
                    new ProcessSpec(engines.VipsHeader!, ["-f", "width", "-f", "height", request.Source], job, env, TimeSpan.FromMinutes(2)),
                    lines.Add, cancel).ConfigureAwait(false);
                if (Interrupted(info, out var early, Elapsed()))
                {
                    return early!;
                }
                if (!info.Success || lines.Count < 2
                    || !long.TryParse(lines[^2], NumberStyles.None, CultureInfo.InvariantCulture, out width)
                    || !long.TryParse(lines[^1], NumberStyles.None, CultureInfo.InvariantCulture, out height))
                {
                    return Fail(Classify(info, ErrorKind.Unsupported), Redact(info.Tail, request, job, javaNames), Elapsed());
                }
                slideJson = await ReadSlideJsonAsync(engines.VipsHeader!, request.Source, job, env, cancel).ConfigureAwait(false);
                if (dicom && slideJson is null)
                {
                    return Fail(ErrorKind.NoPixelSize, "", Elapsed());
                }
            }

            // How the scanner file is compressed decides the quality (and the disk estimate): look before any work starts.
            var source = SourceInspector.Inspect(format, request.Source);
            var tileSize = dicom ? WholeSlideDicom.TileSize : DziTiling.ChooseTileSize(width, height);
            if (dicom && WholeSlideDicom.TileCount(width, height) > WholeSlideDicom.MaxTilesPerLevel)
            {
                log.Info($"stop reason=too-large-dicom pixels={width * height}");
                return Fail(ErrorKind.DicomTooLarge, "", Elapsed());
            }
            if (tileSize == 0)
            {
                log.Info($"stop reason=too-large pixels={width * height}");
                return Fail(ErrorKind.SlideTooLarge, "", Elapsed());
            }

            // Disk space, before any work starts (plan 4.3).
            var sourceTotal = SourceInspector.TotalBytes(format, request.Source);
            var outputNeed = dicom ? DiskEstimate.DicomBytes(width, height, sourceTotal, source.Kind) : DiskEstimate.OutputBytes(width, height, sourceTotal, source.Kind);
            // The tile folder and the zip exist side by side for a while: the work folder holds a second copy of the output.
            var workNeed = dicom ? outputNeed : DiskEstimate.TileFolderBytes(width, height, sourceTotal, source.Kind) + (format == SlideFormat.Vsi ? DiskEstimate.IntermediateBytes(width, height) : 0);
            var outputDrive = Path.GetPathRoot(Path.GetFullPath(request.OutputPath));
            var workDrive = Path.GetPathRoot(Path.GetFullPath(job));
            var sameDrive = string.Equals(outputDrive, workDrive, StringComparison.OrdinalIgnoreCase);
            if (_options.FreeSpace(request.OutputPath) < (sameDrive ? outputNeed + workNeed : outputNeed)
                || (!sameDrive && _options.FreeSpace(job) < workNeed))
            {
                log.Info($"stop reason=space pixels={width * height}");
                return Fail(ErrorKind.NotEnoughSpace, $"needs about {AppLog.SizeBucket(outputNeed + workNeed)}", Elapsed());
            }

            // VSI: step 2, Bio-Formats unpacks the chosen series.
            var vipsInput = request.Source;
            // Skipping blank tiles compares with white (255): sure for the 8-bit picture of an OpenSlide format; for a VSI only when its picture is 8-bit too (checked below).
            var skipBlanks = format == SlideFormat.Vsi ? 0 : _options.SkipBlanks;
            // What an empty tile looks like: white (the glass of an SVS or NDPI, the area outside a MIRAX scan; see VipsWriteArguments).
            const int blankValue = 255;
            if (format == SlideFormat.Vsi)
            {
                progress.Report(new StepInfo(2, steps, "Unpacking the scanner file", null));
                var intermediate = Path.Combine(job, "intermediate.ome.tif");
                var javaSource = _javaPaths.For(request.Source);
                var javaIntermediate = _javaPaths.For(intermediate);
                if (javaSource is null || javaIntermediate is null)
                {
                    return Fail(ErrorKind.NameNeedsSimpleCharacters, "", Elapsed());
                }
                javaNames.Add(javaSource);
                javaNames.Add(javaIntermediate);
                var convert = await runner.RunAsync(
                    new ProcessSpec(engines.Java!, BioFormatsConvertArguments(_options.JavaMemoryMb, engines.BioFormatsJar!, series!.Index, _options.TileSize, javaSource, javaIntermediate), job, env, _options.Timeout, JavaEnvironmentToRemove),
                    null, cancel).ConfigureAwait(false);
                if (!convert.Success && !convert.Cancelled && !convert.TimedOut)
                {
                    convert = convert with { Tail = [.. convert.Tail.Where(l => JavaKeepLine().IsMatch(l))] };
                }
                if (Interrupted(convert, out var early, Elapsed()))
                {
                    return early!;
                }
                if (!convert.Success)
                {
                    return Fail(Classify(convert, ErrorKind.EngineFailed), Redact(convert.Tail, request, job, javaNames), Elapsed());
                }
                vipsInput = intermediate;

                // A picture with an alpha channel would make vips write WebP tiles with an alpha chunk (which the check refuses) and JPEG tiles that are flattened by
                // the encoder on its own background: look, and flatten it onto white ourselves, in a lossless file, before the tiles.
                var bandLines = new List<string>();
                var bands = await runner.RunAsync(new ProcessSpec(engines.VipsHeader!, ["-f", "bands", "-f", "format", intermediate], job, env, TimeSpan.FromMinutes(2)), bandLines.Add, cancel).ConfigureAwait(false);
                if (Interrupted(bands, out var bandEarly, Elapsed()))
                {
                    return bandEarly!;
                }
                if (bands.Success && bandLines.Count >= 2 && bandLines[^1].Trim() == "uchar")
                {
                    skipBlanks = _options.SkipBlanks;
                }
                if (bands.Success && bandLines.Count >= 2 && int.TryParse(bandLines[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var bandCount) && bandCount is 2 or 4)
                {
                    var flat = Path.Combine(job, "flat.tif");
                    // The flattened copy exists next to the intermediate until that is deleted: the room for it is checked first.
                    if (_options.FreeSpace(job) < new FileInfo(intermediate).Length)
                    {
                        return Fail(ErrorKind.NotEnoughSpace, $"needs about {AppLog.SizeBucket(new FileInfo(intermediate).Length)} to prepare the picture", Elapsed());
                    }
                    // White is the top value of the picture's bit depth: 255 for 8 bit, 65535 for 16 bit.
                    var white = bandLines[^1].Trim() is "ushort" or "short" ? 65535 : 255;
                    var flatten = await runner.RunAsync(
                        new ProcessSpec(engines.Vips!, FlattenArguments(intermediate, flat, _options.TileSize, white), job, env, _options.Timeout), null, cancel).ConfigureAwait(false);
                    if (Interrupted(flatten, out var flatEarly, Elapsed()))
                    {
                        return flatEarly!;
                    }
                    if (!flatten.Success)
                    {
                        return Fail(Classify(flatten, ErrorKind.EngineFailed), Redact(flatten.Tail, request, job, javaNames), Elapsed());
                    }
                    DeleteQuietly(intermediate);
                    vipsInput = flat;
                }
            }

            if (dicom)
            {
                return await WriteDicomAsync(request, engines, job, env, vipsInput, format, source, slideJson!, partial, progress, steps, started, cancel).ConfigureAwait(false);
            }

            // Write the tiles. The quality never goes above what the source had; and when the result would be bigger than the scanner file (or than iPath takes),
            // it is written again lower.
            var tileFormat = TileFormats.Resolve(request.Format, source);
            var quality = TileQuality.Choose(tileFormat, request.Quality, source);
            var reducedColour = TileQuality.ReducedColour(source);
            var writeStep = format == SlideFormat.Vsi ? 3 : 2;
            var tiles = Path.Combine(job, DziTiling.Name);
            var limit = Math.Min(sourceTotal >= _options.GuardMinSourceBytes ? sourceTotal : long.MaxValue, DziTiling.MaxZipBytes);
            var lowered = false;
            var bigger = false;
            var overLimit = false;
            long tileBytes;
            Dictionary<(int Width, int Height), string>? blankTiles = null;
            log.Info($"source kind={source.Kind} jpegQuality={source.JpegQuality?.ToString(CultureInfo.InvariantCulture) ?? "-"} chromaReduced={source.ChromaReduced?.ToString() ?? "-"} writing {TileFormats.Label(tileFormat)} quality={quality} tile={tileSize}");
            for (var attempt = 0; ; attempt++)
            {
                var stepName = attempt == 0 ? "Writing the Slide Scan" : "Writing the Slide Scan again, lower, so that it is not bigger than the scanner file";
                progress.Report(new StepInfo(writeStep, steps, stepName, 0));
                var best = 0.0;
                RunResult write;
                while (true)
                {
                    best = 0.0;
                    write = await runner.RunAsync(
                        new ProcessSpec(engines.Vips!, VipsWriteArguments(vipsInput, tiles, tileFormat, quality, tileSize, format != SlideFormat.Vsi, reducedColour, skipBlanks, blankValue, keepAlpha: format == SlideFormat.Mrxs), job, env, _options.Timeout),
                        line =>
                        {
                            if (VipsPercent().Match(line) is { Success: true } m
                                && double.TryParse(m.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p / 100 > best)
                            {
                                best = p / 100;
                                progress.Report(new StepInfo(writeStep, steps, stepName, Math.Min(best, 1)));
                            }
                        },
                        cancel).ConfigureAwait(false);
                    if (write.Success || skipBlanks == 0 || write.Cancelled || write.TimedOut || cancel.IsCancellationRequested)
                    {
                        break;
                    }
                    // A slide that is blank from edge to edge leaves vips with no tile at all, and it then fails when it writes its properties file: once more, without skipping.
                    log.Info("again without skipping blank tiles");
                    skipBlanks = 0;
                    AppPaths.TryDelete(tiles + "_files");
                    DeleteQuietly(tiles + ".dzi");
                }
                if (Interrupted(write, out var interrupted, Elapsed()))
                {
                    return interrupted!;
                }
                if (!write.Success)
                {
                    return Fail(Classify(write, ErrorKind.EngineFailed), Redact(write.Tail, request, job, javaNames), Elapsed());
                }
                tileBytes = DziPackager.TileBytes(tiles, tileFormat, out var tileCount);
                blankTiles = null;
                if (skipBlanks > 0 && DziPackager.MissingTileSizes(tiles) is { Count: > 0 } missingSizes)
                {
                    // Vips left out the tiles that are empty: they are filled in when packing with a shared tile of the background colour, one for each size a tile has
                    // (inner tiles, tiles on the edge and the tiny ones of the low levels), so the zip holds every tile and costs what the blank tiles would have cost.
                    blankTiles = [];
                    long skippedBlank = 0;
                    foreach (var (size, count) in missingSizes)
                    {
                        var made = await MakeBlankTileAsync(engines.Vips!, job, env, tileFormat, quality, reducedColour, size.Width, size.Height, blankValue, cancel).ConfigureAwait(false);
                        if (made.Failure is not null && Interrupted(made.Failure, out var blankEarly, Elapsed()))
                        {
                            return blankEarly!;
                        }
                        if (made.Path is null)
                        {
                            return Fail(ErrorKind.EngineFailed, made.Failure is null ? "the tile of the background colour could not be made" : Redact(made.Failure.Tail, request, job, javaNames), Elapsed());
                        }
                        blankTiles[size] = made.Path;
                        tileBytes += count * new FileInfo(made.Path).Length;
                        skippedBlank += count;
                    }
                    tileCount += skippedBlank;
                    log.Info($"blank tiles skipped={skippedBlank} of={tileCount}");
                }
                var zipBytes = tileBytes + (tileCount + 1) * DziTiling.EntryOverheadBytes;
                overLimit = zipBytes > DziTiling.MaxZipBytes;
                bigger = zipBytes > limit;
                if (!bigger || quality <= WebpQuality.Lowest || attempt >= 2)
                {
                    break;
                }
                log.Info($"result bigger than the limit: again lower from quality={quality}");
                lowered = true;
                quality = Math.Min(quality, Math.Max(WebpQuality.Lowest, quality - 10));
                AppPaths.TryDelete(tiles + "_files");
                DeleteQuietly(tiles + ".dzi");
                // The tiles of the next round take about as much room as these did.
                if (_options.FreeSpace(job) < tileBytes)
                {
                    return Fail(ErrorKind.NotEnoughSpace, $"needs about {AppLog.SizeBucket(tileBytes)}", Elapsed());
                }
            }

            // Pack the tiles into the stored zip (only what is on the allow-list), then check it.
            if (_options.FreeSpace(request.OutputPath) < tileBytes + (tileBytes >> 5) + (64L << 20))
            {
                return Fail(ErrorKind.NotEnoughSpace, $"needs about {AppLog.SizeBucket(tileBytes)}", Elapsed());
            }
            progress.Report(new StepInfo(steps - 1, steps, "Packing the tiles", null));
            partials?.Add(partial);
            try
            {
                await Task.Run(() => DziPackager.Pack(tiles, partial, cancel, blankTiles, slideJson), cancel).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return Fail(ErrorKind.CheckFailed, "the tiles could not be packed", Elapsed());
            }
            AppPaths.TryDelete(tiles + "_files");
            progress.Report(new StepInfo(steps, steps, "Checking the result", null));
            var check = await Task.Run(() => OutputCheck.Verify(partial), cancel).ConfigureAwait(false);
            if (!check.Ok)
            {
                log.Error($"check problem={check.Problem}");
                return Fail(ErrorKind.CheckFailed, check.Detail, Elapsed());
            }
            try
            {
                File.Move(partial, request.OutputPath, overwrite: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return Fail(ErrorKind.CouldNotWrite, e.GetType().Name, Elapsed());
            }
            var bytes = new FileInfo(request.OutputPath).Length;
            log.Info($"done format={SlideFormats.Label(format)} tiles={TileFormats.Label(tileFormat)} levels={check.Pages} count={check.Tiles} quality={quality} out={AppLog.SizeBucket(bytes)} lowered={lowered} bigger={bigger} seconds={(int)Elapsed().TotalSeconds}");
            return new ConversionResult(Outcome.Done, ErrorKind.None, "", bytes, check.Pages, Elapsed(), quality, lowered, bigger, source.Kind == SourceKind.Unknown, overLimit, tileFormat);
        }
        catch (OperationCanceledException)
        {
            return new ConversionResult(Outcome.Cancelled, ErrorKind.Cancelled, "", 0, 0, Elapsed());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fail(ErrorKind.CouldNotWrite, e.GetType().Name, Elapsed());
        }
        finally
        {
            DeleteQuietly(partial);
            if (dicom)
            {
                AppPaths.TryDelete(partial);
            }
            partials?.Remove(partial);
            AppPaths.TryDelete(job);
        }

        ConversionResult Fail(ErrorKind kind, string detail, TimeSpan elapsed)
        {
            log.Error($"failed kind={kind} format={SlideFormats.Label(format)} size={AppLog.SizeBucket(sourceBytes)}");
            return ConversionResult.Failure(kind, detail, elapsed);
        }
    }


    /// <summary>
    /// The DICOM result (since 0.8.1): vips writes one pyramidal JPEG TIFF (tiles of a fixed size, edge tiles complete, which the Deep Zoom tiles are not), then the
    /// files are made from its tiles without decoding them (see <see cref="WholeSlideDicom"/>), in a folder that is renamed into place when it is complete.
    /// </summary>
    private async Task<ConversionResult> WriteDicomAsync(ConversionRequest request, EngineSet engines, string job, IReadOnlyDictionary<string, string> env, string vipsInput,
        SlideFormat format, SourceInfo source, byte[] slideJson, string partial, IProgress<StepInfo> progress, int steps, DateTime started, CancellationToken cancel)
    {
        TimeSpan Elapsed() => DateTime.UtcNow - started;
        if (!SlideJson.TryRead(slideJson, out var mppX, out var mppY, out var power))
        {
            log.Error($"failed kind={ErrorKind.NoPixelSize} format={SlideFormats.Label(format)} size={AppLog.SizeBucket(0)}");
            return ConversionResult.Failure(ErrorKind.NoPixelSize, "", Elapsed());
        }
        var quality = TileQuality.Choose(TileFormat.Jpeg, request.Quality, source);
        log.Info($"source kind={source.Kind} jpegQuality={source.JpegQuality?.ToString(CultureInfo.InvariantCulture) ?? "-"} chromaReduced={source.ChromaReduced?.ToString() ?? "-"} writing {TileFormats.Label(TileFormat.Jpeg)} quality={quality} tile={WholeSlideDicom.TileSize}");

        // Step 2: the picture file.
        var tiff = Path.Combine(job, "pyramid.tif");
        const string stepName = "Preparing the picture";
        progress.Report(new StepInfo(2, steps, stepName, 0));
        var best = 0.0;
        var write = await runner.RunAsync(
            new ProcessSpec(engines.Vips!, DicomTiffArguments(vipsInput, tiff, quality, format != SlideFormat.Vsi, format == SlideFormat.Mrxs), job, env, _options.Timeout),
            line =>
            {
                if (VipsPercent().Match(line) is { Success: true } m
                    && double.TryParse(m.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p / 100 > best)
                {
                    best = p / 100;
                    progress.Report(new StepInfo(2, steps, stepName, Math.Min(best, 1)));
                }
            },
            cancel).ConfigureAwait(false);
        if (Interrupted(write, out var interrupted, Elapsed()))
        {
            return interrupted!;
        }
        if (!write.Success)
        {
            log.Error($"failed kind={Classify(write, ErrorKind.EngineFailed)} format={SlideFormats.Label(format)} size={AppLog.SizeBucket(0)}");
            return ConversionResult.Failure(Classify(write, ErrorKind.EngineFailed), Redact(write.Tail, request, job), Elapsed());
        }

        // Step 3: the DICOM files, into a folder that does not have its name yet.
        progress.Report(new StepInfo(3, steps, "Writing the DICOM files", 0));
        partials?.Add(partial);
        Directory.CreateDirectory(partial);
        var name = Path.GetFileName(request.OutputPath);
        var baseName = name.EndsWith(NameRules.DicomEnding, StringComparison.OrdinalIgnoreCase) ? name[..^NameRules.DicomEnding.Length] : name;
        var jobInfo = new DicomJob(tiff, partial, baseName, request.SlideName, mppX, mppY, power, SoftwareVersion(), DateTimeOffset.Now);
        IReadOnlyList<string> files;
        try
        {
            files = await Task.Run(() => WholeSlideDicom.Write(jobInfo, new Progress<double>(p => progress.Report(new StepInfo(3, steps, "Writing the DICOM files", p))), cancel), cancel).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            log.Error($"failed kind={ErrorKind.CheckFailed} format={SlideFormats.Label(format)} size={AppLog.SizeBucket(0)}");
            return ConversionResult.Failure(ErrorKind.CheckFailed, "the picture could not be turned into DICOM files", Elapsed());
        }
        AppPaths.TryDelete(job);

        // Step 4: look at what was written (every file there, each a DICOM file of the right size), then give the folder its name.
        progress.Report(new StepInfo(steps, steps, "Checking the result", null));
        var bytes = 0L;
        foreach (var file in files)
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length < 1024)
            {
                log.Error("check problem=dicom_file_missing");
                return ConversionResult.Failure(ErrorKind.CheckFailed, "a DICOM file is missing", Elapsed());
            }
            bytes += info.Length;
        }
        try
        {
            Directory.Move(partial, request.OutputPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ConversionResult.Failure(ErrorKind.CouldNotWrite, e.GetType().Name, Elapsed());
        }
        log.Info($"dicom done levels={files.Count} quality={quality} out={AppLog.SizeBucket(bytes)} seconds={(int)Elapsed().TotalSeconds}");
        return new ConversionResult(Outcome.Done, ErrorKind.None, "", bytes, files.Count, Elapsed(), quality, TileFormat: TileFormat.Jpeg);
    }

    /// <summary>
    /// Writes the pyramid as one tiled JPEG TIFF: the 256-pixel tiles of every zoom level, edge tiles complete. A scanner file is opened by OpenSlide at level 0 only (so label and
    /// overview never come along) and as RGB; a MIRAX is opened with its alpha band (white outside the scan) and flattened onto white by vips, like the Deep Zoom path.
    /// </summary>
    public static IReadOnlyList<string> DicomTiffArguments(string source, string target, int quality, bool scannerFile, bool keepAlpha)
    {
        var arguments = new List<string>
        {
            "tiffsave",
            scannerFile ? (keepAlpha ? $"{source}[level=0]" : $"{source}[level=0,rgb]") : source,
            target,
            "--compression", "jpeg",
            "--Q", quality.ToString(CultureInfo.InvariantCulture),
            "--tile", "--tile-width", WholeSlideDicom.TileSize.ToString(CultureInfo.InvariantCulture), "--tile-height", WholeSlideDicom.TileSize.ToString(CultureInfo.InvariantCulture),
            "--pyramid", "--bigtiff", "--keep", "none",
        };
        if (keepAlpha)
        {
            arguments.AddRange(["--background", "255"]);
        }
        arguments.Add("--vips-progress");
        return arguments;
    }

    private static string SoftwareVersion()
    {
        var info = typeof(ConversionPipeline).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
        var plus = info.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? info[..plus] : info;
    }

    private bool Interrupted(RunResult result, out ConversionResult? outcome, TimeSpan elapsed)
    {
        if (result.Cancelled)
        {
            outcome = new ConversionResult(Outcome.Cancelled, ErrorKind.Cancelled, "", 0, 0, elapsed);
            return true;
        }
        if (result.StartFailed)
        {
            outcome = ConversionResult.Failure(ErrorKind.EngineMissing, "a program did not start", elapsed);
            return true;
        }
        if (result.TimedOut)
        {
            outcome = ConversionResult.Failure(ErrorKind.TimedOut, "", elapsed);
            return true;
        }
        outcome = null;
        return false;
    }

    internal static ErrorKind Classify(RunResult result, ErrorKind fallback)
    {
        var text = string.Join('\n', result.Tail);
        if (text.Contains("OutOfMemoryError", StringComparison.OrdinalIgnoreCase) || text.Contains("out of memory", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorKind.OutOfMemory;
        }
        if (text.Contains("No space left", StringComparison.OrdinalIgnoreCase) || text.Contains("not enough space", StringComparison.OrdinalIgnoreCase)
            || text.Contains("disk full", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorKind.NotEnoughSpace;
        }
        if (text.Contains("not a known file format", StringComparison.OrdinalIgnoreCase) || text.Contains("UnknownFormatException", StringComparison.Ordinal))
        {
            return ErrorKind.Unsupported;
        }
        return fallback;
    }

    /// <summary>
    /// The text behind "Details": the end of the engine output with file and folder names replaced, because engines
    /// print the input path. It stays in memory and is shown only when the user asks; it is never logged.
    /// </summary>
    internal static string Redact(IReadOnlyList<string> tail, ConversionRequest request, string jobFolder, IReadOnlyList<string>? otherNames = null)
    {
        var text = string.Join('\n', tail.TakeLast(12));
        var sourceFolder = Path.GetDirectoryName(request.Source);
        var outFolder = Path.GetDirectoryName(request.OutputPath);
        var replacements = new List<(string? From, string To)>
        {
            (request.Source, "<input>"),
            (request.OutputPath, "<output>"),
            (jobFolder, "<work>"),
            (sourceFolder, "<folder>"),
            (outFolder, "<folder>"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "<home>"),
        };
        foreach (var other in otherNames ?? [])
        {
            replacements.Add((other, "<input>"));
            replacements.Add((Path.GetDirectoryName(other), "<folder>"));
        }
        foreach (var (from, to) in replacements)
        {
            if (!string.IsNullOrEmpty(from) && from.Length > 2)
            {
                text = text.Replace(from, to, StringComparison.OrdinalIgnoreCase);
            }
        }
        // The file name itself, also when it is one or two characters long ("A1.svs"): then only as a whole word.
        foreach (var name in new[] { Path.GetFileName(request.Source), Path.GetFileNameWithoutExtension(request.Source) }
                     .Concat((otherNames ?? []).Select(Path.GetFileName)).Where(n => !string.IsNullOrEmpty(n)).Distinct().OrderByDescending(n => n!.Length))
        {
            text = name!.Length > 2
                ? text.Replace(name, "<input>", StringComparison.OrdinalIgnoreCase)
                : Regex.Replace(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(name) + @"(?![\p{L}\p{N}])", "<input>", RegexOptions.IgnoreCase);
        }
        return text;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
