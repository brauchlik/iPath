using System.IO.Compression;
using System.Security.Cryptography;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static iPath.Api.Tests.Infrastructure.WsiContent;

namespace iPath.Api.Tests.Files;

// V1a fix round: the zip tile reader's buffer, the cache's temporary files and failing disk, and the slide directory built once.
// No host and no container: a store that cannot seek and a blob storage are small fakes.
public sealed class CacheAndSlideUnitTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ipath-cache-unit-").FullName;
    private readonly FakeTimeProvider _time = new(ApiFactory.StartTime);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = 60_000)]
    public void ReadEntry_SmallDeflatedTile_AllocatesAboutItsSizeNotTheCap()
    {
        var content = Enumerable.Range(0, 3000).Select(i => (byte)(i % 7)).ToArray();
        var (zip, entry) = DeflatedZip(content);
        using var stream = new MemoryStream(zip);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var bytes = ZipDirectory.ReadEntry(stream, entry, 8 * 1024 * 1024);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        bytes.Should().Equal(content);
        allocated.Should().BeLessThan(256 * 1024, "the buffer follows the declared size, not the 8 MiB cap");
    }

    [Fact(Timeout = 60_000)]
    public void ReadEntry_EntryHoldsMoreThanItDeclares_Refused()
    {
        var (zip, entry) = DeflatedZip(new byte[5000]);
        using var stream = new MemoryStream(zip);

        ZipDirectory.ReadEntry(stream, entry with { UncompressedSize = 100 }, 8 * 1024 * 1024).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public async Task MakeRoom_TemporaryFileOfAWriteInProgress_IsNeitherCountedNorRemoved()
    {
        var cache = NewCache(maxBytes: 150);
        var store = cache.StoreFor("p");
        var (a, b) = (Key(), Key());
        await store.WriteAsync(a, new MemoryStream(new byte[100]), Ct);
        await store.WriteAsync(b, new MemoryStream(new byte[100]), Ct);
        var temporary = store.PathOf(a) + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(temporary, new byte[500], Ct);
        File.SetLastWriteTimeUtc(temporary, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        cache.MakeRoom(store.PathOf(b));

        File.Exists(temporary).Should().BeTrue("a write in progress is not evicted");
        File.Exists(store.PathOf(a)).Should().BeFalse("the 500 temporary bytes are not counted: only the oldest entry had to go");
        File.Exists(store.PathOf(b)).Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public async Task Sweep_StaleTemporaryFile_Removed_AFreshOneStays()
    {
        var cache = NewCache();
        var store = cache.StoreFor("p");
        var key = Key();
        var (stale, fresh) = (store.PathOf(key) + ".a.tmp", store.PathOf(key) + ".b.tmp");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        await File.WriteAllBytesAsync(stale, [1], Ct);
        await File.WriteAllBytesAsync(fresh, [1], Ct);
        File.SetLastWriteTimeUtc(stale, _time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(2));
        File.SetLastWriteTimeUtc(fresh, _time.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(5));

        cache.Sweep();

        File.Exists(stale).Should().BeFalse();
        File.Exists(fresh).Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public async Task Read_CacheCannotBeWritten_ServedFromTheStoreAndLoggedOnce()
    {
        var logger = new CapturingLogger<BlobCache>();
        var blocked = Path.Combine(_folder, "blocked");
        await File.WriteAllTextAsync(blocked, "a file where the cache folder should be", Ct);
        var cache = NewCache(logger: logger, cacheFolder: blocked);
        var bytes = RandomNumberGenerator.GetBytes(50_000);
        var store = new NonSeekableStore(bytes);
        var cached = new CachingBlobStore(store, cache, "p");

        for (var i = 0; i < 3; i++)
        {
            await using var read = await cached.OpenReadAsync(Key(), Ct);
            using var all = new MemoryStream();
            await read!.CopyToAsync(all, Ct);
            all.ToArray().Should().Equal(bytes);
        }

        logger.Warnings.Should().Be(1, "logged once, not per request");
    }

    [Fact(Timeout = 60_000)]
    public async Task Index_ManyFirstRequestsAtOnce_DirectoryReadOnce()
    {
        var zip = DziZip();
        var blobs = new CountingStorage(zip);
        var slides = new DziSlides(blobs, new UploadLimits(1024 * 1024 * 1024, 500), NullLogger<DziSlides>.Instance);
        var id = Guid.NewGuid();
        var file = CaseImage.CreateFile(id, Guid.NewGuid(), "s.dzi.zip", "application/zip", zip.Length, "local", CaseImage.BlobKeyFor(Guid.NewGuid(), id), Convert.ToHexStringLower(SHA256.HashData(zip))).Value;

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => slides.DescriptorAsync(file, "/t/", Ct)));

        results.Should().OnlyContain(r => r != null);
        blobs.Opens.Should().Be(1);
        (await slides.TileAsync(file, new DziTileAddress(10, 0, 0, "jpeg"), Ct)).Should().NotBeNull();
        blobs.Opens.Should().Be(2, "one more to read the tile; the directory is cached");
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private static string Key() => CaseImage.BlobKeyFor(Guid.CreateVersion7(), Guid.CreateVersion7());

    private BlobCache NewCache(long maxBytes = 50L * 1024 * 1024 * 1024, ILogger<BlobCache>? logger = null, string? cacheFolder = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Files:Root"] = _folder,
            ["Files:Cache:Folder"] = cacheFolder ?? Path.Combine(_folder, "cache"),
            ["Files:Cache:MaxBytes"] = maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }).Build();
        return new BlobCache(FileSettings.FromConfiguration(configuration), _time, logger ?? NullLogger<BlobCache>.Instance);
    }

    private static (byte[] Zip, ZipEntryInfo Entry) DeflatedZip(byte[] content)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = archive.CreateEntry("tile.jpeg", CompressionLevel.SmallestSize).Open();
            entry.Write(content);
        }

        var zip = stream.ToArray();
        var info = ZipDirectory.Entries(new MemoryStream(zip), 10).Single();
        return (zip, info);
    }

    private sealed class NonSeekableStore(byte[] bytes) : IBlobStore
    {
        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream?>(new ForwardOnly(bytes));

        public Task<BlobWritten> WriteAsync(string key, Stream content, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;

        private sealed class ForwardOnly(byte[] bytes) : MemoryStream(bytes, writable: false)
        {
            public override bool CanSeek => false;
        }
    }

    private sealed class CountingStorage(byte[] zip) : IBlobStorage
    {
        private int _opens;

        public int Opens => Volatile.Read(ref _opens);

        public string DefaultProfileId => "local";

        public async Task<Stream?> OpenReadAsync(string profileId, string key, CancellationToken ct)
        {
            Interlocked.Increment(ref _opens);
            await Task.Delay(150, ct);
            return new MemoryStream(zip, writable: false);
        }

        public Task<StoredBlob> WriteAsync(string key, Stream content, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(string profileId, string key, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private int _warnings;

        public int Warnings => Volatile.Read(ref _warnings);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Interlocked.Increment(ref _warnings);
            }
        }
    }
}
