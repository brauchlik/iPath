using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace iPath.Api.Tests.Files;

// IMG1: the read-only profile of the old image share, on a temporary folder with tiny synthetic files. No host.
public sealed class ReadOnlyLegacyImageStoreTests : IDisposable
{
    private static readonly byte[] Content = [0xFF, 0xD8, 0xFF, 0xD9];

    private readonly string _share = Directory.CreateTempSubdirectory("ipath-share-unit-").FullName;
    private readonly string _outside = Directory.CreateTempSubdirectory("ipath-outside-unit-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ReadOnlyLegacyImageStore Store => new(new FileSystemProfile(_share));

    public void Dispose()
    {
        foreach (var link in new DirectoryInfo(_share).EnumerateDirectories().Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            link.Delete();
        }

        Directory.Delete(_share, recursive: true);
        Directory.Delete(_outside, recursive: true);
    }

    private void Put(string relative)
    {
        var path = Path.Combine(_share, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Content);
    }

    [Fact(Timeout = 60_000)]
    public async Task OpenRead_CanonicalKeyOfAnExistingFile_ReturnsTheBytes()
    {
        Put("12/12345.data");

        await using var stream = await Store.OpenReadAsync("12/12345", Ct);

        stream.Should().NotBeNull();
        using var copy = new MemoryStream();
        await stream!.CopyToAsync(copy, Ct);
        copy.ToArray().Should().Equal(Content);
    }

    [Fact(Timeout = 60_000)]
    public async Task OpenRead_RootGivenWithATrailingSeparator_ReadsLikeAnyRoot()
    {
        Put("12/12345.data");
        var store = new ReadOnlyLegacyImageStore(new FileSystemProfile(_share + Path.DirectorySeparatorChar));

        await using var stream = await store.OpenReadAsync("12/12345", Ct);

        stream.Should().NotBeNull();
        (await store.OpenReadAsync("../12345", Ct)).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public async Task OpenRead_NoSuchFile_ReturnsNull()
    {
        (await Store.OpenReadAsync("12/12345", Ct)).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public async Task Write_Always_IsRefusedAndTheShareStaysUnchanged()
    {
        Put("0/7.data");
        var before = Snapshot();

        var overwrite = () => Store.WriteAsync("0/7", new MemoryStream(Content), Ct);
        var create = () => Store.WriteAsync("1/1001", new MemoryStream(Content), Ct);

        await overwrite.Should().ThrowAsync<NotSupportedException>();
        await create.Should().ThrowAsync<NotSupportedException>();
        Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = 60_000)]
    public async Task Delete_Always_IsRefusedAndTheFileStays()
    {
        Put("0/7.data");

        var delete = () => Store.DeleteAsync("0/7", Ct);

        await delete.Should().ThrowAsync<NotSupportedException>();
        File.Exists(Path.Combine(_share, "0", "7.data")).Should().BeTrue();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("../secret")]
    [InlineData("../../secret")]
    [InlineData("12/../../secret")]
    [InlineData("12/..")]
    [InlineData("/12/12345")]
    [InlineData("\\12\\12345")]
    [InlineData("C:/12/12345")]
    [InlineData("12\\12345")]
    [InlineData("12/12345.data")]
    [InlineData("12/12345/")]
    [InlineData("12//12345")]
    [InlineData("12/012345")]
    [InlineData("012/12345")]
    [InlineData("13/12345")]
    [InlineData("-1/-1")]
    [InlineData("-1/1")]
    [InlineData("0/-5")]
    [InlineData("0/0")]
    [InlineData("12/12345678901")]
    [InlineData("999999999999/999999999999999")]
    [InlineData("12/99999999999999999999")]
    [InlineData("abc/def")]
    [InlineData("12/abc")]
    [InlineData("12/\u0661\u0662\u0663")]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("12/12345/6")]
    public async Task OpenRead_KeyThatIsNotACanonicalLegacyKey_ReadsAsMissingAndNeverLeavesTheRoot(string key)
    {
        Put("12/12345.data");
        File.WriteAllBytes(Path.Combine(_outside, "secret.data"), Content);

        (await Store.OpenReadAsync(key, Ct)).Should().BeNull();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(0, false)]
    [InlineData(-3, false)]
    [InlineData(1, true)]
    [InlineData(999, true)]
    [InlineData(1000, true)]
    [InlineData(2147483647, true)]
    public void KeyOf_NumericId_IsDirSlashIdAndParsesBack(int id, bool valid)
    {
        if (!valid)
        {
            var make = () => LegacyImageKeys.KeyOf(id);
            make.Should().Throw<ArgumentOutOfRangeException>();
            return;
        }

        LegacyImageKeys.TryParse(LegacyImageKeys.KeyOf(id), out var parsed).Should().BeTrue();
        parsed.Should().Be(id);
    }

    [Fact(Timeout = 60_000)]
    public async Task OpenRead_FileThatIsASymbolicLink_ReadsAsMissing()
    {
        File.WriteAllBytes(Path.Combine(_outside, "target.bin"), Content);
        Directory.CreateDirectory(Path.Combine(_share, "12"));
        if (!TryLink(Path.Combine(_share, "12", "12345.data"), Path.Combine(_outside, "target.bin"), directory: false))
        {
            return;
        }

        (await Store.OpenReadAsync("12/12345", Ct)).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public async Task OpenRead_FolderThatIsASymbolicLink_ReadsAsMissing()
    {
        File.WriteAllBytes(Path.Combine(_outside, "12345.data"), Content);
        Assert.True(LegacyImport.LegacyShareScene.TryLinkDirectory(Path.Combine(_share, "12"), _outside), "neither a symbolic link nor a junction could be made");

        (await Store.OpenReadAsync("12/12345", Ct)).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void FromConfiguration_Folder_EnablesTheProfileWithoutAddingItToTheWritableOnes()
    {
        var settings = FileSettings.FromConfiguration(Configure(("Files:LegacyImages:Folder", _share)));

        settings.LegacyImagesFolder.Should().Be(Path.GetFullPath(_share));
        settings.Profiles.Keys.Should().NotContain(FileSettings.LegacyImagesProfile);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void FromConfiguration_NoFolder_TheFeatureIsOff(string? folder)
    {
        var settings = FileSettings.FromConfiguration(folder is null ? Configure() : Configure(("Files:LegacyImages:Folder", folder)));

        settings.LegacyImagesFolder.Should().BeNull();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("Files:Root", "")]
    [InlineData("Files:Root", "sub")]
    [InlineData("Files:Cache:Folder", "cache")]
    [InlineData("Files:Profiles:extra:Root", "extra")]
    public void FromConfiguration_WritableFolderOnTheShare_DoesNotStart(string key, string inside)
    {
        var configuration = Configure(
            ("Files:LegacyImages:Folder", _share),
            ("Files:Profiles:extra:Type", "FileSystem"),
            ("Files:DefaultProfile", "extra"),
            (key, Path.Combine(_share, inside)));
        if (key != "Files:Profiles:extra:Root")
        {
            configuration = Configure(("Files:LegacyImages:Folder", _share), (key, Path.Combine(_share, inside)));
        }

        var start = () => FileSettings.FromConfiguration(configuration);

        start.Should().Throw<InvalidOperationException>().WithMessage("*read-only*").Which.Message.Should().NotContain(_share);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("thumbnails")]
    [InlineData("cache")]
    [InlineData("profile")]
    public void FromConfiguration_ShareInsideASweptFolder_DoesNotStart(string swept)
    {
        var share = Path.Combine(_outside, swept, "old");
        var configuration = swept switch
        {
            "cache" => Configure(("Files:LegacyImages:Folder", share), ("Files:Cache:Folder", Path.Combine(_outside, swept))),
            "profile" => Configure(
                ("Files:LegacyImages:Folder", share),
                ("Files:Profiles:extra:Type", "FileSystem"),
                ("Files:Profiles:extra:Root", Path.Combine(_outside, swept)),
                ("Files:DefaultProfile", "extra")),
            _ => Configure(("Files:LegacyImages:Folder", share), ("Files:Root", _outside)),
        };

        var start = () => FileSettings.FromConfiguration(configuration);

        start.Should().Throw<InvalidOperationException>().WithMessage("*read-only*").Which.Message.Should().NotContain(_outside);
    }

    [Fact(Timeout = 60_000)]
    public void FromConfiguration_FolderBesideTheShareWithTheSamePrefix_Starts()
    {
        var sibling = _share + "-files";

        var settings = FileSettings.FromConfiguration(Configure(("Files:LegacyImages:Folder", _share), ("Files:Root", sibling)));

        settings.ThumbnailRoot.Should().StartWith(sibling);
    }

    [Fact(Timeout = 60_000)]
    public async Task BlobStorage_ReadOnlyProfile_ReadsButNeverListsWritesOrDeletes()
    {
        Put("0/7.data");
        var before = Snapshot();
        var blobs = StorageFor(_share);

        await using (var stream = await blobs.OpenReadAsync(FileSettings.LegacyImagesProfile, "0/7", Ct))
        {
            stream.Should().NotBeNull();
        }

        await blobs.DeleteAsync(FileSettings.LegacyImagesProfile, "0/7", Ct);
        var stored = await blobs.WriteAsync(FileSettings.LegacyImagesProfile, "cases/aa/bb", new MemoryStream(Content), Ct);

        blobs.IsReadOnly(FileSettings.LegacyImagesProfile).Should().BeTrue();
        blobs.IsReadOnly(FileSettings.LocalProfile).Should().BeFalse();
        blobs.ProfileIds.Should().NotContain(FileSettings.LegacyImagesProfile);
        stored.StorageProfileId.Should().Be(FileSettings.LocalProfile, "a write aimed at the share goes to the default profile");
        Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = 60_000)]
    public async Task BlobStorage_ShareFolderMissing_ReadsAsMissingWithoutError()
    {
        var blobs = StorageFor(Path.Combine(_share, "not-there"));

        (await blobs.OpenReadAsync(FileSettings.LegacyImagesProfile, "0/7", Ct)).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public async Task BlobStorage_FeatureOff_ProfileReadsAsMissing()
    {
        var blobs = StorageFor(null);

        (await blobs.OpenReadAsync(FileSettings.LegacyImagesProfile, "0/7", Ct)).Should().BeNull();
        blobs.IsReadOnly(FileSettings.LegacyImagesProfile).Should().BeFalse();
    }

    private BlobStorage StorageFor(string? shareFolder)
    {
        var settings = new FileSettings(
            _outside,
            FileSettings.LocalProfile,
            new Dictionary<string, FileSystemProfile> { [FileSettings.LocalProfile] = new(Path.Combine(_outside, "blobs")) },
            new BlobCacheSettings(Path.Combine(_outside, "cache")),
            shareFolder);
        return BlobStorage.FromSettings(settings, NullLogger<BlobStorage>.Instance);
    }

    private static IConfiguration Configure(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private List<string> Snapshot() =>
        Directory.EnumerateFileSystemEntries(_share, "*", SearchOption.AllDirectories)
            .Select(p => $"{Path.GetRelativePath(_share, p)}|{(File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "dir")}")
            .Order(StringComparer.Ordinal)
            .ToList();

    private static bool TryLink(string link, string target, bool directory)
    {
        try
        {
            if (directory)
            {
                Directory.CreateSymbolicLink(link, target);
            }
            else
            {
                File.CreateSymbolicLink(link, target);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
