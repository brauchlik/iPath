using ImageMagick;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace iPath.Api.Tests.Files;

// FX2 (IMG1 review, finding 5): the original is read from the store before a decode slot is taken, so a store that is slow
// to read (the legacy image share) does not hold up renders of other images. No host and no container.
public sealed class ThumbnailBufferingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ipath-thumb-buffer-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenAsync_MoreSlowReadsThanDecodeSlots_AnotherImageStillRenders()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new SlowStorage(gate.Task, Png());
        var thumbnails = new MagickThumbnails(Settings(), storage, new UploadLimits(1024 * 1024 * 1024, 500), NullLogger<MagickThumbnails>.Instance);
        var slow = Enumerable.Range(0, Environment.ProcessorCount + 2)
            .Select(_ => thumbnails.OpenAsync(Guid.NewGuid(), CaseDocumentKind.Image, "p", SlowStorage.SlowKey, "image/png", ThumbnailSize.Small, Ct))
            .ToList();
        await storage.WaitForReadsAsync(slow.Count, Ct);

        await using var fast = await thumbnails.OpenAsync(Guid.NewGuid(), CaseDocumentKind.Image, "p", "fast", "image/png", ThumbnailSize.Small, Ct);

        fast.Should().NotBeNull();
        slow.Should().AllSatisfy(t => t.IsCompleted.Should().BeFalse("the slow reads are still waiting for the store"));
        gate.SetResult();
        foreach (var task in slow)
        {
            await using var stream = await task;
            stream.Should().NotBeNull();
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(1, 1)]
    [InlineData(1024 * 1024, 1)]
    [InlineData(1024 * 1024 + 1, 2)]
    [InlineData(64L * 1024 * 1024, 64)]
    public void UnitsFor_RoundsUpToWholeMebibytes(long bytes, int units)
    {
        OriginalBufferBudget.UnitsFor(bytes).Should().Be(units);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reserve_MoreThanIsFree_WaitsUntilAnotherReleases()
    {
        var budget = new OriginalBufferBudget(4);
        var first = await budget.ReserveAsync(3 * OriginalBufferBudget.UnitBytes, Ct);

        var second = budget.ReserveAsync(2 * OriginalBufferBudget.UnitBytes, Ct);

        await Task.Delay(100, Ct);
        second.IsCompleted.Should().BeFalse();
        budget.Release(first);
        (await second).Should().Be(2);
    }

    private FileSettings Settings() =>
        new(_folder, FileSettings.LocalProfile, new Dictionary<string, FileSystemProfile>(), new BlobCacheSettings(Path.Combine(_folder, "cache")));

    private static byte[] Png()
    {
        using var image = new MagickImage(MagickColors.Red, 8, 8);
        return image.ToByteArray(MagickFormat.Png);
    }

    private sealed class SlowStorage(Task release, byte[] png) : IBlobStorage
    {
        public const string SlowKey = "slow";

        private int _reads;

        public string DefaultProfileId => FileSettings.LocalProfile;

        public async Task WaitForReadsAsync(int count, CancellationToken ct)
        {
            while (Volatile.Read(ref _reads) < count)
            {
                await Task.Delay(10, ct);
            }
        }

        public Task<Stream?> OpenReadAsync(string profileId, string key, CancellationToken ct) =>
            Task.FromResult<Stream?>(key == SlowKey ? new SlowStream(png, release, () => Interlocked.Increment(ref _reads)) : new MemoryStream(png, writable: false));

        public Task<StoredBlob> WriteAsync(string key, Stream content, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(string profileId, string key, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class SlowStream(byte[] bytes, Task release, Action onFirstRead) : MemoryStream(bytes, writable: false)
    {
        private bool _started;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_started)
            {
                _started = true;
                onFirstRead();
            }

            await release.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}
