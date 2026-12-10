using System.Text.Json;

namespace SlideConverter;

/// <summary>The few things the app remembers: quality and the output folder. A plain JSON file in the app's data folder.</summary>
public sealed record Settings
{
    public Quality Quality { get; init; } = Quality.Same;
    /// <summary>JPEG or WebP tiles, or automatic (the same as the scanner file when that is JPEG). The person's own preference, kept between runs.</summary>
    public PictureFormat PictureFormat { get; init; } = PictureFormat.Automatic;
    /// <summary>What is made: the iPath file (default) or DICOM files that stay on this PC.</summary>
    public ResultKind Result { get; init; } = ResultKind.IPath;
    /// <summary>Null: next to the original file.</summary>
    public string? OutputFolder { get; init; }
    /// <summary>Remove the converted file from this PC once iPath has stored it and the check of the whole file passed. Off by default.</summary>
    public bool DeleteAfterUpload { get; init; }
    /// <summary>The folder the person last chose Slide Scans from (files or folder): the next choice opens there. A path on this PC, kept only here.</summary>
    public string? LastSourceFolder { get; init; }
    /// <summary>Ask the project's site at start whether a newer converter exists (nothing is installed by itself). On by default.</summary>
    public bool CheckForUpdates { get; init; } = true;
    /// <summary>The version the person said "Not now" to: that version is not offered again.</summary>
    public string? DismissedUpdate { get; init; }
    /// <summary>The program is registered for ipath-wsi:// links, so the case page in iPath can open it. On by default; off removes the registration and refuses such links.</summary>
    public bool OpenBrowserLinks { get; init; } = true;
    /// <summary>Show a very small preview (the macro picture) of each slide in the list. Off by default: the macro usually shows the label sticker.</summary>
    public bool ShowPreview { get; init; }
    /// <summary>The program files this PC already told "registered for links from the browser": the notice comes once per copy, not at every change between an installed and a portable copy.</summary>
    public List<string> RegistrationNoticed { get; init; } = [];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static Settings Load(string path)
    {
        try
        {
            // A settings file of an older version has a quality number that means something else now: the quality goes back to the default, the rest stays.
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) is { } s ? (Enum.IsDefined(s.Quality) && Enum.IsDefined(s.PictureFormat) && Enum.IsDefined(s.Result) ? s : s with { Quality = Enum.IsDefined(s.Quality) ? s.Quality : new Settings().Quality, PictureFormat = Enum.IsDefined(s.PictureFormat) ? s.PictureFormat : PictureFormat.Automatic, Result = Enum.IsDefined(s.Result) ? s.Result : ResultKind.IPath }) : new Settings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Settings();
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Settings that cannot be saved are lost at the next start; the conversion itself is not affected.
        }
    }
}
