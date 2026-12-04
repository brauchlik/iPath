namespace SlideConverter;

/// <summary>Where the app keeps its own files. Nothing is written next to the program, so the app folder may be read-only.</summary>
public sealed class AppPaths
{
    public const string AppFolderName = "iPathSlideConverter";

    public AppPaths(string root)
    {
        Root = root;
    }

    public string Root { get; }
    public string Engines => Path.Combine(Root, "engines");
    public string Work => Path.Combine(Root, "work");
    public string Logs => Path.Combine(Root, "logs");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string UserEnginesFile => Path.Combine(Root, "engines.user.json");
    /// <summary>The partial result files being written (they hold patient pixels): see <see cref="PartialRegistry"/>.</summary>
    public string PartialsFile => Path.Combine(Root, "partials.txt");
    /// <summary>The stored upload link (protected: see <see cref="ILinkStore"/>), only while an upload is open.</summary>
    public string LinkFile => Path.Combine(Root, "upload-link.bin");
    /// <summary>The open and finished uploads (names of converted files, ids; never the link).</summary>
    public string UploadsFile => Path.Combine(Root, "uploads.json");

    /// <summary>
    /// SLIDECONV_DATA overrides the place (tests, a second copy). Otherwise Windows: %LOCALAPPDATA%, others: XDG data home.
    /// </summary>
    public static AppPaths Default()
    {
        var overrideRoot = Environment.GetEnvironmentVariable("SLIDECONV_DATA");
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            return new AppPaths(overrideRoot);
        }
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        return new AppPaths(Path.Combine(baseDir, AppFolderName));
    }

    public void EnsureCreated()
    {
        // The data folder holds names of converted files and the open uploads: owner only.
        PrivateFiles.EnsurePrivateDirectory(Root);
        Directory.CreateDirectory(Engines);
        Directory.CreateDirectory(Work);
        Directory.CreateDirectory(Logs);
    }

    /// <summary>
    /// An interrupted run leaves its job folder behind; the next start empties the work folder.
    /// </summary>
    public void CleanWork()
    {
        if (!Directory.Exists(Work))
        {
            return;
        }
        foreach (var dir in Directory.EnumerateDirectories(Work))
        {
            TryDelete(dir);
        }
        foreach (var file in Directory.EnumerateFiles(Work))
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
