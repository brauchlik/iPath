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
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, true, [], [], false).Should().BeTrue();
        GroupSubscription.IsDefault(NotificationSources.NewCase, true, [], [], false).Should().BeFalse();
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, false, [], [], false).Should().BeFalse();
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, true, ["C34"], [], false).Should().BeFalse();
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, true, [], [], true).Should().BeFalse();
    }

    // NOTIF3 (review S2): the one function for the effective e-mail setting: an own choice beats the profile default either way; no own choice (no row, a bell-only
    // row, a row from before NOTIF3) follows the profile.
    [Theory(Timeout = 60_000)]
    [InlineData(null, false, false, true)]
    [InlineData(null, true, true, true)]
    [InlineData(1 | 4, false, false, true)]
    [InlineData(1 | 4, true, true, true)]
    [InlineData(16, true, false, false)]
    [InlineData(16 | 8, false, true, false)]
    public void EffectiveNewCaseMail_OwnChoiceBeatsTheProfile_OtherwiseFollowsIt(int? row, bool profileOn, bool expectedOn, bool expectedFollows)
    {
        var result = GroupSubscription.EffectiveNewCaseMail(row is null ? null : (NotificationSources)row, profileOn);

        result.Should().Be((expectedOn, expectedFollows));
    }

    // NOTIF3: e-mail is opt-in, so no mail bit is part of the default sources; an own mail choice (even "off") is not the default and keeps a row.
    [Fact(Timeout = 60_000)]
    public void DefaultSources_HoldNoMailBit_AndAnOwnMailChoiceIsNotTheDefault()
    {
        (GroupSubscription.DefaultSources & (NotificationSources.NewCaseMail | NotificationSources.NewCaseMailOwn)).Should().Be(NotificationSources.None);
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources | NotificationSources.NewCaseMailOwn, true, [], [], false).Should().BeFalse();
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources | NotificationSources.NewCaseMailOwn | NotificationSources.NewCaseMail, true, [], [], false).Should().BeFalse();
    }
}

// NOTIF2: the case-type filter is the same kind of list, and the group row stores it in the one list it already has.
public sealed class CaseTypeFilterTests
{
    [Theory(Timeout = 60_000)]
    [InlineData("biopsy", "biopsy", true)]
    [InlineData("Biopsy", "biopsy", true)]
    [InlineData("biopsy", " BIOPSY ", true)]
    [InlineData("biopsy", "cytology", false)]
    [InlineData("biopsy", null, false)]
    [InlineData("biopsy", "", false)]
    public void Passes_AFilterNeedsACaseTypeThatIsOneOfItsEntries(string entry, string? caseType, bool expected) =>
        CaseTypeFilter.Passes([entry], caseType).Should().Be(expected);

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("biopsy")]
    public void Passes_NoFilter_EverythingPasses(string? caseType) => CaseTypeFilter.Passes([], caseType).Should().BeTrue();

    [Fact(Timeout = 60_000)]
    public void Clean_TrimsDropsBlanksAndDuplicatesInAnyCase_KeepsTheOrder()
    {
        CaseTypeFilter.Clean(["  biopsy ", "", null, "Biopsy", "cytology"]).Value.Should().Equal("biopsy", "cytology");
        CaseTypeFilter.Clean(null).Value.Should().BeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void Clean_TooLongControlCharactersAndTooMany_AreRefused()
    {
        CaseTypeFilter.Clean([new string('x', 51)]).Error.Should().Be(NotificationFilterErrors.CaseTypesInvalid);
        CaseTypeFilter.Clean(["a\nb"]).Error.Should().Be(NotificationFilterErrors.CaseTypesInvalid);
        CaseTypeFilter.Clean(Enumerable.Range(0, CaseTypeFilter.MaxCodes + 1).Select(i => $"type{i}")).Error.Should().Be(NotificationFilterErrors.TooManyCaseTypes);
        CaseTypeFilter.Clean(Enumerable.Range(0, CaseTypeFilter.MaxCodes).Select(i => $"type{i}")).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Subscription_StoresBothFiltersInOneList_AndReadsThemApart()
    {
        var row = GroupSubscription.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        row.Apply(NotificationSources.NewCase, false, ["C34", "C92.1"], ["biopsy"], false, DateTimeOffset.UnixEpoch);

        row.BodySiteCodes.Should().Equal("C34", "C92.1");
        row.CaseTypeCodes.Should().Equal("biopsy");
        row.FilterCodes.Should().HaveCount(3);
        GroupSubscription.IsDefault(GroupSubscription.DefaultSources, true, [], ["biopsy"], false).Should().BeFalse();
    }
}
