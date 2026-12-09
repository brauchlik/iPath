namespace SlideConverter.Tests;

/// <summary>CHUNK1: a web server in front of iPath may refuse a piece (413) that iPath's own piece size allows; the converter then starts a new session with half the piece size.</summary>
public class PieceSizeTests
{
    private const int MiB = 1024 * 1024;

    private static UploadFixture Fixture(Action<StubIPath> configure) => new(configure, minChunkBytes: MiB);

    private static IReadOnlyList<string> Log(UploadFixture u) => new AppLog(u.F.Paths.Logs).Tail(200);

    [Fact]
    public async Task A_server_that_refuses_pieces_above_3_MiB_ends_with_2_MiB_pieces_and_the_log_shows_two_steps()
    {
        using var u = Fixture(s => { s.ChunkSize = 8 * MiB; s.MaxPieceBytes = 3 * MiB; });
        (await u.Connect()).Ok.Should().BeTrue();
        u.Send(u.File("a.tif", 9 * MiB));
        await u.Idle();

        u.ShouldBeDone();
        u.Stub.Hints.Should().Equal(null, 4L * MiB, 2L * MiB);
        u.Stub.Creates.Should().Be(3);
        u.Stub.Aborts.Should().Be(2, "the two sessions that were refused are told to go");
        Log(u).Where(l => l.Contains("piece size lowered")).Select(l => l[(l.IndexOf("info ", StringComparison.Ordinal) + 5)..])
            .Should().Equal("piece size lowered to 4 MiB after 413", "piece size lowered to 2 MiB after 413");
        u.Uploads.Snapshot().Single().FileId.Should().NotBeNull("the server joined the pieces and its own check of the whole file's hash passed (byte for byte)");

        // Every line of this run's log, the new sentence included, is one the report keeps (the allow-list of the report).
        foreach (var line in Log(u))
        {
            DiagnosticReport.ScrubLine(line, "nobody-here").Should().Be(line.Trim(), "a log line of the program itself must be allowed: " + line);
        }

        // The next file to the same server starts at the size that worked, in one session.
        var second = u.File("b.tif", 5 * MiB);
        u.Send(second);
        await u.Idle();
        u.Uploads.Snapshot().Should().OnlyContain(i => i.State == SendState.Done);
        u.Stub.Hints[^1].Should().Be(2L * MiB);
        u.Stub.Creates.Should().Be(4);
    }

    [Fact]
    public async Task An_older_server_that_ignores_the_hint_makes_the_converter_stop_at_the_first_repeat_with_the_plain_message()
    {
        using var u = Fixture(s => { s.ChunkSize = 8 * MiB; s.MaxPieceBytes = 3 * MiB; s.IgnoreHint = true; });
        (await u.Connect()).Ok.Should().BeTrue();
        u.Send(u.File("a.tif", 9 * MiB));
        await u.Idle();

        var item = u.Uploads.Snapshot().Single();
        item.State.Should().Be(SendState.NotSent);
        item.Error.Should().Be(UploadError.OverServerLimit);
        u.Stub.Creates.Should().Be(2, "one new session with the hint; the same piece size comes back, so no third");
        Log(u).Count(l => l.Contains("piece size lowered")).Should().Be(1);
    }

    [Fact]
    public async Task At_1_MiB_still_refused_the_plain_message_is_shown_after_four_sessions()
    {
        using var u = Fixture(s => { s.ChunkSize = 8 * MiB; s.MaxPieceBytes = MiB / 2; });
        (await u.Connect()).Ok.Should().BeTrue();
        u.Send(u.File("a.tif", 9 * MiB));
        await u.Idle();

        var item = u.Uploads.Snapshot().Single();
        item.State.Should().Be(SendState.NotSent);
        item.Error.Should().Be(UploadError.OverServerLimit);
        u.Stub.Hints.Should().Equal(null, 4L * MiB, 2L * MiB, 1L * MiB);
        u.Stub.Creates.Should().Be(4, "never more than four sessions for one attempt");
    }

    [Fact]
    public async Task Without_a_refusal_no_hint_is_sent_and_the_request_is_what_it_was()
    {
        using var u = new UploadFixture();
        (await u.Connect()).Ok.Should().BeTrue();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.ShouldBeDone();
        u.Stub.Hints.Should().OnlyContain(h => h == null);
        Log(u).Should().NotContain(l => l.Contains("piece size lowered"));
    }

    [Fact]
    public async Task A_413_with_an_answer_of_iPath_itself_is_not_a_piece_size_problem()
    {
        // iPath answers 413 with its own code when the file is over its limit: that is not a proxy refusing a piece.
        using var u = new UploadFixture(s => s.FailCompleteWith = (413, "Image.TooLarge"));
        (await u.Connect()).Ok.Should().BeTrue();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.Uploads.Snapshot().Single().Error.Should().Be(UploadError.OverFileLimit);
        u.Stub.Hints.Should().OnlyContain(h => h == null);
        u.Stub.Creates.Should().Be(1);
    }

    [Fact]
    public async Task A_refusal_of_something_else_is_not_a_piece_size_problem()
    {
        using var u = new UploadFixture(s => s.FailCreateWith = "Image.TooLarge");
        (await u.Connect()).Ok.Should().BeTrue();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.Uploads.Snapshot().Single().Error.Should().Be(UploadError.OverFileLimit);
        u.Stub.Hints.Should().BeEmpty();
    }
}
