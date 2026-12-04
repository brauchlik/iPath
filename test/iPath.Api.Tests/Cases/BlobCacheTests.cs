using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using iPath.Api.Tests.Infrastructure;
using iPath.Api.Tests.LegacyImport;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using static iPath.Api.Tests.Infrastructure.WsiContent;

namespace iPath.Api.Tests.Cases;

// V1a, the whole-file cache in front of a store that cannot read by range, against a real S3 server (SeaweedFS): the object
// stream is not seekable, so the first read takes the whole file into the cache and every later read, range and tile comes
// from there. There is no S3 blob adapter in the product yet; the store below is the test's own, wrapped the way one will be.
public sealed class BlobCacheTests(SeaweedFs s3) : IClassFixture<SeaweedFs>, IDisposable
{
    private const string Bucket = "ipath-originals";
    private const string Profile = "s3-test";

    private readonly string _cacheFolder = Directory.CreateTempSubdirectory("ipath-cache-").FullName;
    private readonly FakeTimeProvider _time = new(ApiFactory.StartTime);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Read_FirstTimeMissesAndTakesTheWholeFile_ThenServedFromTheCacheWithoutTheStore()
    {
        var (store, cached, _) = await SetUpAsync();
        var key = KeyOf();
        var bytes = RandomNumberGenerator.GetBytes(300_000);
        await store.WriteAsync(key, new MemoryStream(bytes), Ct);

        await using var first = await cached.OpenReadAsync(key, Ct);
        await using var second = await cached.OpenReadAsync(key, Ct);

        first!.CanSeek.Should().BeTrue("a ranged read needs a seekable stream");
        (await ReadAllAsync(first)).Should().Equal(bytes);
        (await ReadAllAsync(second!)).Should().Equal(bytes);
        store.Gets.Should().Be(1, "the second read is a hit");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Read_ManyAtOnceOnAMiss_TheStoreIsReadOnce()
    {
        var (store, cached, _) = await SetUpAsync();
        var key = KeyOf();
        await store.WriteAsync(key, new MemoryStream(RandomNumberGenerator.GetBytes(200_000)), Ct);

        var reads = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var stream = await cached.OpenReadAsync(key, Ct);
            return (await ReadAllAsync(stream!)).Length;
        }));

        reads.Should().AllBeEquivalentTo(200_000);
        store.Gets.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Read_NoObjectInTheStore_NullAndNothingCached()
    {
        var (_, cached, _) = await SetUpAsync();

        (await cached.OpenReadAsync(KeyOf(), Ct)).Should().BeNull();

        Directory.EnumerateFiles(_cacheFolder, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Write_KeepsTheUploadsCopyInTheCache_SoTheFirstReadIsAHit()
    {
        var (store, cached, _) = await SetUpAsync();
        var key = KeyOf();
        var bytes = RandomNumberGenerator.GetBytes(100_000);

        var written = await cached.WriteAsync(key, new MemoryStream(bytes), Ct);
        await using var read = await cached.OpenReadAsync(key, Ct);

        written.Sha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        (await ReadAllAsync(read!)).Should().Equal(bytes);
        store.Gets.Should().Be(0, "the upload's copy was kept");
        (await store.OpenReadAsync(key, Ct)).Should().NotBeNull("and the store has the object");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_RemovesTheCacheEntryAndTheObject()
    {
        var (store, cached, _) = await SetUpAsync();
        var key = KeyOf();
        await cached.WriteAsync(key, new MemoryStream([1, 2, 3]), Ct);

        await cached.DeleteAsync(key, Ct);

        Directory.EnumerateFiles(_cacheFolder, "*", SearchOption.AllDirectories).Should().BeEmpty();
        (await store.OpenReadAsync(key, Ct)).Should().BeNull();
        (await cached.OpenReadAsync(key, Ct)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sweep_EntryNotReadForTheConfiguredDays_RemovedAndAReadOneStays()
    {
        var (store, cached, cache) = await SetUpAsync(days: 5);
        var (stale, fresh) = (KeyOf(), KeyOf());
        await cached.WriteAsync(stale, new MemoryStream([1]), Ct);
        await cached.WriteAsync(fresh, new MemoryStream([2]), Ct);
        _time.Advance(TimeSpan.FromDays(4));
        await using (var read = await cached.OpenReadAsync(fresh, Ct))
        {
            read.Should().NotBeNull();
        }

        _time.Advance(TimeSpan.FromDays(2));
        var removed = cache.Sweep();

        removed.Should().Be(1);
        store.Gets.Should().Be(0);
        await using var afterwards = await cached.OpenReadAsync(stale, Ct);
        afterwards.Should().NotBeNull("the sweep never touches the store, so the file comes back (a miss)");
        store.Gets.Should().Be(1);
        cache.Sweep().Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MakeRoom_OverTheTotalCap_LeastRecentlyUsedGoFirstAndTheNewestStays()
    {
        var (_, cached, _) = await SetUpAsync(maxBytes: 250);
        var keys = new[] { KeyOf(), KeyOf(), KeyOf() };
        foreach (var key in keys)
        {
            await cached.WriteAsync(key, new MemoryStream(new byte[100]), Ct);
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        var files = Directory.EnumerateFiles(_cacheFolder, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();

        files.Should().BeEquivalentTo(keys.Skip(1).Select(k => k.Split('/')[^1]), "the oldest of three 100-byte files is removed at a 250-byte cap");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Slide_UploadedToTheStoreAndOlderThanTheCache_TilesAndRangesComeFromTheOneWholeFileCopy()
    {
        Assert.SkipWhen(s3.SkipReason is not null, s3.SkipReason ?? string.Empty);
        var store = await StoreAsync();
        await using var host = new SqliteApiFactory
        {
            Time = _time,
            ExtraSettings = new Dictionary<string, string> { ["Files:Cache:Folder"] = _cacheFolder },
            ExtraServices = services =>
            {
                services.RemoveAll<IBlobStorage>();
                services.AddSingleton<IBlobStorage>(sp => new BlobStorage(
                    new Dictionary<string, IBlobStore> { [Profile] = new CachingBlobStore(store, sp.GetRequiredService<BlobCache>(), Profile) },
                    Profile,
                    sp.GetRequiredService<ILogger<BlobStorage>>()));
            },
        };
        await host.InitializeAsync();
        var scene = await D1Scene.OfAsync(host);
        var zip = DziZip();
        var owner = scene.Clients[D1Role.Owner];
        var created = await owner.PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "S3 slide" }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<CaseVersionDto>(D1Scene.JsonOptions, Ct))!;
        var uploaded = await CaseEntryTests.UploadAsync(owner, draft.Id, zip, "slide.dzi.zip", "application/octet-stream");
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Ct));
        var file = (await uploaded.Content.ReadFromJsonAsync<CaseImageDto>(D1Scene.JsonOptions, Ct))!;
        file.Kind.Should().Be(CaseDocumentKind.Wsi);
        file.Should().BeEquivalentTo(new { Size = (long)zip.Length }, o => o.ExcludingMissingMembers());
        store.Gets.Should().Be(0, "the new upload is served from the copy kept in the cache");

        _time.Advance(TimeSpan.FromDays(6));
        await WaitForAsync(() => !Directory.EnumerateFiles(_cacheFolder, "*", SearchOption.AllDirectories).Any());

        var tiles = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => owner.GetAsync($"/api/files/{file.Id}/dzi_files/10/{i % 3}_{i % 2}.jpeg", Ct)));
        using var range = new HttpRequestMessage(HttpMethod.Get, $"/api/files/{file.Id}");
        range.Headers.Range = new RangeHeaderValue(10, 29);
        var ranged = await owner.SendAsync(range, Ct);

        tiles.Should().OnlyContain(t => t.StatusCode == HttpStatusCode.OK);
        ranged.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        (await ranged.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(zip.AsSpan(10, 20).ToArray());
        store.Gets.Should().Be(1, "one whole-file fetch for the tiles and the range together");
        host.Logs.Events.Count(e => e.MessageTemplate.Text.StartsWith("Blob cache {Result}", StringComparison.Ordinal) && e.Properties["Result"].ToString() == "\"miss\"")
            .Should().Be(1, "cache misses are logged as counts, without a file name");
        host.Logs.Events.Where(e => e.MessageTemplate.Text.StartsWith("Blob cache {Result}", StringComparison.Ordinal))
            .Should().OnlyContain(e => !e.RenderMessage().Contains(file.Id.ToString(), StringComparison.OrdinalIgnoreCase));

        var removed = await owner.DeleteAsync($"/api/cases/{draft.Id}/images/{file.Id}", Ct);

        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Directory.EnumerateFiles(_cacheFolder, "*", SearchOption.AllDirectories).Should().BeEmpty("the cache entry goes with the file");
        (await store.OpenReadAsync(CaseImage.BlobKeyFor(draft.Id, file.Id), Ct)).Should().BeNull("and so does the object");
    }

    public void Dispose()
    {
        if (Directory.Exists(_cacheFolder))
        {
            Directory.Delete(_cacheFolder, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    // The daily cleanup of the host runs when the clock passes a day, so the sweep happens by itself.
    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            TimeProvider.System.GetUtcNow().Should().BeBefore(deadline, "the daily sweep did not run");
            await Task.Delay(50, Ct);
        }
    }

    private static string KeyOf() => CaseImage.BlobKeyFor(Guid.CreateVersion7(), Guid.CreateVersion7());

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes, Ct);
        return bytes.ToArray();
    }

    private async Task<S3TestStore> StoreAsync()
    {
        var store = new S3TestStore(s3.ServiceUrl, Bucket);
        await store.EnsureBucketAsync(Ct);
        return store;
    }

    private async Task<(S3TestStore Store, CachingBlobStore Cached, BlobCache Cache)> SetUpAsync(int days = 5, long maxBytes = 50L * 1024 * 1024 * 1024)
    {
        Assert.SkipWhen(s3.SkipReason is not null, s3.SkipReason ?? string.Empty);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Files:Root"] = _cacheFolder,
            ["Files:Cache:Folder"] = _cacheFolder,
            ["Files:Spool:Folder"] = _cacheFolder + "-spool",
            ["Files:UploadSessionsFolder"] = _cacheFolder + "-uploads",
            ["Files:Cache:DaysAfterLastAccess"] = days.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Files:Cache:MaxBytes"] = maxBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }).Build();
        var cache = new BlobCache(FileSettings.FromConfiguration(configuration), _time, NullLogger<BlobCache>.Instance);
        var store = await StoreAsync();
        return (store, new CachingBlobStore(store, cache, Profile), cache);
    }
}

// The test's own S3 blob store: the object stream is the response stream, which cannot seek.
public sealed class S3TestStore(string serviceUrl, string bucket) : IBlobStore
{
    private int _gets;

    private readonly AmazonS3Client _client = new(
        new BasicAWSCredentials("test-access", "test-secret"),
        new AmazonS3Config
        {
            ServiceURL = serviceUrl,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        });

    public int Gets => Volatile.Read(ref _gets);

    public async Task EnsureBucketAsync(CancellationToken ct)
    {
        try
        {
            await _client.PutBucketAsync(bucket, ct);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
        }
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        try
        {
            var response = await _client.GetObjectAsync(bucket, key, ct);
            Interlocked.Increment(ref _gets);
            return response.ResponseStream;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<BlobWritten> WriteAsync(string key, Stream content, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        await _client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(bytes), UseChunkEncoding = false }, ct);
        return new BlobWritten(bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    public Task DeleteAsync(string key, CancellationToken ct) => _client.DeleteObjectAsync(bucket, key, ct);
}
