using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Api.Cases;
using iPath.Api.Tests.Mail;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Cases;

// F1 fix round: the per-user quotas (stored bytes in all, bytes per UTC day) counted while the upload streams, and the
// per-user limit of simultaneous uploads. Each test runs a host of its own with the settings it needs.
public abstract class UploadQuotaTests(TestBackend backend)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stored_QuotaCrossed_RefusedWithTheQuotaNamedAndEarlierFilesStay()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = "1000" });

        var first = await scene.UploadAsync(new byte[600], "a.bin");
        var second = await scene.UploadAsync(new byte[600], "b.bin");
        var third = await scene.UploadAsync(new byte[300], "c.bin");

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        await ExpectQuotaAsync(second, "stored");
        third.StatusCode.Should().Be(HttpStatusCode.Created, "300 + 600 still fits");
        scene.BlobFiles().Should().HaveCount(2, "the refused upload left nothing behind");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stored_QuotaCountsEveryKind()
    {
        var png = TestContent.ImageBytes(MagickFormat.Png, 64, 64);
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = (600 + png.Length - 1).ToString() });

        var file = await scene.UploadAsync(new byte[600], "a.bin");
        var image = await scene.UploadAsync(png, "b.png");

        file.StatusCode.Should().Be(HttpStatusCode.Created);
        await ExpectQuotaAsync(image, "stored");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stored_DeletedFilesFreeTheQuota()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = "1000" });
        var first = await scene.UploadOkAsync(new byte[600], "a.bin");
        await ExpectQuotaAsync(await scene.UploadAsync(new byte[600], "b.bin"), "stored");

        var removed = await scene.Client.DeleteAsync($"/api/cases/{scene.CaseId}/images/{first.Id}", Ct);
        var again = await scene.UploadAsync(new byte[600], "b.bin");

        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        again.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(LegacyImageStatus.OnShare)]
    [InlineData(LegacyImageStatus.NotChecked)]
    [InlineData(LegacyImageStatus.Missing)]
    [InlineData(LegacyImageStatus.NeedsConversion)]
    public async Task Stored_ImportedRowWithoutBytesInTheStore_DoesNotCountWhateverItsSizeSays(LegacyImageStatus status)
    {
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = "1000" });
        await scene.AddImportedAsync(status, 5_000_000);

        var upload = await scene.UploadAsync(new byte[900], "a.bin");

        upload.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stored_ManyOnShareRows_CommunityFullByNativeUploadsStillRefuses()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = "1000" });
        for (var i = 0; i < 5; i++)
        {
            await scene.AddImportedAsync(LegacyImageStatus.OnShare, 1_000_000);
        }

        var first = await scene.UploadAsync(new byte[900], "a.bin");
        var second = await scene.UploadAsync(new byte[200], "b.bin");

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        await ExpectQuotaAsync(second, "stored");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stored_MovedRow_Counts()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = "1000" });
        await scene.AddImportedAsync(LegacyImageStatus.Moved, 600);

        var upload = await scene.UploadAsync(new byte[600], "a.bin");

        await ExpectQuotaAsync(upload, "stored");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stored_RowThatBecomesMoved_CountsFromThenOn()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = "1000" });
        var row = await scene.AddImportedAsync(LegacyImageStatus.OnShare, 600);
        (await scene.UploadAsync(new byte[300], "a.bin")).StatusCode.Should().Be(HttpStatusCode.Created);

        await scene.SetStatusAsync(row, LegacyImageStatus.Moved);

        await ExpectQuotaAsync(await scene.UploadAsync(new byte[200], "b.bin"), "stored");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stored_ImportedRowWithAnAttachedOriginal_Counts()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = "1000" });
        await scene.AddImportedAsync(LegacyImageStatus.NotChecked, 600, attachOriginal: true);

        var upload = await scene.UploadAsync(new byte[600], "a.bin");

        await ExpectQuotaAsync(upload, "stored");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Daily_QuotaCrossed_RefusedAndTheNextUtcDayStartsAfresh()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxBytesPerUserPerDay"] = "1000" });

        var first = await scene.UploadAsync(new byte[600], "a.bin");
        var second = await scene.UploadAsync(new byte[600], "b.bin");
        scene.Time.Advance(TimeSpan.FromDays(1));
        var nextDay = await scene.UploadAsync(new byte[600], "c.bin");

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        await ExpectQuotaAsync(second, "daily");
        nextDay.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Daily_DeletingFilesDoesNotGiveTheDayBack()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxBytesPerUserPerDay"] = "1000" });
        var first = await scene.UploadOkAsync(new byte[600], "a.bin");
        await scene.Client.DeleteAsync($"/api/cases/{scene.CaseId}/images/{first.Id}", Ct);

        var second = await scene.UploadAsync(new byte[600], "b.bin");

        await ExpectQuotaAsync(second, "daily");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Daily_TheDayRollsOverAtUtcMidnight()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxBytesPerUserPerDay"] = "1000" }, new DateTimeOffset(ApiFactory.StartTime.UtcDateTime.Date.AddDays(1).AddMinutes(-1), TimeSpan.Zero));
        (await scene.UploadAsync(new byte[900], "a.bin")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await scene.UploadAsync(new byte[900], "b.bin")).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        scene.Time.Advance(TimeSpan.FromMinutes(2));

        (await scene.UploadAsync(new byte[900], "c.bin")).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("0")]
    [InlineData("")]
    public async Task Quotas_ZeroOrEmpty_AreUnlimited(string value)
    {
        await using var scene = await StartAsync(new() { ["Files:MaxStoredBytesPerUser"] = value, ["Files:MaxBytesPerUserPerDay"] = value });

        for (var i = 0; i < 3; i++)
        {
            (await scene.UploadAsync(new byte[500 * 1024], $"{i}.bin")).StatusCode.Should().Be(HttpStatusCode.Created);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Quotas_NotSet_AreUnlimited()
    {
        await using var scene = await StartAsync(new());

        for (var i = 0; i < 3; i++)
        {
            (await scene.UploadAsync(new byte[500 * 1024], $"{i}.bin")).StatusCode.Should().Be(HttpStatusCode.Created);
        }
    }

    // Break: the quotas counted only after the whole body was read.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Files:MaxStoredBytesPerUser", "stored")]
    [InlineData("Files:MaxBytesPerUserPerDay", "daily")]
    public async Task Quota_CrossedMidStream_RefusedWithoutReadingTheRestAndNothingKept(string setting, string quota)
    {
        await using var scene = await StartAsync(new() { [setting] = (100 * 1024).ToString() });
        var body = new GeneratedStream("plain text, then zeros"u8.ToArray(), ApiFactory.MaxUploadBytes - 1024);
        using var form = new MultipartFormDataContent();
        var part = new StreamContent(body);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(part, "file", "big.bin");

        var response = await scene.Client.PostAsync($"/api/cases/{scene.CaseId}/images", form, Ct);

        await ExpectQuotaAsync(response, quota);
        body.BytesRead.Should().BeLessThan(ApiFactory.MaxUploadBytes / 2, "the upload is refused at the byte that crosses the quota");
        scene.BlobFiles().Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Concurrency_FourthSimultaneousUpload_429AndASlotFreesWhenOneEnds()
    {
        await using var scene = await StartAsync(new());
        var gate = new TaskCompletionSource();
        var running = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < 3; i++)
        {
            running.Add(scene.UploadHeldAsync(await scene.NewCaseAsync(), $"held{i}.bin", gate.Task));
        }

        var concurrency = scene.Host.Services.GetRequiredService<UploadConcurrency>();
        await WaitUntilAsync(() => concurrency.Active(scene.UserKey) == 3);

        var fourth = await scene.UploadAsync(new byte[10], "fourth.bin");
        gate.SetResult();
        var finished = await Task.WhenAll(running);
        var fifth = await scene.UploadAsync(new byte[10], "fifth.bin");

        fourth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await fourth.ProblemCodeAsync(Ct)).Should().Be("Upload.TooManyAtOnce");
        finished.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created);
        fifth.StatusCode.Should().Be(HttpStatusCode.Created);
        concurrency.Active(scene.UserKey).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Concurrency_ALimitOfOne_IsHonouredAndAnotherUserIsNotAffected()
    {
        await using var scene = await StartAsync(new() { ["Files:MaxConcurrentUploadsPerUser"] = "1" });
        var gate = new TaskCompletionSource();
        var held = scene.UploadHeldAsync(await scene.NewCaseAsync(), "held.bin", gate.Task);
        var concurrency = scene.Host.Services.GetRequiredService<UploadConcurrency>();
        await WaitUntilAsync(() => concurrency.Active(scene.UserKey) == 1);

        var second = await scene.UploadAsync(new byte[10], "second.bin");
        var (otherClient, otherCase) = await scene.OtherUserAsync();
        var other = await CaseEntryTests.UploadAsync(otherClient, otherCase, new byte[10], "other.bin", "application/octet-stream");
        gate.SetResult();
        await held;

        second.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        other.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private static async Task ExpectQuotaAsync(HttpResponseMessage response, string quota)
    {
        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be("Upload.QuotaExceeded");
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        json.RootElement.GetProperty("quota").GetString().Should().Be(quota);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            DateTime.UtcNow.Should().BeBefore(deadline, "the held uploads must reach the server");
            await Task.Delay(20, Ct);
        }
    }

    private async Task<Scene> StartAsync(Dictionary<string, string> settings, DateTimeOffset? startAt = null)
    {
        var time = new FakeTimeProvider(startAt ?? ApiFactory.StartTime);
        var host = CreateHost(backend, time, settings);
        await host.InitializeAsync();
        _ = host.Services;
        var community = await host.CreateCommunityAsync(Ct, "Quota");
        var group = await host.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await host.SignedInClientAsync("quota", Ct);
        await host.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var caseId = await StartCaseAsync(client, group.Id);
        return new Scene(host, time, client, caseId, group.Id, community.Id, account.Id.ToString());
    }

    private static async Task<Guid> StartCaseAsync(HttpClient client, Guid groupId)
    {
        var created = await client.PostAsJsonAsync($"/api/groups/{groupId}/cases", new { title = "Quota" }, Ct);
        return (await created.Content.ReadFromJsonAsync<CaseVersionDto>(CaseAccessTests.JsonOptions, Ct))!.Id;
    }

    private sealed class Scene(ApiFactory host, FakeTimeProvider time, HttpClient client, Guid caseId, Guid groupId, Guid communityId, string userKey) : IAsyncDisposable
    {
        public ApiFactory Host => host;

        public FakeTimeProvider Time => time;

        public HttpClient Client => client;

        public Guid CaseId => caseId;

        public string UserKey => userKey;

        public Task<HttpResponseMessage> UploadAsync(byte[] bytes, string name) =>
            CaseEntryTests.UploadAsync(client, caseId, bytes, name, "application/octet-stream");

        public async Task<CaseImageDto> UploadOkAsync(byte[] bytes, string name)
        {
            var response = await UploadAsync(bytes, name);
            response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
            return (await response.Content.ReadFromJsonAsync<CaseImageDto>(CaseAccessTests.JsonOptions, Ct))!;
        }

        // An upload that sends its first bytes and then waits for the gate before it ends.
        public async Task<HttpResponseMessage> UploadHeldAsync(Guid target, string name, Task gate)
        {
            await Task.Yield();
            using var form = new MultipartFormDataContent();
            var part = new StreamContent(new HeldStream("held upload"u8.ToArray(), gate));
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, "file", name);
            return await client.PostAsync($"/api/cases/{target}/images", form, Ct);
        }


        // An imported row of this user (placeholder or share file) with the status and Size set directly, as the check pass or the move job leaves it.
        public async Task<Guid> AddImportedAsync(LegacyImageStatus status, long size, bool attachOriginal = false)
        {
            var document = CaseDocument.Image(Guid.CreateVersion7(), caseId, null, 0, null).Value;
            var image = CaseImage.CreateWithoutOriginal(document.Id, caseId, "imported.jpg", "image/jpeg", "default", CaseImage.BlobKeyFor(caseId, document.Id)).Value;
            var hash = attachOriginal ? new string('a', CaseImage.ContentHashLength) : null;
            if (hash is not null)
            {
                image.AttachOriginal(size, "default", hash).IsSuccess.Should().BeTrue();
            }

            await host.SaveAsync(
                db =>
                {
                    db.CaseDocuments.Add(document);
                    db.CaseImages.Add(image);
                },
                Ct);
            await host.WithDbContextAsync(db => db.CaseImages.Where(i => i.Id == document.Id).ExecuteUpdateAsync(
                s => s.SetProperty(i => EF.Property<string>(i, "CreatedBy"), userKey)
                    .SetProperty(i => i.Size, size)
                    .SetProperty(i => EF.Property<LegacyImageStatus?>(i, "ImportStatus"), status),
                Ct));
            return document.Id;
        }

        public Task SetStatusAsync(Guid id, LegacyImageStatus status) =>
            host.WithDbContextAsync(db => db.CaseImages.Where(i => i.Id == id).ExecuteUpdateAsync(
                s => s.SetProperty(i => EF.Property<LegacyImageStatus?>(i, "ImportStatus"), status),
                Ct));
        public Task<Guid> NewCaseAsync() => StartCaseAsync(client, groupId);

        public async Task<(HttpClient Client, Guid CaseId)> OtherUserAsync()
        {
            var (other, account) = await host.SignedInClientAsync("quotaother", Ct);
            await host.AddMembershipAsync(communityId, account.Id, CommunityRole.Member, Ct);
            return (other, await StartCaseAsync(other, groupId));
        }

        public string[] BlobFiles()
        {
            var root = Path.Combine(host.FilesRoot, "blobs", "cases");
            return Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : [];
        }

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    // Its first bytes at once, the rest of the body only after the gate opens.
    private sealed class HeldStream(byte[] first, Task gate) : Stream
    {
        private int _sent;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_sent >= first.Length)
            {
                gate.GetAwaiter().GetResult();
                return 0;
            }

            var n = Math.Min(buffer.Length, first.Length - _sent);
            first.AsSpan(_sent, n).CopyTo(buffer);
            _sent += n;
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent >= first.Length)
            {
                await gate.WaitAsync(cancellationToken);
                return 0;
            }

            return Read(buffer.Span);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed class SqliteUploadQuotaTests(SqliteBackend fixture) : UploadQuotaTests(fixture.Backend), IClassFixture<SqliteBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings) =>
        new SqliteApiFactory(backend) { Time = time, ExtraSettings = settings };
}

public sealed class PostgresUploadQuotaTests(PostgresBackend fixture) : UploadQuotaTests(fixture.Backend), IClassFixture<PostgresBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings) =>
        new PostgresApiFactory(backend) { Time = time, ExtraSettings = settings };
}
