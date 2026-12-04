using iPath.Domain.Groups;

namespace iPath.Domain.Tests.Groups;

public sealed class GroupSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static Group NewGroup() => Group.Create(Guid.NewGuid(), Guid.NewGuid(), "Settings group", GroupMembershipMode.Own, null, Now).Value;

    [Theory(Timeout = 60_000)]
    [InlineData(3, 2, BlindOpinionsMode.Default)]
    [InlineData(2, 2, BlindOpinionsMode.Default)]
    [InlineData(4, 2, BlindOpinionsMode.Optional)]
    [InlineData(2, 1, BlindOpinionsMode.Optional)]
    [InlineData(3, 1, BlindOpinionsMode.Optional)]
    [InlineData(3, 0, BlindOpinionsMode.Never)]
    [InlineData(0, 0, BlindOpinionsMode.Never)]
    public void ModeFromLegacyFlags_FlaggedOfTotal_FollowsTheMajorityRule(int total, int flagged, BlindOpinionsMode expected)
    {
        Group.ModeFromLegacyFlags(flagged, total).Should().Be(expected);
    }

    [Fact(Timeout = 60_000)]
    public void NewGroup_BlindOpinions_IsOptional()
    {
        NewGroup().BlindOpinions.Should().Be(BlindOpinionsMode.Optional);
    }

    [Fact(Timeout = 60_000)]
    public void SetBlindOpinions_Changed_RaisesAnEventWithOldAndNew()
    {
        var group = NewGroup();
        group.ClearDomainEvents();

        group.SetBlindOpinions(BlindOpinionsMode.Default, Now);

        group.DomainEvents.Should().ContainSingle().Which.Should().Be(new GroupBlindOpinionsChanged(group.Id, BlindOpinionsMode.Optional, BlindOpinionsMode.Default, Now));
    }

    [Fact(Timeout = 60_000)]
    public void SetBlindOpinions_Same_RaisesNothing()
    {
        var group = NewGroup();
        group.ClearDomainEvents();

        group.SetBlindOpinions(BlindOpinionsMode.Optional, Now);

        group.DomainEvents.Should().BeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void SetBlindOpinions_UnknownValue_ReturnsUnknownBlindMode()
    {
        NewGroup().SetBlindOpinions((BlindOpinionsMode)99, Now).Error.Should().Be(GroupErrors.UnknownBlindMode);
    }

    [Fact(Timeout = 60_000)]
    public void SetDescription_TooLong_ReturnsDescriptionLength()
    {
        NewGroup().SetDescription(new string('x', Group.DescriptionMaxLength + 1), Now).Error.Should().Be(GroupErrors.DescriptionLength);
    }

    [Fact(Timeout = 60_000)]
    public void SetDescription_Blank_ClearsIt()
    {
        var group = NewGroup();
        group.SetDescription("Something.", Now);

        group.SetDescription("  ", Now);

        group.Description.Should().BeNull();
    }
}
