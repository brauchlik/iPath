using iPath.Domain.Notifications;

namespace iPath.Domain.Tests.Notifications;

// NOTIF1 rules S3 (the match) and S4 (the codes): plain logic, no host.
public sealed class BodySiteFilterTests
{
    [Theory(Timeout = 60_000)]
    [InlineData("C34", "C34", true)]
    [InlineData("C34", "C34.1", true)]
    [InlineData("C34", "c34.1", true)]
    [InlineData("C34", "C92.1.100", false)]
    [InlineData("C92", "C92.1.100", true)]
    [InlineData("C92.1", "C92.1.100", true)]
    [InlineData("C34.1", "C34", false)]
    [InlineData("C34.1", "C34.2", false)]
    [InlineData("C34", "C18.1", false)]
    [InlineData("C34", null, false)]
    [InlineData("C34", "", false)]
    [InlineData("C34", "not a code", false)]
    public void Passes_ASetFilter_TakesTheCodeAndWhatLiesBelowIt(string filter, string? site, bool expected) =>
        BodySiteFilter.Passes([filter], site).Should().Be(expected);

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("C34.1")]
    [InlineData("")]
    public void Passes_NoFilter_EverythingPasses_ABodySiteOrNot(string? site) =>
        BodySiteFilter.Passes([], site).Should().BeTrue();

    [Fact(Timeout = 60_000)]
    public void Clean_UpperCasesDropsBlanksAndDuplicates_KeepsTheOrder()
    {
        var cleaned = BodySiteFilter.Clean([" c34.1", "C18", null, "", "C34.1"]);

        cleaned.IsSuccess.Should().BeTrue();
        cleaned.Value.Should().Equal("C34.1", "C18");
    }

    [Fact(Timeout = 60_000)]
    public void Clean_NotATopographyCode_IsFilterInvalid() =>
        BodySiteFilter.Clean(["C34", "D12"]).Error.Code.Should().Be("Notification.FilterInvalid");

    [Theory(Timeout = 60_000)]
    [InlineData(50, true)]
    [InlineData(51, false)]
    public void Clean_AtMostFiftyCodes(int count, bool accepted)
    {
        var codes = Enumerable.Range(10, count).Select(i => $"C{i:00}").ToList();

        var cleaned = BodySiteFilter.Clean(codes);

        cleaned.IsSuccess.Should().Be(accepted);
        if (!accepted)
        {
            cleaned.Error.Code.Should().Be("Notification.TooManyCodes");
        }
    }

    [Fact(Timeout = 60_000)]
    public void Clean_FiftyOneCodesThatCollapseToFifty_AreAccepted()
    {
        var codes = Enumerable.Range(10, 50).Select(i => $"C{i:00}").Append("c10").ToList();

        BodySiteFilter.Clean(codes).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void IsDefault_OnlyTheDefaultSourcesWithTheProfileFilterAndNoSummary()
    {
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, true, [], false).Should().BeTrue();
        GroupSubscription.IsDefault(NotificationSources.NewCase, true, [], false).Should().BeFalse();
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, false, [], false).Should().BeFalse();
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, true, ["C34"], false).Should().BeFalse();
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, true, [], true).Should().BeFalse();
    }
}
