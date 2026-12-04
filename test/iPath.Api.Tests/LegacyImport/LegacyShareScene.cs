using ImageMagick;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// IMG1: a host whose legacy image folder is a temporary folder of tiny synthetic files, and imported placeholder rows
// (CaseImage without an original, status NotChecked) to match against it. Never a real share file or path.
public sealed class LegacyShareScene : IAsyncDisposable
{
    public const string Profile = FileSettings.LegacyImagesProfile;

    private LegacyShareScene(ApiFactory host, string share)
    {
        Host = host;
        Share = share;
    }

    public ApiFactory Host { get; }

    public string Share { get; }

    public Guid CaseId { get; private set; }

    public HttpClient Client { get; private set; } = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<LegacyShareScene> CreateAsync(Func<IReadOnlyDictionary<string, string>, ApiFactory> create, bool shareConfigured = true)
    {
        var share = Directory.CreateTempSubdirectory("ipath-legacy-share-").FullName;
        var settings = new Dictionary<string, string>();
        if (shareConfigured)
        {
            settings["Files:LegacyImages:Folder"] = share;
        }

        var host = create(settings);
        await host.InitializeAsync();
        host.SkipIfUnavailable();
        var scene = new LegacyShareScene(host, share);
        await scene.SeedCaseAsync();
        return scene;
    }

    private async Task SeedCaseAsync()
    {
        var community = await Host.CreateCommunityAsync(Ct);
        var group = await Host.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        (Client, var account) = await Host.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        CaseId = (await Host.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct)).Id;
    }

    public string PathOf(int legacyId) => Path.Combine(Share, (legacyId / 1000).ToString(), $"{legacyId}.data");

    public void Put(int legacyId, byte[] content)
    {
        var path = PathOf(legacyId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    public async Task<Guid> AddPlaceholderAsync(int legacyId, string contentType = "image/jpeg")
    {
        var storage = Host.Services.GetRequiredService<IBlobStorage>();
        var document = CaseDocument.Image(Guid.CreateVersion7(), CaseId, null, 0, legacyId).Value;
        var key = CaseImage.BlobKeyFor(CaseId, document.Id);
        var image = CaseImage.CreateWithoutOriginal(document.Id, CaseId, "placeholder.jpg", contentType, storage.DefaultProfileId, key).Value;
        await Host.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(image);
            },
            Ct);
        return document.Id;
    }

    public async Task<Guid> AddFilePlaceholderAsync(int legacyId, string contentType = "text/plain")
    {
        var storage = Host.Services.GetRequiredService<IBlobStorage>();
        var document = CaseDocument.StoredFile(CaseDocumentKind.File, Guid.CreateVersion7(), CaseId, null, 0, legacyId).Value;
        var key = CaseImage.BlobKeyFor(CaseId, document.Id);
        var file = CaseImage.CreateFileWithoutOriginal(document.Id, CaseId, "legacy.txt", contentType, storage.DefaultProfileId, key).Value;
        await Host.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(file);
            },
            Ct);
        return document.Id;
    }

    public Task<CaseImage> ImageAsync(Guid id) =>
        Host.WithDbContextAsync(db => db.CaseImages.AsNoTracking().SingleAsync(i => i.Id == id, Ct));

    public LegacyImageCheck Check => Host.Services.GetRequiredService<LegacyImageCheck>();

    public Task<LegacyImageCheckReport> RunAsync(bool estimate = false, bool sniff = false, bool recheck = false, bool byGroup = false, List<string>? progress = null) =>
        Check.RunAsync(new LegacyImageCheckRequest(estimate, sniff, recheck, byGroup), line => progress?.Add(line), Ct);

    // Every file under the share with its bytes: any write, new file or deletion changes it.
    public List<string> Snapshot() =>
        Directory.EnumerateFileSystemEntries(Share, "*", SearchOption.AllDirectories)
            .Select(p => $"{Path.GetRelativePath(Share, p)}|{(File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "dir")}")
            .Order(StringComparer.Ordinal)
            .ToList();

    public static byte[] Jpeg() => TestContent.ImageBytes(MagickFormat.Jpeg, 32, 24);

    public static byte[] Png() => TestContent.ImageBytes(MagickFormat.Png, 32, 24);

    public static byte[] Tiff() => TestContent.ImageBytes(MagickFormat.Tiff, 32, 24);

    public static byte[] Garbage() => "this is not an image, just text"u8.ToArray();

    // A symbolic link, or where that needs a privilege the account lacks (Windows), a junction: both are reparse points.
    public static bool TryLinkDirectory(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }
        }

        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
        if (Directory.Exists(Share))
        {
            foreach (var link in new DirectoryInfo(Share).EnumerateDirectories().Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                link.Delete();
            }

            Directory.Delete(Share, recursive: true);
        }
    }
}
