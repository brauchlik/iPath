using System.Globalization;

namespace SlideConverter;

/// <summary>
/// A very small preview of the slide for the list: the "macro" (overview) picture that OpenSlide finds in an SVS, NDPI or MRXS file, shrunk to
/// about 160 pixels. It exists only in memory and in the page. A full-size working copy of the macro is written to a private work folder for a
/// moment (vips cannot shrink an associated picture in one command) and the folder is deleted at once, also when the work is cancelled; the clean-up
/// at start deletes what a crash leaves. Nothing of it goes into the result, a log, a report or a setting. The macro usually shows the label
/// sticker, so the preview is a setting that is off by default. A macro above <see cref="MaxSide"/> pixels a side is not decoded (a crafted file
/// could declare a huge one).
/// </summary>
public sealed class MacroThumbnails(Func<EngineSet> engines, IProcessRunner runner, AppPaths paths, AppLog log)
{
    public const int MaxWidth = 160;
    public const int MaxHeight = 120;
    private const int MaxBytes = 40_000;
    /// <summary>The largest macro picture (a side, in pixels) that is decoded; real ones are about 1000 to 3000.</summary>
    public const int MaxSide = 8000;

    /// <summary>A <c>data:image/jpeg;base64,...</c> text, or null when the file has no macro picture (or anything went wrong: a preview is never worth a message).</summary>
    public async Task<string?> MakeAsync(string source, CancellationToken cancel = default)
    {
        var format = SlideFormats.FromPath(source);
        var set = engines();
        if (format is not (SlideFormat.Svs or SlideFormat.Ndpi or SlideFormat.Mrxs) || set.Vips is null || set.VipsHeader is null
            || !Path.IsPathFullyQualified(source) || !File.Exists(source) || source.Contains('[') || source.Contains(']'))
        {
            return null;
        }
        var job = Path.Combine(paths.Work, "thumb-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(job);
            var env = new Dictionary<string, string> { ["TMPDIR"] = job, ["TEMP"] = job, ["TMP"] = job };
            // Does the file have a macro picture? (the names of the associated pictures, one short line)
            var names = new List<string>();
            var list = await runner.RunAsync(new ProcessSpec(set.VipsHeader, ["-f", "slide-associated-images", source], job, env, TimeSpan.FromSeconds(30)), names.Add, cancel).ConfigureAwait(false);
            if (!list.Success || names.Count != 1 || names[0].Length > 200
                || !names[0].Split(',').Select(n => n.Trim()).Contains("macro", StringComparer.Ordinal))
            {
                return null;
            }
            // How big is it? Only the header is read (no decoding): a crafted file must not make the converter decode a huge picture.
            async Task<long?> Side(string field)
            {
                var lines = new List<string>();
                var run = await runner.RunAsync(new ProcessSpec(set.VipsHeader, ["-f", field, source + "[associated=macro]"], job, env, TimeSpan.FromSeconds(30)), lines.Add, cancel).ConfigureAwait(false);
                return run.Success && lines.Count == 1 && lines[0].Length <= 12 && long.TryParse(lines[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
            }
            var width = await Side("width").ConfigureAwait(false);
            var height = await Side("height").ConfigureAwait(false);
            if (width is not > 0 or > MaxSide || height is not > 0 or > MaxSide)
            {
                return null;
            }
            var macro = Path.Combine(job, "macro.png");
            var small = Path.Combine(job, "small.jpg");
            var load = await runner.RunAsync(new ProcessSpec(set.Vips, ["openslideload", source, macro, "--associated", "macro"], job, env, TimeSpan.FromSeconds(90)), null, cancel).ConfigureAwait(false);
            if (!load.Success || !File.Exists(macro))
            {
                return null;
            }
            var shrink = await runner.RunAsync(
                new ProcessSpec(set.Vips, ["thumbnail", macro, string.Create(CultureInfo.InvariantCulture, $"{small}[Q=70]"), MaxWidth.ToString(CultureInfo.InvariantCulture), "--height", MaxHeight.ToString(CultureInfo.InvariantCulture)], job, env, TimeSpan.FromSeconds(60)),
                null, cancel).ConfigureAwait(false);
            if (!shrink.Success || !File.Exists(small) || new FileInfo(small).Length is 0 or > MaxBytes)
            {
                return null;
            }
            return "data:image/jpeg;base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(small, cancel).ConfigureAwait(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Info("preview not made");
            return null;
        }
        finally
        {
            try
            {
                Directory.Delete(job, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The clean-up at the next start deletes it.
            }
        }
    }
}
