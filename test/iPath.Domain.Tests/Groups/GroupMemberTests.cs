using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Domain.Tests.Groups;

public sealed class GroupMemberTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    private static GroupMember NewRow(GroupRole role = GroupRole.Member, bool consultant = false) =>
        GroupMember.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), role, consultant, role == GroupRole.Banned ? "Reason" : null, Now).Value;

    [Fact(Timeout = 60_000)]
    public void Create_Banned_NeedsAReason()
    {
        var result = GroupMember.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), GroupRole.Banned, false, "  ", Now);

        result.Error.Should().Be(GroupErrors.BanReasonRequired);
    }

    [Fact(Timeout = 60_000)]
    public void Create_ConsultantOnABannedRow_Refused()
    {
        var result = GroupMember.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), GroupRole.Banned, true, "Reason", Now);

        result.Error.Should().Be(GroupErrors.ConsultantOnBanned);
    }

    [Fact(Timeout = 60_000)]
    public void Change_ToBanned_ClearsConsultant_StoresTheCleanedReason_RaisesBanned()
    {
        var row = NewRow(GroupRole.Moderator, consultant: true);
        row.ClearDomainEvents();

        var result = row.Change(GroupRole.Banned, true, "Spam\u0007‮ here ", Now);

        result.IsSuccess.Should().BeTrue();
        row.Role.Should().Be(GroupRole.Banned);
        row.Consultant.Should().BeFalse();
        row.BanReason.Should().Be("Spam here");
        row.DomainEvents.Should().Contain(e => e is GroupMemberBanned)
            .And.Contain(e => e is GroupModeratorUnassigned)
            .And.Contain(e => e is GroupConsultantChanged);
    }

    [Fact(Timeout = 60_000)]
    public void Change_FromBanned_DropsTheReason_RaisesUnbanned()
    {
        var row = NewRow(GroupRole.Banned);
        row.ClearDomainEvents();

        row.Change(GroupRole.Member, false, null, Now);

        row.BanReason.Should().BeNull();
        row.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<GroupMemberUnbanned>();
    }

    [Fact(Timeout = 60_000)]
    public void Change_ConsultantOnAnAlreadyBannedRow_Refused()
    {
        var row = NewRow(GroupRole.Banned);

        row.Change(GroupRole.Banned, true, "Reason", Now).Error.Should().Be(GroupErrors.ConsultantOnBanned);
    }

    [Fact(Timeout = 60_000)]
    public void Change_ReasonLongerThanTheLimit_Refused()
    {
        var row = NewRow();

        row.Change(GroupRole.Banned, false, new string('x', GroupMember.BanReasonMaxLength + 1), Now).Error.Should().Be(GroupErrors.BanReasonLength);
        row.Role.Should().Be(GroupRole.Member, "a refused change changes nothing");
    }

    [Fact(Timeout = 60_000)]
    public void Change_NothingChanged_RaisesNothing()
    {
        var row = NewRow(GroupRole.Moderator);
        row.ClearDomainEvents();

        row.Change(GroupRole.Moderator, false, null, Now);

        row.DomainEvents.Should().BeEmpty();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(GroupRole.Member, GroupRole.Moderator, true)]
    [InlineData(GroupRole.Moderator, GroupRole.Member, true)]
    [InlineData(GroupRole.Banned, GroupRole.Member, false)]
    [InlineData(GroupRole.Member, GroupRole.Banned, false)]
    [InlineData(GroupRole.Member, GroupRole.Member, false)]
    public void Mirror_ChangesTheRoleOnlyForNonBannedRows_WithoutEvents_KeepingConsultant(GroupRole from, GroupRole to, bool changes)
    {
        var row = NewRow(from, consultant: from != GroupRole.Banned);
        row.ClearDomainEvents();

        row.Mirror(to).Should().Be(changes);

        row.Role.Should().Be(changes ? to : from);
        row.Consultant.Should().Be(from != GroupRole.Banned);
        row.DomainEvents.Should().BeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void Import_NeverMakesABannedRow()
    {
        var row = GroupMember.Import(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), GroupRole.Banned, Now);

        row.Role.Should().Be(GroupRole.Member);
        row.ImportedOn.Should().Be(Now);
    }
}

public sealed class CommunityMembershipBanTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact(Timeout = 60_000)]
    public void ChangeRole_ToBanned_NeedsAReason_AndLiftingDropsIt()
    {
        var row = CommunityMembership.Add(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), CommunityRole.Member, Now);

        row.ChangeRole(CommunityRole.Banned, " ", Now).Error.Should().Be(CommunityErrors.BanReasonRequired);
        row.Role.Should().Be(CommunityRole.Member);
        row.ChangeRole(CommunityRole.Banned, "Spam", Now).IsSuccess.Should().BeTrue();
        row.BanReason.Should().Be("Spam");
        row.DomainEvents.Should().Contain(e => e is MemberBanned);
        row.ChangeRole(CommunityRole.Member, null, Now).IsSuccess.Should().BeTrue();
        row.BanReason.Should().BeNull();
        row.DomainEvents.Should().Contain(e => e is MemberUnbanned);
    }
}
