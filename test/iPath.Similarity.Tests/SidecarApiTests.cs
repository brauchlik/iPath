using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using iPath.Similarity.Api;
using iPath.Similarity.Tests.Support;

namespace iPath.Similarity.Tests;

public sealed class SidecarApiTests : IAsyncLifetime
{
    private const string Marker = "ZEBRAQUARTZ";

    private SidecarHost host = null!;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => host = await SidecarHost.StartAsync(ct: Ct);

    public async ValueTask DisposeAsync()
    {
        await host.DisposeAsync();
        SidecarHost.DeleteTemp(host.Folder);
    }

    private async Task<UpsertResponse> UpsertAsync(Guid id, string kind, string text)
    {
        var response = await host.Http.PostAsJsonAsync("v1/vectors", new UpsertRequest([new UpsertItem(id, kind, text)]), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UpsertResponse>(Ct))!;
    }

    private async Task<SearchResponse> SearchTextAsync(string text, string? target = null, int k = 5)
    {
        var response = await host.Http.PostAsJsonAsync("v1/search", new SearchRequest(text, null, null, target, k), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SearchResponse>(Ct))!;
    }

    private async Task<int> EntriesAsync() => (await host.Http.GetFromJsonAsync<StatusResponse>("v1/status", Ct))!.Entries;

    [Fact(Timeout = 60_000)]
    public async Task Upsert_NewText_StoresIt()
    {
        var result = await UpsertAsync(Guid.NewGuid(), "description", "lung mass biopsy");

        result.Should().Be(new UpsertResponse(1, 0));
        (await EntriesAsync()).Should().Be(1);
    }

    [Fact(Timeout = 60_000)]
    public async Task Upsert_SameTextAgain_IsUnchangedAndDoesNotEmbedAgain()
    {
        var id = Guid.NewGuid();
        await UpsertAsync(id, "description", "lung mass biopsy");
        var embedded = host.Embedder.TextsEmbedded;

        var second = await UpsertAsync(id, "description", "lung mass biopsy");

        second.Should().Be(new UpsertResponse(0, 1));
        host.Embedder.TextsEmbedded.Should().Be(embedded);
        (await EntriesAsync()).Should().Be(1);
    }

    [Fact(Timeout = 60_000)]
    public async Task Upsert_ChangedText_ReplacesTheVector()
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        await UpsertAsync(other, "description", "skin lesion melanoma");
        await UpsertAsync(id, "description", "lung mass biopsy");
        await UpsertAsync(id, "description", "skin lesion melanoma excision");

        var hits = await SearchTextAsync("skin lesion melanoma excision", k: 1);

        hits.Hits.Single().CaseId.Should().Be(id);
        (await EntriesAsync()).Should().Be(2);
    }

    [Fact(Timeout = 60_000)]
    public async Task Upsert_TextPreparedTwiceWithOnlyOuterWhitespaceDifferent_IsUnchanged()
    {
        var id = Guid.NewGuid();
        await UpsertAsync(id, "description", "lung mass biopsy");

        var again = await UpsertAsync(id, "description", "  lung mass biopsy \n");

        again.Unchanged.Should().Be(1);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("nonsense")]
    [InlineData("")]
    public async Task Upsert_UnknownKind_IsRefused(string kind)
    {
        var response = await host.Http.PostAsJsonAsync("v1/vectors", new UpsertRequest([new UpsertItem(Guid.NewGuid(), kind, "text")]), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = 60_000)]
    public async Task Upsert_TooManyItems_IsRefused()
    {
        var items = Enumerable.Range(0, 33).Select(i => new UpsertItem(Guid.NewGuid(), "description", $"text {i}")).ToList();

        var response = await host.Http.PostAsJsonAsync("v1/vectors", new UpsertRequest(items), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = 60_000)]
    public async Task Delete_OneKind_LeavesTheOther()
    {
        var id = Guid.NewGuid();
        await UpsertAsync(id, "description", "lung mass");
        await UpsertAsync(id, "assessment", "adenocarcinoma");

        var response = await host.Http.DeleteAsync($"v1/vectors/{id}?kind=assessment", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await EntriesAsync()).Should().Be(1);
        (await host.Client.SearchByIdAsync(id, SimilarityKind.Description, SimilarityKind.Description, 5, Ct)).Should().NotBeNull();
        (await host.Client.SearchByIdAsync(id, SimilarityKind.Assessment, SimilarityKind.Assessment, 5, Ct)).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public async Task Delete_WithoutKind_RemovesBoth()
    {
        var id = Guid.NewGuid();
        await UpsertAsync(id, "description", "lung mass");
        await UpsertAsync(id, "assessment", "adenocarcinoma");

        await host.Http.DeleteAsync($"v1/vectors/{id}", Ct);

        (await EntriesAsync()).Should().Be(0);
    }

    [Fact(Timeout = 60_000)]
    public async Task Search_ByText_ReturnsTheClosestFirstAndOnlyIdsKindsAndScores()
    {
        var near = Guid.NewGuid();
        await UpsertAsync(near, "description", $"{Marker} lung mass biopsy");
        await UpsertAsync(Guid.NewGuid(), "description", "skin lesion melanoma excision");

        var response = await host.Http.PostAsJsonAsync("v1/search", new SearchRequest($"{Marker} lung mass", null, null, null, 2), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        var hits = System.Text.Json.JsonSerializer.Deserialize<SearchResponse>(body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        hits.Hits.First().CaseId.Should().Be(near);
        hits.Hits.First().Score.Should().BeGreaterThan(hits.Hits.Last().Score);
        body.Should().NotContainEquivalentOf(Marker).And.NotContainEquivalentOf("lung");
        System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("hits")[0].EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("caseId", "kind", "score");
    }

    [Fact(Timeout = 60_000)]
    public async Task Search_ByCaseId_LeavesOutTheCaseItselfInTheSameKind()
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        await UpsertAsync(id, "description", "lung mass biopsy");
        await UpsertAsync(other, "description", "lung mass resection");

        var hits = await host.Client.SearchByIdAsync(id, SimilarityKind.Description, SimilarityKind.Description, 5, Ct);

        hits!.Select(h => h.CaseId).Should().Equal(other);
    }

    [Fact(Timeout = 60_000)]
    public async Task Search_ByCaseIdAcrossKinds_FindsTheCasesOwnAssessmentFirst()
    {
        var id = Guid.NewGuid();
        await UpsertAsync(id, "description", "peripheral lung mass with spiculated margin");
        await UpsertAsync(id, "assessment", "peripheral lung adenocarcinoma spiculated");
        await UpsertAsync(Guid.NewGuid(), "assessment", "benign nevus of skin");

        var hits = await host.Client.SearchByIdAsync(id, SimilarityKind.Description, SimilarityKind.Assessment, 5, Ct);

        hits!.First().CaseId.Should().Be(id);
        hits!.First().Kind.Should().Be("assessment");
    }

    [Fact(Timeout = 60_000)]
    public async Task Search_ByCaseIdNotIndexed_Is404()
    {
        var hits = await host.Client.SearchByIdAsync(Guid.NewGuid(), SimilarityKind.Description, SimilarityKind.Description, 5, Ct);

        hits.Should().BeNull();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(0)]
    [InlineData(101)]
    public async Task Search_KOutOfBounds_IsRefused(int k)
    {
        var response = await host.Http.PostAsJsonAsync("v1/search", new SearchRequest("text", null, null, null, k), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = 60_000)]
    public async Task Request_WithoutToken_Is401()
    {
        using var anonymous = new HttpClient { BaseAddress = host.Http.BaseAddress };

        var response = await anonymous.GetAsync("v1/status", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("Bearer wrong-token-0123456789abcdef")]
    [InlineData("Bearer ")]
    [InlineData("test-token-0123456789abcdef")]
    public async Task Request_WithAWrongToken_Is401(string header)
    {
        using var other = new HttpClient { BaseAddress = host.Http.BaseAddress };
        other.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", header);

        var response = await other.GetAsync("v1/status", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = 60_000)]
    public async Task Request_WithTheToken_Is200()
    {
        var response = await host.Http.GetAsync("v1/status", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = 60_000)]
    public void Sidecar_ListensOnLoopbackOnly()
    {
        var uri = new Uri(host.BaseUrl);

        IPAddress.IsLoopback(IPAddress.Parse(uri.Host)).Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public async Task Sidecar_IsNotReachableOnAnotherLocalAddress()
    {
        var port = new Uri(host.BaseUrl).Port;
        var other = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (other is null)
        {
            return;
        }

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        var attempt = async () => await client.GetAsync($"http://{other}:{port}/v1/status", Ct);

        await attempt.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact(Timeout = 60_000)]
    public async Task Request_BodyOverTheLimit_IsRefused()
    {
        var path = SidecarHost.NewTempFolder();
        await using var small = await SidecarHost.StartAsync(Path.Combine(path, "data"), settings: s => s["Sidecar:MaxBodyBytes"] = "2000", ct: Ct);
        try
        {
            var big = new UpsertRequest([new UpsertItem(Guid.NewGuid(), "description", new string('a', 5000))]);

            var response = await small.Http.PostAsJsonAsync("v1/vectors", big, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        }
        finally
        {
            await small.DisposeAsync();
            SidecarHost.DeleteTemp(Path.Combine(path, "data"));
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task Request_OverTheRateLimit_Is429()
    {
        var path = SidecarHost.NewTempFolder();
        await using var limited = await SidecarHost.StartAsync(Path.Combine(path, "data"), settings: s => s["Sidecar:RequestsPerMinute"] = "3", ct: Ct);
        try
        {
            var codes = new List<HttpStatusCode>();
            for (var i = 0; i < 5; i++)
            {
                codes.Add((await limited.Http.GetAsync("v1/status", Ct)).StatusCode);
            }

            codes.Should().Contain(HttpStatusCode.TooManyRequests);
        }
        finally
        {
            await limited.DisposeAsync();
            SidecarHost.DeleteTemp(Path.Combine(path, "data"));
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task Request_WithoutTheToken_DoesNotUseUpTheRateBudget()
    {
        var path = SidecarHost.NewTempFolder();
        await using var limited = await SidecarHost.StartAsync(Path.Combine(path, "data"), settings: s => s["Sidecar:RequestsPerMinute"] = "3", ct: Ct);
        try
        {
            using var anonymous = new HttpClient { BaseAddress = limited.Http.BaseAddress };
            for (var i = 0; i < 10; i++)
            {
                (await anonymous.GetAsync("v1/status", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }

            (await limited.Http.GetAsync("v1/status", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await limited.DisposeAsync();
            SidecarHost.DeleteTemp(Path.Combine(path, "data"));
        }
    }

    [Theory(Timeout = 60_000)]
    [InlineData("--Sidecar:Token=abcdefghijklmnopqrstuvwx")]
    [InlineData("--Sidecar:Token")]
    [InlineData("--sidecar:hashkey=abc")]
    [InlineData("/Embedding:ApiKey=abc")]
    [InlineData("--Source:ConnectionString=Host=x;Password=y")]
    public void CommandLine_RefusesSecrets(string arg)
    {
        var apply = () => SimConfiguration.Apply(new Microsoft.Extensions.Configuration.ConfigurationBuilder(), [arg]);

        apply.Should().Throw<InvalidOperationException>().WithMessage("*not on the command line*");
    }

    [Fact(Timeout = 60_000)]
    public void CommandLine_AllowsOtherSettings()
    {
        var apply = () => SimConfiguration.Apply(new Microsoft.Extensions.Configuration.ConfigurationBuilder(), ["--Sidecar:Port", "5400", "--Index:BatchSize=4"]);

        apply.Should().NotThrow();
    }

    [Fact(Timeout = 60_000)]
    public async Task Embedding_Failure_Is502ProblemDetailsWithoutTextOrTokenInTheLog()
    {
        host.Embedder.Fail = true;

        var response = await host.Http.PostAsJsonAsync("v1/vectors", new UpsertRequest([new UpsertItem(Guid.NewGuid(), "description", $"{Marker} secret clinical text")]), Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        body.Should().Contain("\"status\":502").And.NotContain(Marker);
        host.Logs.All.Should().NotContain(Marker).And.NotContain(SidecarHost.Token).And.NotContain("secret clinical");
    }

    [Fact(Timeout = 60_000)]
    public async Task NormalTraffic_LogsNeitherTextNorToken()
    {
        var id = Guid.NewGuid();
        await UpsertAsync(id, "description", $"{Marker} lung mass");
        await SearchTextAsync($"{Marker} lung");
        await host.Http.DeleteAsync($"v1/vectors/{id}", Ct);

        host.Logs.All.Should().NotContain(Marker).And.NotContain(SidecarHost.Token);
    }

    [Fact(Timeout = 60_000)]
    public async Task VectorFile_NeverHoldsTheText()
    {
        await UpsertAsync(Guid.NewGuid(), "description", $"{Marker} lung mass biopsy");
        await UpsertAsync(Guid.NewGuid(), "assessment", $"{Marker} adenocarcinoma");

        var bytes = new List<byte[]>();
        foreach (var file in Directory.GetFiles(host.Folder))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, Ct);
            bytes.Add(memory.ToArray());
        }

        bytes.Should().NotBeEmpty();
        bytes.Should().OnlyContain(b => !System.Text.Encoding.UTF8.GetString(b).Contains(Marker, StringComparison.OrdinalIgnoreCase));
    }

    [Fact(Timeout = 60_000)]
    public async Task VectorFile_IsReadableByTheCurrentUserOnly()
    {
        await UpsertAsync(Guid.NewGuid(), "description", "lung mass");
        var files = Directory.GetFiles(host.Folder);

        files.Select(Path.GetFileName).Should().Contain("similarity.db").And.Contain(f => f!.EndsWith("-wal", StringComparison.Ordinal));
        foreach (var file in files)
        {
            if (OperatingSystem.IsWindows())
            {
                var security = new FileInfo(file).GetAccessControl();
                security.AreAccessRulesProtected.Should().BeTrue(file);
                security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Count.Should().Be(1, file);
            }
            else
            {
                File.GetUnixFileMode(file).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite, file);
            }
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task Restart_WithAnotherModel_RebuildsTheIndexFromScratch()
    {
        var folder = host.Folder;
        await UpsertAsync(Guid.NewGuid(), "description", "lung mass");
        await host.DisposeAsync();

        await using var rebuilt = await SidecarHost.StartAsync(folder, model: "other-model", ct: Ct);
        host = rebuilt;
        (await EntriesAsync()).Should().Be(0);
        await UpsertAsync(Guid.NewGuid(), "description", "lung mass");

        (await EntriesAsync()).Should().Be(1);
    }

    [Fact(Timeout = 60_000)]
    public async Task Restart_WithTheSameModel_KeepsTheIndex()
    {
        var folder = host.Folder;
        await UpsertAsync(Guid.NewGuid(), "description", "lung mass");
        await host.DisposeAsync();

        host = await SidecarHost.StartAsync(folder, ct: Ct);

        (await EntriesAsync()).Should().Be(1);
    }

    [Fact(Timeout = 60_000)]
    public async Task Start_WithADataFolderInsideARepo_IsRefused()
    {
        var repo = SidecarHost.NewTempFolder();
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        try
        {
            var start = async () => await SidecarHost.StartAsync(Path.Combine(repo, "vectors"), ct: Ct);

            await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*git checkout*");
            Directory.Exists(Path.Combine(repo, "vectors")).Should().BeFalse();
        }
        finally
        {
            SidecarHost.DeleteTemp(Path.Combine(repo, "x"));
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task Start_WithADataFolderInsideTheFilesRoot_IsRefused()
    {
        var files = SidecarHost.NewTempFolder();
        try
        {
            var start = async () => await SidecarHost.StartAsync(Path.Combine(files, "blobs", "vectors"), settings: s => s["Sidecar:FilesRoot"] = files, ct: Ct);

            await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Files root*");
        }
        finally
        {
            SidecarHost.DeleteTemp(Path.Combine(files, "x"));
        }
    }

    [Theory(Timeout = 60_000)]
    [InlineData("Sidecar:HashKey", "short")]
    [InlineData("Sidecar:HashKey", "")]
    public async Task Start_WithoutAHashKey_IsRefused(string key, string value)
    {
        var folder = Path.Combine(SidecarHost.NewTempFolder(), "data");

        var start = async () => await SidecarHost.StartAsync(folder, settings: s => s[key] = value, ct: Ct);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*HashKey*");
    }

    [Fact(Timeout = 60_000)]
    public async Task Restart_WithAnotherHashKey_RebuildsTheIndexFromScratch()
    {
        var folder = host.Folder;
        await UpsertAsync(Guid.NewGuid(), "description", "lung mass");
        await host.DisposeAsync();

        host = await SidecarHost.StartAsync(folder, settings: s => s["Sidecar:HashKey"] = "another-key-0123456789abcdef0123456789", ct: Ct);

        (await EntriesAsync()).Should().Be(0);
    }

    [Fact(Timeout = 60_000)]
    public async Task VectorFile_HoldsAKeyedHashNotAPlainSha256OfTheText()
    {
        const string text = "lung mass biopsy";
        await UpsertAsync(Guid.NewGuid(), "description", text);
        var plain = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        var keyed = new iPath.Similarity.Embedding.TextHasher(System.Text.Encoding.UTF8.GetBytes(SidecarHost.HashKey)).Of(text);

        var all = string.Concat(await Task.WhenAll(Directory.GetFiles(host.Folder).Select(async f =>
        {
            await using var stream = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, Ct);
            return System.Text.Encoding.Latin1.GetString(memory.ToArray());
        })));

        all.Should().NotContain(plain).And.Contain(keyed);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("Sidecar:Token", "short")]
    [InlineData("Sidecar:Token", "")]
    [InlineData("Embedding:Model", "")]
    public async Task Start_WithoutATokenOrModel_IsRefused(string key, string value)
    {
        var folder = Path.Combine(SidecarHost.NewTempFolder(), "data");

        var start = async () => await SidecarHost.StartAsync(folder, settings: s => s[key] = value, ct: Ct);

        await start.Should().ThrowAsync<InvalidOperationException>();
    }
}
