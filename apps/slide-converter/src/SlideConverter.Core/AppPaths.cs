namespace SlideConverter;

/// <summary>Where the app keeps its own files. Nothing is written next to the program, so the app folder may be read-only.</summary>
public sealed class AppPaths
{
    /// <summary>
    /// The folder of settings, downloaded engines, uploads and logs. It is NOT the install folder: the installer owns
    /// "iPathSlideConverter" (its name is the package id) and replaces it with every update, which took the downloaded engines with it.
    /// </summary>
    public const string AppFolderName = "iPathSlideConverterData";

    /// <summary>Where versions up to 0.5 kept their files: the install folder, which an update empties.</summary>
    public const string EarlierFolderName = "iPathSlideConverter";

    private const string AdoptedMarker = "adopted.txt";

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

    /// <summary>The place of the earlier versions (see <see cref="EarlierFolderName"/>); null when SLIDECONV_DATA chose another place.</summary>
    public static string? EarlierRoot()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SLIDECONV_DATA")))
        {
            return null;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), EarlierFolderName);
    }

    /// <summary>
    /// Takes over what an earlier version left in its folder: settings, the open uploads and the downloaded engines are COPIED
    /// (the old files stay; the installer may delete them later). Done once: a marker file says so. Anything that cannot be copied is
    /// skipped, the app then simply starts as new for that part (engines are downloaded again). Returns the number of files copied.
    /// Nothing is followed through links, and the work folder is not taken.
    /// </summary>
    public int AdoptFrom(string? earlierRoot)
    {
        var marker = Path.Combine(Root, AdoptedMarker);
        if (string.IsNullOrEmpty(earlierRoot) || !Directory.Exists(earlierRoot) || File.Exists(marker)
            || string.Equals(Path.GetFullPath(earlierRoot).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        var copied = 0;
        foreach (var file in new[] { "settings.json", "engines.user.json", "partials.txt", "upload-link.bin", "uploads.json" })
        {
            copied += CopyFile(Path.Combine(earlierRoot, file), Path.Combine(Root, file));
        }
        copied += CopyTree(Path.Combine(earlierRoot, "engines"), Engines);
        copied += CopyTree(Path.Combine(earlierRoot, "logs"), Logs);
        try
        {
            File.WriteAllText(marker, "Files of an earlier version were copied here once.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return copied;
    }

    private static int CopyFile(string from, string to)
    {
        try
        {
            if (!File.Exists(from) || File.Exists(to) || (File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0)
            {
                return 0;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: false);
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static int CopyTree(string from, string to)
    {
        var copied = 0;
        try
        {
            if (!Directory.Exists(from) || (File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0)
            {
                return 0;
            }
            Directory.CreateDirectory(to);
            foreach (var file in Directory.EnumerateFiles(from))
            {
                copied += CopyFile(file, Path.Combine(to, Path.GetFileName(file)));
            }
            foreach (var dir in Directory.EnumerateDirectories(from))
            {
                copied += CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return copied;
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
