using System.Security.Cryptography;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace iPath.Api.Tests.Files;

// STORE4: the spool's two guards, with a small cap and a made-up free-space figure: no real disk is filled.
public sealed class UploadSpoolTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ipath-spool-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string KeyOf() => CaseImage.BlobKeyFor(Guid.CreateVersion7(), Guid.CreateVersion7());

    private (UploadSpool Spool, BlobCache Cache) Create(long maxBytes, long minFree)
    {
        var settings = new FileSettings(
            _root,
            "local",
            new Dictionary<string, FileSystemProfile> { ["local"] = new(Path.Combine(_root, "blobs")) },
            new BlobCacheSettings(Path.Combine(_root, "cache")),
            null,
            new SpoolSettings(Path.Combine(_root, "spool"), maxBytes, minFree));
        var cache = new BlobCache(settings, TimeProvider.System, NullLogger<BlobCache>.Instance);
        return (new UploadSpool(settings, cache, TimeProvider.System, NullLogger<UploadSpool>.Instance), cache);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Limits_TheSizeCapRefusesAFileThatWouldCrossIt_AndLeavesNothing_AndAFullSpoolAcceptsNoMore()
    {
        var (spool, _) = Create(maxBytes: 1000, minFree: 0);
        var first = KeyOf();
        await spool.WriteAsync("p", first, new MemoryStream(RandomNumberGenerator.GetBytes(600)), Ct);
        spool.CanAccept().Should().BeTrue("600 of 1000 used");

        var second = KeyOf();
        var crossing = await FluentActions.Awaiting(() => spool.WriteAsync("p", second, new MemoryStream(RandomNumberGenerator.GetBytes(600)), Ct)).Should().ThrowAsync<StorageException>();

        crossing.Which.Reason.Should().Be("SpoolFull");
        spool.Contains("p", second).Should().BeFalse();
        Directory.EnumerateFiles(Path.Combine(_root, "spool"), "*.tmp", SearchOption.AllDirectories).Should().BeEmpty("the cut write left no temporary file");
        spool.Contains("p", first).Should().BeTrue("the earlier file is untouched");

        await spool.WriteAsync("p", KeyOf(), new MemoryStream(RandomNumberGenerator.GetBytes(400)), Ct);

        spool.TotalBytes().Should().Be(1000);
        spool.CanAccept().Should().BeFalse("at the cap the next upload goes the direct way");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Limits_TheFreeSpaceGuard_StopsAcceptingAndRefusesAFileWhileTheDiskIsNearlyFull()
    {
        var (spool, _) = Create(maxBytes: 1_000_000, minFree: 100);
        spool.FreeBytesOverride = () => 5_000;
        spool.CanAccept().Should().BeTrue();

        spool.FreeBytesOverride = () => 50;

        spool.CanAccept().Should().BeFalse("the disk must keep 100 bytes free");
        var key = KeyOf();
        var refused = await FluentActions.Awaiting(() => spool.WriteAsync("p", key, new MemoryStream(new byte[10]), Ct)).Should().ThrowAsync<StorageException>();
        refused.Which.Reason.Should().Be("SpoolFull");
        spool.Contains("p", key).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Promote_MovesTheConfirmedFileIntoTheCache_AndAMissingFileIsNoError()
    {
        var (spool, cache) = Create(maxBytes: 1_000_000, minFree: 0);
        var key = KeyOf();
        var bytes = RandomNumberGenerator.GetBytes(300);
        await spool.WriteAsync("p", key, new MemoryStream(bytes), Ct);

        spool.Promote("p", key);
        spool.Promote("p", KeyOf());

        spool.Contains("p", key).Should().BeFalse();
        (await File.ReadAllBytesAsync(cache.StoreFor("p").PathOf(key), Ct)).Should().Equal(bytes);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Settings_DefaultsAreUnderTheRoot_AndASpoolInsideTheCacheOrAProfileIsRefusedAtStart()
    {
        var defaults = FileSettings.FromConfiguration(Config(("Files:Root", _root)));
        defaults.Spool.Should().Be(new SpoolSettings(Path.Combine(_root, "spool")));

        var inCache = () => FileSettings.FromConfiguration(Config(("Files:Root", _root), ("Files:Cache:Folder", Path.Combine(_root, "c")), ("Files:Spool:Folder", Path.Combine(_root, "c", "spool"))));
        var onProfile = () => FileSettings.FromConfiguration(Config(("Files:Root", _root), ("Files:Profiles:p:Root", Path.Combine(_root, "p")), ("Files:DefaultProfile", "p"), ("Files:Spool:Folder", Path.Combine(_root, "p"))));

        inCache.Should().Throw<InvalidOperationException>().WithMessage("*Spool:Folder*");
        onProfile.Should().Throw<InvalidOperationException>().WithMessage("*Spool:Folder*");
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
