using iPath.Domain.Groups;

namespace iPath.Domain.Tests.Groups;

public sealed class GroupTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("  ")]
    public void Create_NameMissing_ReturnsNameRequired(string? name)
    {
        var result = Group.Create(Guid.NewGuid(), Guid.NewGuid(), name, GroupMembershipMode.Own, null, Now);

        result.Error.Should().Be(GroupErrors.NameRequired);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(2)]
    [InlineData(101)]
    public void Create_NameLengthOutOfRange_ReturnsNameLength(int length)
    {
        var result = Group.Create(Guid.NewGuid(), Guid.NewGuid(), new string('a', length), GroupMembershipMode.Own, null, Now);

        result.Error.Should().Be(GroupErrors.NameLength);
    }

    [Fact(Timeout = 60_000)]
    public void Create_Valid_TrimsNameNormalizesAndRaisesCreated()
    {
        var communityId = Guid.NewGuid();

        var group = Group.Create(Guid.NewGuid(), communityId, "  Bone tumours ", GroupMembershipMode.Inherit, 42, Now).Value;

        group.Should().BeEquivalentTo(new
        {
            CommunityId = communityId,
            Name = "Bone tumours",
            NormalizedName = "BONE TUMOURS",
            MembershipMode = GroupMembershipMode.Inherit,
            LegacyId = 42,
        });
        group.DomainEvents.Should().ContainSingle().Which.Should().Be(
            new GroupCreated(group.Id, communityId, "Bone tumours", GroupMembershipMode.Inherit, Now));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("Own", GroupMembershipMode.Own)]
    [InlineData("inherit", GroupMembershipMode.Inherit)]
    [InlineData(" INHERIT ", GroupMembershipMode.Inherit)]
    public void ParseMode_Name_ReturnsMode(string text, GroupMembershipMode expected)
    {
        Group.ParseMode(text).Value.Should().Be(expected);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("InheritWithDelta")]
    public void ParseMode_NotAModeName_ReturnsUnknownMode(string? text)
    {
        Group.ParseMode(text).Error.Should().Be(GroupErrors.UnknownMode);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null, false, false)]
    [InlineData(null, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    public void FoldersAllowedWith_GroupOverrideOrCommunity_OverrideWins(bool? groupOverride, bool community, bool expected)
    {
        var group = Group.Create(Guid.NewGuid(), Guid.NewGuid(), "Panel", GroupMembershipMode.Own, null, DateTimeOffset.UnixEpoch).Value;
        group.SetFoldersAllowed(groupOverride);

        group.FoldersAllowedWith(community).Should().Be(expected);
    }
}
