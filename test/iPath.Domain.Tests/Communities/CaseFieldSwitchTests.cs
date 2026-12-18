using System.Text.Json;
using iPath.Domain.Communities;

namespace iPath.Domain.Tests.Communities;

// CFIELD1: "show case type" and "show subtitle" of a community read as on when the property is absent (every row stored before), off only when set off.
public sealed class CaseFieldSwitchTests
{
    private static Community NewCommunity() =>
        Community.Create(Guid.NewGuid(), new CommunityValues("Sample community", null, "sample-community", null, false), DateTimeOffset.UnixEpoch).Value;

    [Fact(Timeout = 60_000)]
    public void NewCommunity_ShowsBoth()
    {
        var community = NewCommunity();
        community.ShowCaseType.Should().BeTrue();
        community.ShowSubtitle.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void AbsentProperties_ReadAsNull_WhichMeansOn()
    {
        var stored = JsonSerializer.Deserialize<CommunitySettingsData>("""{"AcceptsRegistrations":true}""")!;
        stored.ShowCaseType.Should().BeNull();
        stored.ShowSubtitle.Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void SwitchOff_ThenOn_RaisesAnEditEachTime_AndAnUnchangedValueNothing()
    {
        var community = NewCommunity();
        var version = community.Version;
        community.SetShowCaseType(true, DateTimeOffset.UnixEpoch);
        community.SetShowSubtitle(true, DateTimeOffset.UnixEpoch);
        community.Version.Should().Be(version, "on to on is no change");

        community.SetShowCaseType(false, DateTimeOffset.UnixEpoch);
        community.SetShowSubtitle(false, DateTimeOffset.UnixEpoch);
        community.ShowCaseType.Should().BeFalse();
        community.ShowSubtitle.Should().BeFalse();
        community.Version.Should().Be(version + 2);

        community.SetShowCaseType(true, DateTimeOffset.UnixEpoch);
        community.ShowCaseType.Should().BeTrue();
        community.ShowSubtitle.Should().BeFalse("the two switches are independent");
    }
}
