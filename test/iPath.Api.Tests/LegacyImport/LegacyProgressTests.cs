using iPath.Api.Tests.Infrastructure;
using iPath.Infrastructure.LegacyImport;

namespace iPath.Api.Tests.LegacyImport;

public class LegacyProgressTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public void GroupCounter_ManyGroups_EmitsEveryTenthAndTheLastWithTheTotal()
    {
        var lines = new List<string>();
        var counter = new LegacyProgress.GroupCounter(23, "read", lines.Add);

        for (var i = 0; i < 23; i++)
        {
            counter.Done();
        }

        lines.Should().Equal("10 of 23 groups read", "20 of 23 groups read", "23 of 23 groups read");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void GroupCounter_WithoutSink_DoesNotThrow()
    {
        var counter = new LegacyProgress.GroupCounter(3, "read", null);

        var act = () =>
        {
            counter.Done();
            counter.Done();
            counter.Done();
        };

        act.Should().NotThrow();
    }

    private static (LegacyProgress.CaseCounter Counter, List<string> Lines, FakeClock Clock) Counter(long total = 100_000)
    {
        var lines = new List<string>();
        var clock = new FakeClock();
        var counter = new LegacyProgress.CaseCounter(lines.Add, clock);
        counter.Begin(total);
        counter.Group(1);
        return (counter, lines, clock);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseCounter_ThousandCasesBeforeTheInterval_PrintsOnTheCaseBoundary()
    {
        var (counter, lines, _) = Counter();

        counter.Report("cases", 999);
        lines.Should().BeEmpty();
        counter.Report("cases", 1000);

        lines.Should().Equal("Cases 1% (group 1, cases)");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseCounter_IntervalBeforeThousandCases_PrintsOnTheTimeBoundaryWithOneDecimalBelowOnePercent()
    {
        var (counter, lines, clock) = Counter(10_000);

        counter.Report("images", 50);
        clock.Elapsed += LegacyProgress.CaseCounter.Interval - TimeSpan.FromMilliseconds(1);
        counter.Report("images", 51);
        lines.Should().BeEmpty();
        clock.Elapsed += TimeSpan.FromMilliseconds(1);
        counter.Report("images", 52);

        lines.Should().Equal("Cases 0.5% (group 1, images)");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(675, "Cases 0.6% (group 1, cases)")]
    [InlineData(35_000, "Cases 35% (group 1, cases)")]
    [InlineData(98_000, "Cases 99% (group 1, cases)")]
    [InlineData(98_563, "Cases 99% (group 1, cases)")]
    public void CaseCounter_Percentage_WholeAboveOnePercentNoCountsAndNeverHundredBeforeFinish(int finished, string expected)
    {
        var (counter, lines, clock) = Counter(98_563);

        clock.Elapsed += TimeSpan.FromMinutes(1);
        counter.Report("cases", finished);

        lines.Should().Equal(expected);
        lines[0].Should().NotContain(" of ").And.NotMatchRegex(@"\d[,.]\d{3}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseCounter_NoTotalYet_PrintsNothingUntilTheTotalIsKnown()
    {
        var lines = new List<string>();
        var clock = new FakeClock();
        var counter = new LegacyProgress.CaseCounter(lines.Add, clock);
        counter.Group(1);

        clock.Elapsed += TimeSpan.FromMinutes(1);
        counter.Report("cases", 5000);
        lines.Should().BeEmpty();
        counter.Begin(10_000);
        counter.Report("cases", 5000);

        lines.Should().Equal("Cases 50% (group 1, cases)");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseCounter_SameTextAgain_IsNotPrintedTwice()
    {
        var (counter, lines, clock) = Counter();

        clock.Elapsed += TimeSpan.FromMinutes(1);
        counter.Report("cases", 5000);
        clock.Elapsed += TimeSpan.FromMinutes(1);
        counter.Report("cases", 5100);
        counter.Group(2);
        clock.Elapsed += TimeSpan.FromMinutes(1);
        counter.Report("comments", 5200);

        lines.Should().Equal("Cases 5% (group 1, cases)", "Cases 5% (group 2, comments)");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseCounter_HalfWayLowerAndTooHighValues_ShowFiftyNeverGoDownAndClampBelowHundred()
    {
        var (counter, lines, clock) = Counter(2_000);

        clock.Elapsed += TimeSpan.FromMinutes(1);
        counter.Report("cases", 1_000);
        clock.Elapsed += TimeSpan.FromMinutes(1);
        counter.Report("cases", 400);
        clock.Elapsed += TimeSpan.FromMinutes(1);
        counter.Report("cases", 5_000);

        lines.Should().Equal("Cases 50% (group 1, cases)", "Cases 99% (group 1, cases)");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseCounter_FinishWithTotalZero_PrintsNothing()
    {
        var lines = new List<string>();
        var counter = new LegacyProgress.CaseCounter(lines.Add, new FakeClock());
        counter.Begin(0);

        counter.Group(1);
        counter.Report("cases", 10);
        counter.Finish();

        lines.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseCounter_Finish_PrintsHundredPercentOnce_AndWithoutSinkDoesNotThrow()
    {
        var (counter, lines, _) = Counter(10);

        counter.Report("cases", 10);
        counter.Finish();
        counter.Finish();
        var silent = new LegacyProgress.CaseCounter(null, new FakeClock());
        silent.Begin(5);
        var act = () =>
        {
            silent.Group(1);
            silent.Report("cases", 5);
            silent.Finish();
        };

        lines.Should().Equal("Cases 100%");
        act.Should().NotThrow();
    }
}

public sealed class FakeClock : LegacyProgress.IClock
{
    public TimeSpan Elapsed { get; set; }
}

public sealed class TickingClock : LegacyProgress.IClock
{
    private TimeSpan _now;

    public TimeSpan Elapsed => _now += TimeSpan.FromSeconds(31);
}
