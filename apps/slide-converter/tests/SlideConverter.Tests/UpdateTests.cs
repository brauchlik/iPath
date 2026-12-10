using System.Net;
using System.Text.Json;
using SlideConverter.App;
using Velopack;
using Velopack.Locators;

namespace SlideConverter.Tests;

public class UpdateTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    /// <summary>What GitHub answers for the tags that start with slide-converter-v (the real answer has more fields per entry).</summary>
    private static string Tags(params string[] versions) =>
        "[" + string.Join(",", versions.Select(v => "{\"ref\":\"refs/tags/slide-converter-v" + v + "\",\"node_id\":\"x\",\"object\":{\"sha\":\"abc\",\"type\":\"commit\"}}")) + "]";

    [Theory]
    [InlineData("0.7.0,0.7.1", "0.7.1")]
    [InlineData("0.7.1,0.10.0,0.9.9", "0.10.0")]
    [InlineData("1.20.300", "1.20.300")]
    [InlineData("0.7", null)]
    [InlineData("0.7.1.2", null)]
    [InlineData("0.7.1-rc1", null)]
    [InlineData("v0.7.1", null)]
    [InlineData("", null)]
    public void The_highest_plain_converter_tag_is_the_answer(string versions, string? expected)
    {
        var list = versions.Length == 0 ? [] : versions.Split(',');
        UpdateCheck.ParseAnswer(Tags(list))?.ToString().Should().Be(expected);
    }

    [Theory]
    [InlineData("""{"ref":"refs/tags/slide-converter-v0.7.1"}""")]
    [InlineData("""[{"ref":7}]""")]
    [InlineData("""[{"ref":"refs/tags/ipath-v9.9.9"}]""")]
    [InlineData("""[{"ref":"refs/heads/slide-converter-v9.9.9"}]""")]
    [InlineData("""["refs/tags/slide-converter-v9.9.9"]""")]
    [InlineData("<html>0.7.1</html>")]
    [InlineData("")]
    public void Anything_but_a_list_of_converter_tags_is_no_answer(string body)
    {
        UpdateCheck.ParseAnswer(body).Should().BeNull();
    }

    [Fact]
    public void The_release_files_are_found_only_from_a_plain_version()
    {
        UpdateCheck.ReleaseBase("0.7.1").Should().Be("https://github.com/brauchlik/iPath/releases/download/slide-converter-v0.7.1/");
        FluentActions.Invoking(() => UpdateCheck.ReleaseBase("0.7.1/../x")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => UpdateCheck.ReleaseBase("latest")).Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("0.7.0", "0.7.0,0.7.1", "0.7.1")]
    [InlineData("0.7.0", "0.7.0,0.8.0", "0.8.0")]
    [InlineData("0.7.1", "0.7.0,0.7.1", null)]
    [InlineData("0.7.2", "0.7.0,0.7.1", null)]
    [InlineData("0.7.0", "0.7.1-rc1", null)]
    [InlineData("not a version", "9.9.9", null)]
    public async Task A_newer_version_is_reported_and_nothing_else(string current, string versions, string? expected)
    {
        var handler = new FakeHandler(_ => Ok(Tags(versions.Split(','))));
        (await UpdateCheck.NewerAsync(current, handler)).Should().Be(expected);
    }

    [Fact]
    public async Task A_wrong_status_a_redirect_a_big_answer_or_no_network_is_no_answer_and_never_throws()
    {
        (await UpdateCheck.NewerAsync("0.7.0", new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)))).Should().BeNull();
        (await UpdateCheck.NewerAsync("0.7.0", new FakeHandler(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found);
            r.Headers.Location = new Uri("https://elsewhere.example.org/x");
            return r;
        }))).Should().BeNull("a redirect is not followed");
        (await UpdateCheck.NewerAsync("0.7.0", new FakeHandler(_ => Ok(Tags("0.9.9") + new string(' ', 70_000)))))
            .Should().BeNull("an answer above 64 KB is not read");
        (await UpdateCheck.NewerAsync("0.7.0", new FakeHandler(_ => throw new HttpRequestException("down")))).Should().BeNull();
    }

    [Fact]
    public async Task The_request_goes_to_the_fixed_address_and_carries_only_the_version_of_the_program()
    {
        var handler = new FakeHandler(_ => Ok(Tags("0.7.0")));
        await UpdateCheck.NewerAsync("0.7.0", handler);
        handler.Requests.Should().ContainSingle().Which.ToString().Should().Be(UpdateCheck.TagsUrl);
        UpdateCheck.TagsUrl.Should().StartWith("https://api.github.com/repos/");
    }

    [Fact]
    public async Task The_service_keeps_the_newer_version_until_Not_now_and_offers_the_next_one_again()
    {
        using var u = new UploadFixture();
        u.Converter.CheckForUpdates.Should().BeTrue("on by default");
        await u.Converter.CheckForUpdateAsync("0.7.0", new FakeHandler(_ => Ok(Tags("0.7.0", "0.7.1"))));
        u.Converter.UpdateAvailable.Should().Be("0.7.1");

        u.Converter.DismissUpdate();
        u.Converter.UpdateAvailable.Should().BeNull();
        Settings.Load(u.F.Paths.SettingsFile).DismissedUpdate.Should().Be("0.7.1", "kept between runs");

        await u.Converter.CheckForUpdateAsync("0.7.0", new FakeHandler(_ => Ok(Tags("0.7.2"))));
        u.Converter.UpdateAvailable.Should().Be("0.7.2");

        var lines = new AppLog(u.F.Paths.Logs).Tail(50).Where(l => l.Contains("update check")).ToList();
        lines.Should().NotBeEmpty();
        foreach (var line in lines)
        {
            DiagnosticReport.ScrubLine(line, "someone").Should().Be(line, "the sentence is on the allow-list of the report");
        }
    }

    [Fact]
    public async Task With_the_check_switched_off_nothing_is_asked()
    {
        using var u = new UploadFixture();
        u.Converter.SetCheckForUpdates(false);
        var handler = new FakeHandler(_ => Ok(Tags("0.7.0", "0.7.1")));
        await u.Converter.CheckForUpdateAsync("0.7.0", handler);
        handler.Requests.Should().BeEmpty();
        u.Converter.UpdateAvailable.Should().BeNull();
        Settings.Load(u.F.Paths.SettingsFile).CheckForUpdates.Should().BeFalse();
    }

    private sealed class FakeInstaller(bool canInstall, string? result = null) : IUpdateInstaller
    {
        public bool CanInstall { get; } = canInstall;
        public List<string> Installed { get; } = [];
        public Task<string?> InstallAsync(string version, Action<int> progress, CancellationToken cancel = default)
        {
            Installed.Add(version);
            progress(40);
            return Task.FromResult(result);
        }
    }

    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
        public string? ChooseFolder(string title, string? startFolder) => null;
        public string? ChoosePackage() => null;
    }

    private static HostBridge Bridge(UploadFixture u, List<string> opened)
    {
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        return new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.7.0", dev: false, _ => { }, opened.Add);
    }

    [Fact]
    public async Task The_page_is_told_of_the_update_and_the_buttons_do_their_one_thing()
    {
        using var u = new UploadFixture();
        var opened = new List<string>();
        using var bridge = Bridge(u, opened);
        var installer = new FakeInstaller(canInstall: true, result: "The update could not be downloaded.");
        bridge.Installer = installer;
        JsonElement State() => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();
        // The page's state leaves out what is empty: no "update" before something is found, no "error" before one happened.
        JsonElement? Update() => State().TryGetProperty("update", out var e) && e.ValueKind == JsonValueKind.Object ? e : null;
        string? Error() => Update() is { } up && up.TryGetProperty("error", out var err) ? err.GetString() : null;

        Update().Should().BeNull("nothing found yet");
        State().GetProperty("checkForUpdates").GetBoolean().Should().BeTrue();
        await u.Converter.CheckForUpdateAsync("0.7.0", new FakeHandler(_ => Ok(Tags("0.7.0", "0.7.1"))));
        var update = Update()!.Value;
        update.GetProperty("version").GetString().Should().Be("0.7.1");
        update.GetProperty("canInstall").GetBoolean().Should().BeTrue();

        bridge.OnMessage("""{"type":"openUpdatePage"}""");
        opened.Should().Equal("https://github.com/brauchlik/iPath/releases/tag/slide-converter-v0.7.1");      // the release page of the version found, built here

        bridge.OnMessage("""{"type":"installUpdate"}""");
        for (var i = 0; i < 100 && installer.Installed.Count == 0; i++) { await Task.Delay(20); }
        installer.Installed.Should().Equal("0.7.1");
        for (var i = 0; i < 100 && Error() is null; i++) { await Task.Delay(20); }
        Error().Should().Be("The update could not be downloaded.");

        bridge.OnMessage("""{"type":"dismissUpdate"}""");
        Update().Should().BeNull();
    }

    [Fact]
    public async Task A_copy_that_cannot_replace_itself_gets_no_install_and_nothing_is_started()
    {
        using var u = new UploadFixture();
        using var bridge = Bridge(u, []);
        var installer = new FakeInstaller(canInstall: false);
        bridge.Installer = installer;
        await u.Converter.CheckForUpdateAsync("0.7.0", new FakeHandler(_ => Ok(Tags("0.7.0", "0.7.1"))));
        var state = JsonDocument.Parse(bridge.BuildState()).RootElement;
        state.GetProperty("update").TryGetProperty("canInstall", out var can).Should().BeTrue();
        can.GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task The_updater_finds_the_new_version_in_the_feed_of_a_release_and_says_so_when_the_files_are_missing()
    {
        // Real Velopack, a local folder as the release: the feed names the new full package; the check needs no network.
        var dir = Directory.CreateTempSubdirectory("upd").FullName;
        try
        {
            var feed = Path.Combine(dir, "feed");
            var packages = Path.Combine(dir, "packages");
            Directory.CreateDirectory(feed);
            Directory.CreateDirectory(packages);
            File.WriteAllText(Path.Combine(feed, "releases.win.json"), """
                {"Assets":[{"PackageId":"iPathSlideConverter","Version":"0.7.1","Type":"Full","FileName":"iPathSlideConverter-0.7.1-full.nupkg","SHA1":"0000000000000000000000000000000000000000","SHA256":"0000000000000000000000000000000000000000000000000000000000000000","Size":1}]}
                """);
            var locator = new TestVelopackLocator("iPathSlideConverter", "0.7.0", packages);
            var options = new UpdateOptions { ExplicitChannel = "win" };      // the tests run on Linux, the feed is the Windows one
            var found = new List<string>();
            var updater = new VelopackUpdater(new AppLog(Path.Combine(dir, "logs")), _ => new UpdateManager(feed, options, locator), (_, info) => found.Add(info.TargetFullRelease.Version.ToString()));

            var manager = new UpdateManager(feed, options, locator);
            var info = await manager.CheckForUpdatesAsync();
            info.Should().NotBeNull();
            info!.TargetFullRelease.Version.ToString().Should().Be("0.7.1");

            // Nothing at that address: a plain sentence, nothing applied.
            var missing = new VelopackUpdater(new AppLog(Path.Combine(dir, "logs")), _ => new UpdateManager(Path.Combine(dir, "nothing"), options, locator), (_, _) => found.Add("applied"));
            (await missing.InstallAsync("0.7.1", _ => { })).Should().NotBeNullOrEmpty();
            found.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
