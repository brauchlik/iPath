using iPath.Api.Tests.Infrastructure;
using iPath.Application.Files;
using iPath.Application.UploadSessions;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.UploadSessions;
using iPath.Domain.Cases;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace iPath.Api.Tests.UploadSessions;

// UPRES1: the three settings (defaults, ranges, and a message that names the key) and the folder guard of the temp area.
public sealed class UploadSessionSettingsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ipath-sessions-").FullName;

    private static readonly UploadLimits Limits = new(4L * 1024 * 1024 * 1024, 500);

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Defaults_AreEightMiB_TwoTimesTheCap_And48Hours()
    {
        var settings = UploadSessionConfiguration.From(Config(), Limits);

        (settings.ChunkBytes, settings.MaxPendingBytesPerUser, settings.Lifetime).Should().Be((8L * 1024 * 1024, 8L * 1024 * 1024 * 1024, TimeSpan.FromHours(48)));
        settings.ChunkIdleTime.Should().Be(TimeSpan.FromSeconds(30), "UPLOAD2: a chunk request with no byte for 30 s is ended");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Files:UploadChunkBytes", "1048575")]
    [InlineData("Files:UploadChunkBytes", "67108865")]
    [InlineData("Files:UploadChunkBytes", "eight")]
    [InlineData("Files:MaxPendingUploadBytesPerUser", "0")]
    [InlineData("Files:UploadSessionHours", "0")]
    [InlineData("Files:UploadSessionHours", "169")]
    [InlineData("Files:UploadChunkIdleSeconds", "4")]
    [InlineData("Files:UploadChunkIdleSeconds", "301")]
    [InlineData("Files:UploadChunkIdleSeconds", "soon")]
    public void OutOfRange_StopsTheStart_NamingTheKey(string key, string value)
    {
        var start = () => UploadSessionConfiguration.From(Config((key, value)), Limits);

        start.Should().Throw<InvalidOperationException>().WithMessage($"*'{key}'*");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TheEdgesAreAllowed()
    {
        var settings = UploadSessionConfiguration.From(Config(("Files:UploadChunkBytes", "1048576"), ("Files:UploadSessionHours", "168"), ("Files:MaxPendingUploadBytesPerUser", "5")), Limits);

        (settings.ChunkBytes, settings.Lifetime, settings.MaxPendingBytesPerUser).Should().Be((1048576L, TimeSpan.FromHours(168), 5L));
        UploadSessionConfiguration.From(Config(("Files:UploadChunkBytes", "67108864")), Limits).ChunkBytes.Should().Be(64L * 1024 * 1024);
        UploadSessionConfiguration.From(Config(("Files:UploadChunkIdleSeconds", "5")), Limits).ChunkIdleTime.Should().Be(TimeSpan.FromSeconds(5));
        UploadSessionConfiguration.From(Config(("Files:UploadChunkIdleSeconds", "300")), Limits).ChunkIdleTime.Should().Be(TimeSpan.FromSeconds(300));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TempArea_IsABrotherOfTheSpool_AndMustNotLieInsideOrContainAStoreFolder()
    {
        var files = FileSettings.FromConfiguration(Config(("Files:Root", _root)));
        files.UploadSessionsFolder.Should().Be(Path.Combine(_root, "uploads"));
        files.Spool.Folder.Should().Be(Path.Combine(_root, "spool"));

        foreach (var bad in new[] { Path.Combine(_root, "blobs", "uploads"), Path.Combine(_root, "spool", "uploads"), Path.Combine(_root, "cache"), _root + Path.DirectorySeparatorChar + "thumbnails" })
        {
            var start = () => FileSettings.FromConfiguration(Config(("Files:Root", _root), ("Files:UploadSessionsFolder", bad)));

            start.Should().Throw<InvalidOperationException>().WithMessage("*UploadSessionsFolder*", bad);
        }
    }

    // The room that all users share: the declared bytes of every open upload against the total cap, and the bytes declared and not written yet against the free space.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_CountsEveryUsersOpenUploads_AgainstTheTotalCap_AndTheFreeSpace()
    {
        const long MiB = 1024 * 1024;
        var files = FileSettings.FromConfiguration(Config(("Files:Root", _root)));
        var now = DateTimeOffset.UtcNow;
        UploadSession Session(Guid owner, long size) => new(Guid.NewGuid(), owner, Guid.NewGuid(), null, "a.dat", size, new string('a', 64), MiB, UploadSession.ChunksFor(size, MiB), now, now.AddHours(48));
        var (one, two, three) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var capped = new UploadSessionStore(files, new UploadSessionSettings(MiB, 100 * MiB, TimeSpan.FromHours(48), 10 * MiB), TimeProvider.System, NullLogger<UploadSessionStore>.Instance) { FreeBytesOverride = () => long.MaxValue / 2 };
        var a = await capped.CreateAsync(Session(one, 6 * MiB), Ct);
        a.IsSuccess.Should().BeTrue();
        (await capped.CreateAsync(Session(two, 6 * MiB), Ct)).Error.Should().Be(UploadSessionErrors.StorageFull, "the uploads of all users together would pass the total cap");
        capped.TryDrop(a.Value.Id).Should().BeTrue();
        (await capped.CreateAsync(Session(two, 6 * MiB), Ct)).IsSuccess.Should().BeTrue("the cap counts open uploads only");

        var roomy = new UploadSessionStore(files, new UploadSessionSettings(MiB, 100 * MiB, TimeSpan.FromHours(48), 0), TimeProvider.System, NullLogger<UploadSessionStore>.Instance) { FreeBytesOverride = () => files.Spool.MinFreeBytes + (9 * MiB) };
        foreach (var folder in Directory.GetDirectories(roomy.Folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        (await roomy.CreateAsync(Session(one, 4 * MiB), Ct)).IsSuccess.Should().BeTrue();
        (await roomy.CreateAsync(Session(two, 4 * MiB), Ct)).IsSuccess.Should().BeTrue("4 + 4 declared fit the 9 MiB that may be used");
        (await roomy.CreateAsync(Session(three, 4 * MiB), Ct)).Error.Should().Be(UploadSessionErrors.StorageFull, "what the others declared and have not written is not free for a third");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TotalCap_DefaultIsFiveTimesTheCap_ZeroTurnsItOff_NegativeStopsTheStart()
    {
        UploadSessionConfiguration.From(Config(), Limits).MaxPendingBytesTotal.Should().Be(5 * Limits.MaxBytes);
        UploadSessionConfiguration.From(Config(("Files:MaxPendingUploadBytesTotal", "0")), Limits).MaxPendingBytesTotal.Should().Be(0);
        var start = () => UploadSessionConfiguration.From(Config(("Files:MaxPendingUploadBytesTotal", "-1")), Limits);
        start.Should().Throw<InvalidOperationException>().WithMessage("*'Files:MaxPendingUploadBytesTotal'*");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
