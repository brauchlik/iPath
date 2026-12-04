using SlideConverter.Testing;

namespace SlideConverter.Tests;

/// <summary>A temp folder per test, a pipeline wired to the fake engine, and helpers to write fake "slides".</summary>
public sealed class Fixture : IDisposable
{
    public Fixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "slideconv-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Root);
        Paths = new AppPaths(Path.Combine(Root, "data"));
        Paths.EnsureCreated();
        Log = new AppLog(Paths.Logs);
        var fake = Path.Combine(AppContext.BaseDirectory, "SlideConverter.FakeEngine" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        Engines = new EngineSet(fake, fake, fake, "bioformats_package.jar");
        Slides = Path.Combine(Root, "slides");
        Directory.CreateDirectory(Slides);
    }

    public string Root { get; }
    public string Slides { get; }
    public AppPaths Paths { get; }
    public AppLog Log { get; }
    public EngineSet Engines { get; }

    public ConversionPipeline Pipeline(PipelineOptions? options = null, EngineSet? engines = null, PartialRegistry? partials = null, JavaPaths? javaPaths = null) =>
        new(engines ?? Engines, new ProcessRunner(), Paths, Log, options ?? new PipelineOptions { FreeSpace = _ => long.MaxValue }, partials, javaPaths);

    public ConverterService Service(PipelineOptions? options = null) => new(Pipeline(options), Paths, Log);

    /// <summary>Writes a stand-in slide whose first line tells the fake engine what to do. A .vsi gets its companion folder ("_name_"), a .mrxs its folder ("name").</summary>
    public string Slide(string fileName, string spec = "behavior=ok", bool companion = true)
    {
        var path = Path.Combine(Slides, fileName);
        File.WriteAllText(path, spec + "\n");
        if (companion && fileName.EndsWith(".vsi", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.Combine(Slides, "_" + Path.GetFileNameWithoutExtension(fileName) + "_"));
        }
        if (companion && fileName.EndsWith(".mrxs", StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.Combine(Slides, Path.GetFileNameWithoutExtension(fileName)));
        }
        return path;
    }

    public static IProgress<StepInfo> NoProgress { get; } = new Progress<StepInfo>(_ => { });

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
