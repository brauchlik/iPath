using SlideConverter.Testing;

// Stand-in for vips / vipsheader / java. The behaviour is written into the first line of the SOURCE file the test
// creates, e.g. "behavior=fail width=20000 height=15000" (so tests can run in parallel, no shared state):
//   ok            works
//   slow          sleeps a minute (cancel and timeout tests)
//   fail          prints an error line and exits 1
//   memory        prints a Java out-of-memory line and exits 1
//   plain-output  vips writes a stripped, non-pyramid file (the check step must refuse it)
//   leaky-output  vips writes a valid pyramid with a description (the check step must refuse it)
//   no-series     the Bio-Formats info lists no series
// The fake vips reads the same line from its input (for the VSI path the fake ImageConverter copies it into the intermediate).
static Dictionary<string, string> Spec(string path)
{
    var result = new Dictionary<string, string>();
    try
    {
        using var reader = new StreamReader(path);
        foreach (var part in (reader.ReadLine() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0)
            {
                result[part[..eq]] = part[(eq + 1)..];
            }
        }
    }
    catch (IOException)
    {
    }
    return result;
}

static string Behavior(Dictionary<string, string> spec) => spec.GetValueOrDefault("behavior", "ok");
static long Dim(Dictionary<string, string> spec, string key, long fallback) => long.TryParse(spec.GetValueOrDefault(key), out var v) ? v : fallback;

static async Task<int> Misbehave(string behavior, string source)
{
    if (behavior == "slow")
    {
        Console.WriteLine("working");
        await Task.Delay(TimeSpan.FromMinutes(1));
        return 0;
    }
    if (behavior == "fail")
    {
        Console.Error.WriteLine($"openslide: cannot read {source}: broken");
        return 1;
    }
    if (behavior == "memory")
    {
        Console.Error.WriteLine("Exception in thread \"main\" java.lang.OutOfMemoryError: Java heap space");
        return 1;
    }
    return -1;
}

if (args.Length >= 2 && args[0] == "--print-env")
{
    Console.WriteLine(Environment.GetEnvironmentVariable(args[1]) ?? "<unset>");
    return 0;
}

if (args.Length >= 1 && args[0] == "-f")
{
    // vipsheader -f width -f height <file>   or   -f bands <file>
    var spec = Spec(args[^1]);
    if (await Misbehave(Behavior(spec), args[^1]) is var bad and >= 0)
    {
        return bad;
    }
    if (args.Length >= 2 && args[1].StartsWith("openslide.", StringComparison.Ordinal))
    {
        // vipsheader -f openslide.mpp-x <file>: the value from the stand-in's first line ("mppx=0.5"), or the failure of a missing field.
        var key = args[1] switch { "openslide.mpp-x" => "mppx", "openslide.mpp-y" => "mppy", "openslide.objective-power" => "power", _ => "" };
        if (key.Length == 0 || !spec.TryGetValue(key, out var value))
        {
            Console.Error.WriteLine($"vipsheader: field \"{args[1]}\" not found");
            return 1;
        }
        Console.WriteLine(value);
        return 0;
    }
    if (args.Length >= 2 && args[1] == "bands")
    {
        // vipsheader -f bands -f format <file>: one line for each
        Console.WriteLine(Dim(spec, "bands", 3));
        Console.WriteLine(spec.GetValueOrDefault("format", "uchar"));
        return 0;
    }
    Console.WriteLine(Dim(spec, "width", 20000));
    Console.WriteLine(Dim(spec, "height", 15000));
    return 0;
}

if (args.Contains("loci.formats.tools.ImageInfo"))
{
    var spec = Spec(args[^1]);
    if (await Misbehave(Behavior(spec), args[^1]) is var bad and >= 0)
    {
        return bad;
    }
    if (Behavior(spec) == "meta-fail")
    {
        // Bio-Formats prints the scanner's own metadata (barcode, case number) before it fails.
        Console.WriteLine("Checking file format [Olympus CellSens VSI]");
        Console.WriteLine("Barcode = 4711-SECRET");
        Console.WriteLine("Case number = X-99-1234");
        Console.Error.WriteLine("java.lang.RuntimeException: could not read the file");
        return 1;
    }
    if (Behavior(spec) != "no-series")
    {
        Console.WriteLine("Checking file format [Olympus CellSens VSI]");
        Console.WriteLine("Series count = 3");
        Series(0, Dim(spec, "width", 20000), Dim(spec, "height", 15000), false);
        Series(1, 2400, 1100, false);
        Series(2, 387, 463, true);
    }
    return 0;
}

if (args.Contains("loci.formats.tools.ImageConverter"))
{
    var source = args[^2];
    var spec = Spec(source);
    if (await Misbehave(Behavior(spec), source) is var bad and >= 0)
    {
        return bad;
    }
    // The intermediate carries the spec line on to the fake vips.
    File.WriteAllText(args[^1], File.ReadLines(source).FirstOrDefault() ?? "");
    Console.WriteLine("[done]");
    return 0;
}

if (args.Length >= 3 && args[0] == "flatten")
{
    // vips flatten <in> <out>[options] --background 255: the fake copies the spec line and says nothing else; bands are 3 afterwards.
    var target = args[2];
    var bracket = target.IndexOf('[');
    File.WriteAllText(bracket >= 0 ? target[..bracket] : target, (File.ReadLines(args[1]).FirstOrDefault() ?? "").Replace("bands=4", "bands=3").Replace("bands=2", "bands=3"));
    return 0;
}

if (args.Length >= 5 && args[0] == "black")
{
    // vips black <out> <w> <h> --bands 3 : out is a small marker file, or (a black MIRAX tile) the tile itself ("name.jpg[options]").
    WriteBlank(args[1], int.Parse(args[2]), int.Parse(args[3]));
    return 0;
}
if (args.Length >= 3 && args[0] == "invert")
{
    WriteBlank(args[2], 256, 256);
    return 0;
}
if (args.Length >= 3 && args[0] == "copy")
{
    WriteBlank(args[2], 256, 256);
    return 0;
}
if (args.Length >= 3 && args[0] == "tiffsave")
{
    // vips tiffsave "<input>[level=0,rgb]" <target> --compression jpeg --Q n --tile --pyramid ...: the stand-in copies a small real pyramid file (the DICOM tests ship one).
    var input = args[1];
    var bracket = input.IndexOf('[');
    if (bracket >= 0)
    {
        input = input[..bracket];
    }
    var spec = Spec(input);
    for (var p = 1; p <= 10; p++)
    {
        Console.Error.Write($"vips temp-2: {p * 10}% complete\r");
    }
    if (await Misbehave(Behavior(spec), input) is var bad and >= 0)
    {
        return bad;
    }
    File.Copy(Path.Combine(AppContext.BaseDirectory, "Dicom", "pyramid-small.tif"), args[2], true);
    return 0;
}
if (args.Length >= 3 && args[0] == "dzsave")
{
    // vips dzsave "<input>[level=0,rgb]" <target> --tile-size N --overlap 1 --suffix ".webp[Q=n,keep=none]" --keep none
    var input = args[1];
    var bracket = input.IndexOf('[');
    if (bracket >= 0)
    {
        input = input[..bracket];
    }
    var spec = Spec(input);
    var behavior = Behavior(spec);
    var target = args[2];
    var tileSize = int.Parse(ArgAfter("--tile-size") ?? "254");
    var suffix = ArgAfter("--suffix") ?? ".webp[Q=75]";
    var jpeg = suffix.StartsWith(".jpg", StringComparison.Ordinal);
    var reduced = !suffix.Contains("subsample-mode=off", StringComparison.Ordinal);
    var quality = int.TryParse(System.Text.RegularExpressions.Regex.Match(suffix, @"Q=(\d+)").Groups[1].Value, out var q) ? q : 75;
    for (var p = 1; p <= 10; p++)
    {
        Console.Error.Write($"vips temp-2: {p * 10}% complete\r");
    }
    if (await Misbehave(behavior, input) is var bad and >= 0)
    {
        return bad;
    }
    // The picture the fake writes is small whatever the header says (a real pyramid of 20000 x 15000 would be thousands of files).
    var width = Dim(spec, "outwidth", 700);
    var height = Dim(spec, "outheight", 500);
    var unit = Dim(spec, "qunit", 1);
    var top = 0;
    while ((1L << top) < Math.Max(width, height))
    {
        top++;
    }
    var files = target + "_files";
    var missing = behavior == "missing-tile";
    // "blanks=K" in the first line of the stand-in slide: with --skip-blanks the fake leaves out every K-th tile (as vips does for empty glass) and the whole of level 0.
    var skipBlanks = ArgAfter("--skip-blanks") is not null;
    if (skipBlanks && Behavior(spec) == "blank-fail")
    {
        // A slide that is blank from edge to edge: vips has no tile to write and fails on its properties file.
        Console.Error.WriteLine("vips__file_open_write: unable to open file \"./t_files/vips-properties.xml\" for writing");
        return 1;
    }
    var blanks = skipBlanks ? Dim(spec, "blanks", 0) : 0;
    for (var level = 0; level <= top; level++)
    {
        var shift = top - level;
        var lw = Math.Max(1, (width + (1L << shift) - 1) >> shift);
        var lh = Math.Max(1, (height + (1L << shift) - 1) >> shift);
        if (!(blanks > 0 && level == 0))
        {
            Directory.CreateDirectory(Path.Combine(files, level.ToString()));
        }
        for (var x = 0L; x < (lw + tileSize - 1) / tileSize; x++)
        {
            for (var y = 0L; y < (lh + tileSize - 1) / tileSize; y++)
            {
                if (missing && level == top && x == 0 && y == 0)
                {
                    continue;
                }
                if (blanks > 0 && (level == 0 || (x + y) % blanks == blanks - 1))
                {
                    continue;
                }
                File.WriteAllBytes(Path.Combine(files, level.ToString(), $"{x}_{y}.{(jpeg ? "jpg" : "webp")}"),
                    jpeg ? JpegTile(behavior == "exif-tile", (int)(quality * unit), reduced, (int)Math.Min(tileSize + 2, Math.Min(width, 600))) : Tile(behavior == "exif-tile", (int)(quality * unit), (int)Math.Min(tileSize + 2, Math.Min(width, 600))));
            }
        }
    }
    File.WriteAllText(target + ".dzi", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\"\n  Format=\"{(jpeg ? "jpg" : "webp")}\"\n  Overlap=\"1\"\n  TileSize=\"{tileSize}\"\n  >\n  <Size \n    Height=\"{height}\"\n    Width=\"{width}\"\n  />\n</Image>\n");
    // Real vips always writes this file, with every property of the source in it (scanner, barcode, dates): the converter must never take it over.
    File.WriteAllText(Path.Combine(files, "vips-properties.xml"), "<image><property><name>openslide.comment</name><value>Barcode 4711-SECRET Case X-99-1234</value></property></image>");
    return 0;

    string? ArgAfter(string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}

static void WriteBlank(string target, int width, int height)
{
    // "name.jpg[Q=80,...]" or "name.webp[Q=80,...]": a tile of the stand-in format; anything else (a .v file) is only a marker.
    var bracketAt = target.IndexOf('[');
    var path = bracketAt >= 0 ? target[..bracketAt] : target;
    var options = bracketAt >= 0 ? target[bracketAt..] : "";
    if (!path.EndsWith(".jpg", StringComparison.Ordinal) && !path.EndsWith(".webp", StringComparison.Ordinal))
    {
        File.WriteAllText(path, "marker");
        return;
    }
    var quality = int.TryParse(System.Text.RegularExpressions.Regex.Match(options, @"Q=(\d+)").Groups[1].Value, out var q) ? q : 75;
    var side = Math.Max(width, height);
    File.WriteAllBytes(path, path.EndsWith(".jpg", StringComparison.Ordinal) ? JpegTile(false, quality, !options.Contains("subsample-mode=off", StringComparison.Ordinal), side) : Tile(false, quality, side));
}

static byte[] JpegTile(bool withExif, int payload, bool reduced, int side)
{
    // SOI, DQT 0 and 1, SOF0 (ids 1 2 3, luma 2x2 or 1x1), DHT (DC0, AC0, DC1, AC1: small valid prefix codes), SOS, entropy bytes without a 0xFF, EOI.
    // With "exif-tile" an APP1 EXIF segment with a secret follows the SOI.
    var b = new List<byte> { 0xFF, 0xD8 };
    if (withExif)
    {
        var text = System.Text.Encoding.ASCII.GetBytes("Exif\0\0Barcode 4711-SECRET");
        b.AddRange([0xFF, 0xE1, (byte)((text.Length + 2) >> 8), (byte)((text.Length + 2) & 0xFF)]);
        b.AddRange(text);
    }
    foreach (var id in new byte[] { 0, 1 })
    {
        b.AddRange([0xFF, 0xDB, 0x00, 0x43, id]);
        b.AddRange(Enumerable.Repeat((byte)(8 + id), 64));
    }
    b.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(side >> 8), (byte)(side & 0xFF), (byte)(side >> 8), (byte)(side & 0xFF), 0x03,
        0x01, (byte)(reduced ? 0x22 : 0x11), 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01]);
    foreach (var (info, counts, symbols) in new (byte, int, byte[])[] { (0x00, 1, [0, 1]), (0x10, 2, [0, 1, 2]), (0x01, 1, [0, 1]), (0x11, 2, [0, 1, 2]) })
    {
        var length = 2 + 1 + 16 + symbols.Length;
        b.AddRange([0xFF, 0xC4, (byte)(length >> 8), (byte)(length & 0xFF), info]);
        var bits = new byte[16];
        bits[counts - 1] = (byte)symbols.Length;
        b.AddRange(bits);
        b.AddRange(symbols);
    }
    b.AddRange([0xFF, 0xDA, 0x00, 0x0C, 0x03, 0x01, 0x00, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00]);
    var data = new byte[Math.Max(8, payload)];
    new Random(payload).NextBytes(data);
    for (var i = 0; i < data.Length; i++)
    {
        if (data[i] == 0xFF)
        {
            data[i] = 0x7F;
        }
    }
    b.AddRange(data);
    b.AddRange([0xFF, 0xD9]);
    return [.. b];
}

static byte[] Tile(bool extended, int payload, int side = 256)
{
    // RIFF <size> WEBP then "VP8 " (the plain lossy form) or "VP8X" (the extended form that can carry EXIF, XMP and a colour profile).
    var body = new List<byte>();
    body.AddRange("WEBP"u8.ToArray());
    body.AddRange(extended ? "VP8X"u8.ToArray() : "VP8 "u8.ToArray());
    var data = new byte[Math.Max(10, payload + (payload & 1))];     // even, so the chunk needs no padding byte
    new Random(payload).NextBytes(data);
    data[3] = 0x9D;                                              // the start code of a VP8 key frame
    data[4] = 0x01;
    data[5] = 0x2A;
    data[6] = (byte)(side & 0xFF);                               // 14-bit width and height of the picture
    data[7] = (byte)(side >> 8);
    data[8] = (byte)(side & 0xFF);
    data[9] = (byte)(side >> 8);
    body.AddRange(BitConverter.GetBytes((uint)data.Length));
    body.AddRange(data);
    var all = new List<byte>("RIFF"u8.ToArray());
    all.AddRange(BitConverter.GetBytes((uint)body.Count));
    all.AddRange(body);
    return [.. all];
}

Console.Error.WriteLine("fake engine: unknown call");
return 2;

static void Series(int index, long w, long h, bool thumbnail)
{
    Console.WriteLine($"Series #{index} :");
    Console.WriteLine("\tImage count = 1");
    Console.WriteLine($"\tWidth = {w}");
    Console.WriteLine($"\tHeight = {h}");
    Console.WriteLine($"\tThumbnail series = {thumbnail.ToString().ToLowerInvariant()}");
}
