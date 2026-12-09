using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Application.UploadLinks;
using iPath.Application.UploadSessions;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.UploadSessions;

// CHUNK1: the optional hint maxChunkBytes of the start call. The session's chunk size is min(server size, hint), never below 1 MiB, and it is the SESSION's size that bounds every chunk.
// The host here has a server chunk size of 4 MiB (the other upload tests run at the 1 MiB minimum, where a hint cannot show). Sqlite only: the hint does not touch the database.
public sealed class ChunkHintTests(ChunkHintApiFactory factory) : IClassFixture<ChunkHintApiFactory>
{
    private const long MiB = 1024 * 1024;

    private readonly ChunkHintApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A hint below the server's size: the session uses the hint and a whole upload with 1 MiB pieces completes, byte for byte (complete checks the SHA-256 of the whole file against the declared one).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Hint_BelowTheServerSize_IsTheSessionsChunkSize_AndAFullUploadCompletes()
    {
        var s = await SceneAsync("hint-low");
        var content = ResumableUploadTests.Content((2 * MiB) + (MiB / 2));

        var started = await StartOkAsync(s.Owner, s.Case.Id, content, hint: MiB);

        started.ChunkSize.Should().Be(MiB);
        started.ChunkCount.Should().Be(3);
        for (var i = 0; i < started.ChunkCount; i++)
        {
            (await PutAsync(s.Owner, started.UploadId, i, ResumableUploadTests.Slice(content, i, started.ChunkSize))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var status = (await s.Owner.GetFromJsonAsync<UploadSessionDto>($"/api/uploads/{started.UploadId}", Ct))!;
        status.ChunkSize.Should().Be(MiB);
        status.ChunkCount.Should().Be(3);
        status.Received.Should().Equal(0, 1, 2);
        var complete = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        complete.StatusCode.Should().Be(HttpStatusCode.Created, await complete.Content.ReadAsStringAsync(Ct));
        var file = (await complete.Content.ReadFromJsonAsync<CaseImageDto>(CaseAccessTestsJson, Ct))!;
        (file.Size, file.Sha256).Should().Be((content.Length, ResumableUploadTests.Sha(content)));
    }

    // No hint: the server's size, as before. A hint above it is ignored; a hint of exactly its size changes nothing; a hint below 1 MiB is raised to 1 MiB (not an error: "as small as you go").
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Hint_Missing_Above_Equal_OrBelowOneMiB_GivesServerSize_ServerSize_ServerSize_OneMiB()
    {
        var s = await SceneAsync("hint-rules");
        var content = ResumableUploadTests.Content(1000); // the declared size does not matter here, and small sessions stay clear of the user's pending cap

        (await StartOkAsync(s.Owner, s.Case.Id, content, hint: null)).ChunkSize.Should().Be(4 * MiB);
        (await StartOkAsync(s.Owner, s.Case.Id, content, hint: 100 * MiB)).ChunkSize.Should().Be(4 * MiB);
        (await StartOkAsync(s.Owner, s.Case.Id, content, hint: 4 * MiB)).ChunkSize.Should().Be(4 * MiB);
        (await StartOkAsync(s.Owner, s.Case.Id, content, hint: 3 * MiB)).ChunkSize.Should().Be(3 * MiB);
        (await StartOkAsync(s.Owner, s.Case.Id, content, hint: 512 * 1024)).ChunkSize.Should().Be(MiB);
        (await StartOkAsync(s.Owner, s.Case.Id, content, hint: 1)).ChunkSize.Should().Be(MiB);
    }

    // A hint that is no positive whole number is refused as a plain 400 (a zero or negative number with Upload.ChunkHintInvalid; text or a fraction by the JSON binding), nothing is started.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Hint_ZeroNegativeOrNotANumber_Is400()
    {
        var s = await SceneAsync("hint-bad");
        var content = ResumableUploadTests.Content(1000);
        var sha = ResumableUploadTests.Sha(content);

        foreach (var bad in new long[] { 0, -1 })
        {
            await AccountTests.AssertProblemAsync(await PostStartAsync(s.Owner, s.Case.Id, content.Length, sha, bad), HttpStatusCode.BadRequest, "Upload.ChunkHintInvalid");
        }

        foreach (var json in new[] { "\"big\"", "1.5" })
        {
            using var body = new StringContent($$"""{"fileName":"x.dat","size":1000,"sha256":"{{sha}}","maxChunkBytes":{{json}}}""", new MediaTypeHeaderValue("application/json"));
            (await s.Owner.PostAsync($"/api/cases/{s.Case.Id}/uploads", body, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    // The session's size is the bound, not the global one: a session started with a 1 MiB hint takes a 1 MiB piece (the content has 41 bytes of prefix: seven pieces) and refuses a 2 MiB piece (the server's 4 MiB would allow it), a session
    // without a hint takes the 4 MiB piece and refuses a piece of 1 MiB at index 0 (it is neither the chunk size nor the last chunk).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TheSessionsChunkSize_IsTheBound_NotTheServers()
    {
        var s = await SceneAsync("hint-bound");
        var content = ResumableUploadTests.Content(6 * MiB);

        var small = await StartOkAsync(s.Owner, s.Case.Id, content, hint: MiB);
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, small.UploadId, 0, ResumableUploadTests.Slice(content, 0, 2 * MiB)), HttpStatusCode.BadRequest, "Upload.ChunkLengthInvalid");
        (await PutAsync(s.Owner, small.UploadId, 0, ResumableUploadTests.Slice(content, 0, MiB))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, small.UploadId, 7, ResumableUploadTests.Slice(content, 0, MiB)), HttpStatusCode.BadRequest, "Upload.ChunkIndexInvalid");

        var plain = await StartOkAsync(s.Owner, s.Case.Id, content, hint: null);
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, plain.UploadId, 0, ResumableUploadTests.Slice(content, 0, MiB)), HttpStatusCode.BadRequest, "Upload.ChunkLengthInvalid");
        (await PutAsync(s.Owner, plain.UploadId, 0, ResumableUploadTests.Slice(content, 0, 4 * MiB))).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // The upload-link route the converter uses is the same start call: the hint works with a link's ticket, and the status read through the link tells the session's size.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Hint_ThroughAnUploadLink_IsHonoured()
    {
        var s = await SceneAsync("hint-link");
        var response = await s.Owner.PostAsync($"/api/cases/{s.Case.Id}/upload-links", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var link = (await response.Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
        using var client = _factory.CreateTokenClient(link.Ticket);
        var slide = WsiContent.DziZip();

        var started = await StartOkAsync(client, s.Case.Id, slide, hint: MiB);

        started.ChunkSize.Should().Be(MiB);
        (await client.GetFromJsonAsync<UploadSessionDto>($"/api/uploads/{started.UploadId}", Ct))!.ChunkSize.Should().Be(MiB);
        (await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonNode>("/api/upload-limits", Ct))!["chunkBytes"]!.GetValue<long>().Should().Be(4 * MiB, "the limits still tell the server's size");
    }

    private static readonly System.Text.Json.JsonSerializerOptions CaseAccessTestsJson = iPath.Api.Tests.Cases.CaseAccessTests.JsonOptions;

    private Task<HttpResponseMessage> PostStartAsync(HttpClient client, Guid caseId, long size, string sha256, long? hint) =>
        client.PostAsJsonAsync($"/api/cases/{caseId}/uploads", new { fileName = "hint.dat", size, sha256, maxChunkBytes = hint }, Ct);

    private async Task<UploadSessionCreatedDto> StartOkAsync(HttpClient client, Guid caseId, byte[] content, long? hint)
    {
        var response = hint is null
            ? await client.PostAsJsonAsync($"/api/cases/{caseId}/uploads", new { fileName = "hint.dat", size = content.Length, sha256 = ResumableUploadTests.Sha(content) }, Ct)
            : await PostStartAsync(client, caseId, content.Length, ResumableUploadTests.Sha(content), hint);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadSessionCreatedDto>(Ct))!;
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, Guid uploadId, int index, byte[] bytes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{uploadId}/chunks/{index}") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("X-Chunk-Sha256", ResumableUploadTests.Sha(bytes));
        return await client.SendAsync(request, Ct);
    }

    private async Task<Scene> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, prefix);
        await _factory.SetSlideScanAsync(community.Id, true, Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, account) = await _factory.SignedInClientAsync(prefix, Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        return new Scene(owner, @case);
    }

    private sealed record Scene(HttpClient Owner, Case Case);

    private static ChunkHintApiFactory Initialize(ChunkHintApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class ChunkHintApiFactory : ApiFactory
{
    public ChunkHintApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        ExtraSettings = new Dictionary<string, string>
        {
            ["Files:MaxUploadBytes"] = (8L * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Files:UploadChunkBytes"] = (4L * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
}
