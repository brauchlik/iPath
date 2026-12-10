using System.Text.Json;
using SlideConverter.App;

namespace SlideConverter.Tests;

public class BrowserLinkTests
{
    private const string Ticket = "ipu_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string Good = "https://iPath.example.org/upload#" + Ticket;

    private static string Wrap(string inner) => "ipath-wsi://open?link=" + Uri.EscapeDataString(inner);

    [Fact]
    public void A_link_as_the_case_page_writes_it_gives_back_exactly_the_upload_link()
    {
        var r = BrowserLinkParser.Parse(Wrap(Good));
        r.Ok.Should().BeTrue();
        r.UploadLink.Should().Be(Good, "percent-encoding as encodeURIComponent writes it round-trips");
        Wrap(Good).Should().NotContain("#", "the ticket is inside the encoded value, so a browser sends nothing after a #");
    }

    [Theory]
    [InlineData("IPATH-WSI://open?link=")]      // the scheme in any case
    [InlineData("ipath-wsi://OPEN?link=")]
    [InlineData("ipath-wsi://open/?link=")]     // a slash a browser may add
    public void Scheme_case_and_a_trailing_slash_are_fine(string prefix)
    {
        BrowserLinkParser.Parse(prefix + Uri.EscapeDataString(Good)).UploadLink.Should().Be(Good);
    }

    [Theory]
    [InlineData("https://example.org/")]
    [InlineData("ipath-wsi:open?link=x")]
    [InlineData("ipath-wsi://close?link=%68ttps")]
    [InlineData("ipath-wsi://open")]
    [InlineData("ipath-wsi://open?")]
    [InlineData("ipath-wsi://open?other=1")]
    [InlineData("ipath-wsi://open?link=")]
    [InlineData("ipath-wsi://open?link=a&link=b")]
    [InlineData("ipath-wsi://open?link=a&x=1")]
    [InlineData("ipath-wsi://open?link=%G1")]
    [InlineData("ipath-wsi://open?link=%4")]
    [InlineData("ipath-wsi://open?link=ab%")]
    [InlineData("ipath-wsi://open?link=a+b")]
    [InlineData("ipath-wsi://open?link=a b")]
    [InlineData("ipath-wsi://open?link=a#b")]
    [InlineData("ipath-wsi://open?link=%00")]
    [InlineData("ipath-wsi://open?link=%C3%A9")]
    [InlineData("ipath-wsi://open?link=%20")]
    public void Anything_but_the_fixed_shape_is_refused(string text)
    {
        var r = BrowserLinkParser.Parse(text);
        r.Ok.Should().BeFalse();
        r.UploadLink.Should().BeNull();
    }

    [Fact]
    public void An_inner_link_that_is_not_an_upload_link_is_refused_with_the_same_reading_as_a_pasted_link()
    {
        foreach (var inner in new[]
        {
            "http://iPath.example.org/upload#" + Ticket,          // plain http, not the own computer
            "https://iPath.example.org/other#" + Ticket,
            "https://iPath.example.org/upload",
            "https://iPath.example.org/upload?x=1#" + Ticket,
            "https://iPath.example.org/upload#ipu_short",
            "https://user@iPath.example.org/upload#" + Ticket,
            "file:///etc/passwd",
            "javascript:alert(1)",
        })
        {
            var r = BrowserLinkParser.Parse(Wrap(inner));
            r.Problem.Should().Be(BrowserLinkProblem.BadUploadLink, inner);
            r.Sentence.Should().NotContain(Ticket).And.NotContain("iPath.example.org");
            r.ToString().Should().NotContain(Ticket);
        }
    }

    [Fact]
    public void Plain_http_is_accepted_for_the_own_computer_only_when_that_is_allowed()
    {
        var local = "http://127.0.0.1:5000/upload#" + Ticket;
        BrowserLinkParser.Parse(Wrap(local)).Ok.Should().BeFalse();
        BrowserLinkParser.Parse(Wrap(local), allowLoopbackHttp: true).UploadLink.Should().Be(local);
        BrowserLinkParser.Parse(Wrap("http://iPath.example.org/upload#" + Ticket), allowLoopbackHttp: true).Ok.Should().BeFalse();
    }

    [Fact]
    public void A_text_that_is_too_long_is_refused_and_a_text_that_is_not_ours_is_not_looked_at()
    {
        BrowserLinkParser.Parse("ipath-wsi://open?link=" + new string('a', 2000)).Problem.Should().Be(BrowserLinkProblem.BadShape);
        BrowserLinkParser.Parse("--dev-http").Problem.Should().Be(BrowserLinkProblem.NotOurs);
        BrowserLinkParser.LooksLikeOne("--dev-http").Should().BeFalse();
        BrowserLinkParser.LooksLikeOne(null).Should().BeFalse();
    }

    // ---------------------------------------------------------------- the registration

    private sealed class FakeStore : IProtocolStore
    {
        public string? Command { get; set; }
        public bool Fail { get; set; }
        public string? ReadCommand() => Command;
        public void Write(string command) { if (Fail) { throw new UnauthorizedAccessException(); } Command = command; }
        public void Remove() { if (Fail) { throw new UnauthorizedAccessException(); } Command = null; }
    }

    [Fact]
    public void The_registration_is_written_when_missing_or_pointing_elsewhere_and_removed_only_when_it_is_ours()
    {
        var store = new FakeStore();
        var log = new List<string>();
        var reg = new ProtocolRegistration(store, log.Add);
        var exe = @"C:\Programs\iPathSlideConverter\current\SlideConverter.exe";

        reg.Ensure(exe).Should().Be(RegistrationChange.Registered);
        store.Command.Should().Be($"\"{exe}\" \"%1\"");
        reg.Ensure(exe).Should().Be(RegistrationChange.None, "nothing to do when it is already right");

        reg.Ensure(@"D:\portable\SlideConverter.exe").Should().Be(RegistrationChange.Replaced);
        reg.RemoveIfOurs(exe).Should().Be(RegistrationChange.None, "the key now belongs to another copy");
        store.Command.Should().NotBeNull();
        reg.RemoveIfOurs(@"d:\PORTABLE\slideconverter.exe").Should().Be(RegistrationChange.Removed);
        store.Command.Should().BeNull();
        log.Should().Equal("url handler registered", "url handler registered", "url handler removed");
    }

    [Fact]
    public void Switching_the_links_off_removes_the_key_whoever_wrote_it()
    {
        var store = new FakeStore { Command = "\"D:\\deleted-portable\\SlideConverter.exe\" \"%1\"" };
        var log = new List<string>();
        var reg = new ProtocolRegistration(store, log.Add);
        reg.Remove().Should().Be(RegistrationChange.Removed, "a deleted portable copy leaves a key that nobody else would remove");
        store.Command.Should().BeNull();
        reg.Remove().Should().Be(RegistrationChange.None, "nothing to remove");
    }

    [Fact]
    public async Task The_notice_that_a_copy_registered_itself_comes_once_per_program_file()
    {
        using var u = new UploadFixture();
        u.Converter.NoticeRegistrationOnce(@"C:\a\SlideConverter.exe").Should().BeTrue();
        u.Converter.NoticeRegistrationOnce(@"c:\A\slideconverter.exe").Should().BeFalse();
        u.Converter.NoticeRegistrationOnce(@"D:\portable\SlideConverter.exe").Should().BeTrue();
        u.Converter.NoticeRegistrationOnce(@"C:\a\SlideConverter.exe").Should().BeFalse("alternating between copies does not tell again");
        Settings.Load(u.F.Paths.SettingsFile).RegistrationNoticed.Should().HaveCount(2);
        await Task.CompletedTask;
    }

    [Fact]
    public void A_registry_that_refuses_is_logged_and_never_throws()
    {
        var store = new FakeStore { Fail = true };
        var log = new List<string>();
        var reg = new ProtocolRegistration(store, log.Add);
        reg.Ensure("x.exe").Should().Be(RegistrationChange.None);
        store.Fail = false;
        reg.Ensure("x.exe");
        store.Fail = true;
        reg.RemoveIfOurs("x.exe").Should().Be(RegistrationChange.None);
        log.Should().Contain("url handler registration failed");
    }

    // ---------------------------------------------------------------- one program per user

    [Fact]
    public async Task A_second_start_hands_its_text_to_the_first_and_is_not_first()
    {
        var name = "test" + Guid.NewGuid().ToString("N")[..8];
        using var first = new SingleInstance(name);
        first.IsFirst.Should().BeTrue();
        var got = new System.Collections.Concurrent.BlockingCollection<string>();
        first.Listen();
        first.Handle(got.Add);

        using var second = new SingleInstance(name);
        second.IsFirst.Should().BeFalse();
        second.Send("ipath-wsi://open?link=x").Should().BeTrue();
        got.TryTake(out var text, TimeSpan.FromSeconds(5)).Should().BeTrue();
        text.Should().Be("ipath-wsi://open?link=x");

        second.Send("").Should().BeTrue();
        got.TryTake(out var empty, TimeSpan.FromSeconds(5)).Should().BeTrue();
        empty.Should().BeEmpty("a start without a link only brings the window forward");

        second.Send(new string('a', 10000)).Should().BeTrue();
        got.TryTake(out var big, TimeSpan.FromSeconds(5)).Should().BeTrue();
        big!.Length.Should().BeLessThanOrEqualTo(SingleInstance.MaxBytes);
        await Task.CompletedTask;
    }

    [Fact]
    public void A_link_that_arrives_before_the_program_is_ready_waits_and_is_handed_over_in_order()
    {
        var name = "test" + Guid.NewGuid().ToString("N")[..8];
        using var first = new SingleInstance(name);
        first.Listen();                                  // right at the start, before the slow start-up
        using var second = new SingleInstance(name);
        second.Send("one").Should().BeTrue();
        second.Send("two").Should().BeTrue();
        Thread.Sleep(300);

        var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
        first.Handle(got.Enqueue);
        second.Send("three").Should().BeTrue();
        for (var i = 0; i < 200 && got.Count < 3; i++) { Thread.Sleep(50); }
        got.Should().Equal("one", "two", "three");
    }

    // ---------------------------------------------------------------- the confirm step

    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
        public string? ChooseFolder(string title, string? startFolder) => null;
        public string? ChoosePackage() => null;
    }

    private static HostBridge Bridge(UploadFixture u, List<string> log)
    {
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        return new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { }) { Log = log.Add };
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }
        condition().Should().BeTrue();
    }

    private static JsonElement? Ask(HostBridge bridge)
    {
        var state = JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();
        return state.TryGetProperty("browserLink", out var b) && b.ValueKind == JsonValueKind.Object ? b : null;
    }

    private static void Send(HostBridge bridge, string type, int id) => bridge.OnMessage("{\"type\":\"" + type + "\",\"id\":" + id + "}");

    [Fact]
    public async Task A_link_to_a_new_server_asks_before_any_contact_then_waits_for_the_person_and_nothing_is_used_converted_or_sent()
    {
        using var u = new UploadFixture(s => { s.SelfCaseTitle = "Case of the day"; s.SelfGroupName = "Group A"; });
        var log = new List<string>();
        using var bridge = Bridge(u, log);

        bridge.OnLaunchArgument(Wrap(u.Stub.Link));
        var question = Ask(bridge)!.Value;
        question.GetProperty("stage").GetString().Should().Be("contact");
        question.GetProperty("host").GetString().Should().Be($"127.0.0.1:{u.Stub.Port}");
        question.TryGetProperty("title", out _).Should().BeFalse("the case has not been read yet");
        await Task.Delay(150);
        u.Stub.SelfCalls.Should().Be(0, "a new server is not contacted before the person agreed");
        var id = question.GetProperty("id").GetInt32();

        Send(bridge, "browserLinkContact", id);
        await Until(() => Ask(bridge)?.GetProperty("stage").GetString() == "confirm");
        u.Stub.SelfCalls.Should().Be(1);
        var link = Ask(bridge)!.Value;
        link.GetProperty("title").GetString().Should().Be("Case of the day");
        link.GetProperty("group").GetString().Should().Be("Group A");
        link.GetProperty("newServer").GetBoolean().Should().BeTrue();
        bridge.BuildState().Should().NotContain(StubIPath.Ticket, "the page never gets the ticket").And.NotContain("ipu_");
        u.Uploads.Targets().Should().BeEmpty("nothing is used before the person confirms");
        u.Uploads.ActiveKey.Should().BeNull();
        u.Converter.Snapshot().Should().BeEmpty();
        u.Stub.Creates.Should().Be(0);

        Send(bridge, "browserLinkUse", id + 1);          // an answer meant for another question
        await Task.Delay(100);
        u.Uploads.ActiveKey.Should().BeNull();
        Ask(bridge).Should().NotBeNull("still waiting");

        Send(bridge, "browserLinkUse", id);
        await Until(() => u.Uploads.ActiveKey is not null);
        u.Uploads.Targets().Should().ContainSingle();
        Ask(bridge).Should().BeNull();
        u.Converter.Snapshot().Should().BeEmpty("a link never selects files");
        log.Should().Contain("browser link received").And.Contain("browser link used");
        foreach (var line in log)
        {
            DiagnosticReport.ScrubLine("2026-12-10 10:00:00 info " + line, "someone").Should().NotBe(DiagnosticReport.LineRemoved, line);
        }
        File.ReadAllText(Directory.GetFiles(u.F.Paths.Logs).Single()).Should().NotContain("AAAAAAAA", "the ticket is never logged");
    }

    [Fact]
    public async Task A_server_already_in_the_list_is_read_at_once_and_a_second_link_is_refused_while_a_question_is_open()
    {
        using var u = new UploadFixture(s => s.SelfCaseTitle = "First case");
        using var other = new StubIPath { SelfCaseTitle = "Other case" };
        await u.Connect();
        var log = new List<string>();
        using var bridge = Bridge(u, log);
        JsonElement State() => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();
        string? Message() => State().TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object ? m.GetProperty("text").GetString() : null;

        bridge.OnLaunchArgument(Wrap(u.Stub.Link));      // the host is known: no first question
        await Until(() => Ask(bridge)?.GetProperty("stage").GetString() == "confirm");
        var id = Ask(bridge)!.Value.GetProperty("id").GetInt32();
        Ask(bridge)!.Value.GetProperty("newServer").GetBoolean().Should().BeFalse();

        bridge.OnLaunchArgument(Wrap(other.Link));       // another link while the question is open
        Message().Should().Contain("already waiting");
        log.Should().Contain("browser link refused reason=Busy");
        Ask(bridge)!.Value.GetProperty("id").GetInt32().Should().Be(id, "the question did not change under the person's hand");
        Ask(bridge)!.Value.GetProperty("title").GetString().Should().Be("First case");
        other.SelfCalls.Should().Be(0);

        Send(bridge, "browserLinkCancel", id - 1);       // a Cancel meant for another question
        Ask(bridge).Should().NotBeNull();
        Send(bridge, "browserLinkCancel", id);
        Ask(bridge).Should().BeNull();
        log.Should().Contain("browser link cancelled");

        bridge.OnLaunchArgument(Wrap(other.Link));       // free again: the new server gets its first question
        Ask(bridge)!.Value.GetProperty("stage").GetString().Should().Be("contact");
    }

    [Fact]
    public async Task Cancel_a_refused_link_and_a_switched_off_setting_do_nothing_and_say_why()
    {
        using var u = new UploadFixture();
        var log = new List<string>();
        using var bridge = Bridge(u, log);
        JsonElement State() => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();
        bool Waiting() => State().TryGetProperty("browserLink", out var b) && b.ValueKind == JsonValueKind.Object;
        string? Message() => State().TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object ? m.GetProperty("text").GetString() : null;

        bridge.OnLaunchArgument(Wrap(u.Stub.Link));
        await Until(Waiting);
        Send(bridge, "browserLinkCancel", Ask(bridge)!.Value.GetProperty("id").GetInt32());
        Waiting().Should().BeFalse();
        u.Uploads.Targets().Should().BeEmpty();
        u.Stub.SelfCalls.Should().Be(0);

        bridge.OnLaunchArgument("ipath-wsi://open?link=%00");
        Message().Should().Contain("not in the form");
        bridge.OnLaunchArgument(Wrap("http://iPath.example.org/upload#" + Ticket));
        Message().Should().Contain("valid iPath upload link");
        log.Should().Contain("browser link refused reason=BadShape").And.Contain("browser link refused reason=BadUploadLink");
        var requests = u.Stub.Creates;

        bridge.OnMessage("""{"type":"setOpenBrowserLinks","on":false}""");
        State().GetProperty("openBrowserLinks").GetBoolean().Should().BeFalse();
        bridge.OnLaunchArgument(Wrap(u.Stub.Link));
        await Task.Delay(100);
        Waiting().Should().BeFalse();
        Message().Should().Contain("switched off");
        log.Should().Contain("browser link switched off");
        u.Uploads.Targets().Should().BeEmpty();
        requests.Should().Be(u.Stub.Creates);
        Settings.Load(u.F.Paths.SettingsFile).OpenBrowserLinks.Should().BeFalse("kept between runs");
    }

    [Fact]
    public async Task With_a_case_already_active_the_confirm_step_names_it_and_the_old_case_is_not_replaced_before_the_answer()
    {
        using var u = new UploadFixture(s => s.SelfCaseTitle = "Old case");
        using var other = new StubIPath { SelfCaseTitle = "New case" };
        await u.Connect();
        var old = u.Uploads.ActiveKey;
        var log = new List<string>();
        using var bridge = Bridge(u, log);

        bridge.OnLaunchArgument(Wrap(other.Link));       // another server: the first question, then the case
        Send(bridge, "browserLinkContact", Ask(bridge)!.Value.GetProperty("id").GetInt32());
        await Until(() => Ask(bridge)?.GetProperty("stage").GetString() == "confirm");
        var link = Ask(bridge)!.Value;
        link.GetProperty("replaces").GetString().Should().Be("Old case");
        u.Uploads.ActiveKey.Should().Be(old, "not replaced silently");

        Send(bridge, "browserLinkUse", link.GetProperty("id").GetInt32());
        await Until(() => u.Uploads.ActiveKey != old);
        u.Uploads.Targets().Should().HaveCount(2);
    }
}
