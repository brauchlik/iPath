using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// One legacy database (persons, group members and content tables) and one host per provider; every test builds its own
// groups and users (ids from LegacyMySql.NextId). Member batches of two, so the Members phase runs several batches.
public abstract class LegacyStructureImportFixture(LegacyMySql legacy) : IAsyncLifetime
{
    public const string DefaultCommunityName = "Structure default";

    public int MappedGroup { get; } = LegacyMySql.NextId();

    public int MappedHome { get; } = LegacyMySql.NextId();

    public int ConfiguredGroup { get; } = LegacyMySql.NextId();

    public ApiFactory Factory { get; private set; } = null!;

    public LegacyContent Content { get; private set; } = null!;

    public string? SkipReason { get; private set; }

    public async ValueTask InitializeAsync()
    {
        if (legacy.SkipReason is not null)
        {
            SkipReason = legacy.SkipReason;
            return;
        }

        Content = await LegacyContent.CreateAsync(legacy, CancellationToken.None);
        Factory = Create(new Dictionary<string, string>
        {
            [$"ConnectionStrings:{LegacyImportSettings.ConnectionStringName}"] = Content.ConnectionString,
            ["LegacyImport:BatchSize:Members"] = "2",
            ["LegacyImport:DefaultCommunityName"] = DefaultCommunityName,
            [$"LegacyImport:HomeCommunityByGroup:{MappedGroup}"] = MappedHome.ToString(CultureInfo.InvariantCulture),
            ["LegacyImport:Structure:Groups:0"] = ConfiguredGroup.ToString(CultureInfo.InvariantCulture),
        });
        await Factory.InitializeAsync();
        SkipReason = Factory.SkipReason;
        if (SkipReason is null)
        {
            _ = Factory.Services;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings);
}

public sealed class SqliteLegacyStructureImportFixture(LegacyMySql legacy) : LegacyStructureImportFixture(legacy)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}

public sealed class PostgresLegacyStructureImportFixture(LegacyMySql legacy) : LegacyStructureImportFixture(legacy)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new PostgresApiFactory { ExtraSettings = settings };
}

// I1 items 2 to 6: the structure mode (users, then every selected group's Communities, Group and Members phases, then the
// community membership rebuild), through the host's own services.
public abstract class LegacyStructureImportTests
{
    private const string Blind = "<data><title>Blind</title><description></description><option_hidecomments>1</option_hidecomments></data>";

    private readonly LegacyStructureImportFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly LegacyContent _content;

    protected LegacyStructureImportTests(LegacyStructureImportFixture fixture)
    {
        Assert.SkipWhen(fixture.SkipReason is not null, fixture.SkipReason ?? string.Empty);
        _fixture = fixture;
        _factory = fixture.Factory;
        _content = fixture.Content;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SelectedGroups_GroupsMembersAndHomeCommunityMembershipsWithoutCases()
    {
        var (secondary, owner, moderator, member, other) = (LegacyMySql.NextId(), Row("owner"), Row("moderator"), Row("member"), Row("other"));
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, owner, moderator, member, other);
        await _content.AddCommunityAsync(_fixture.MappedHome, $"Mapped home {_fixture.MappedHome}", Ct);
        await _content.AddCommunityAsync(secondary, $"Secondary {secondary}", Ct);
        var mapped = _fixture.MappedGroup;
        var unlinked = LegacyMySql.NextId();
        await _content.AddGroupAsync(mapped, $"Mapped {mapped}", Ct, _fixture.MappedHome, secondary);
        await _content.AddGroupAsync(unlinked, $"Unlinked {unlinked}", Ct);
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose><![CDATA[First line\n   second line]]></purpose></info>' WHERE id = {mapped}", Ct);
        await _content.AddMemberAsync(mapped, owner.Id, 0, Ct);
        await _content.AddMemberAsync(mapped, moderator.Id, 4, Ct);
        await _content.AddMemberAsync(mapped, member.Id, 1, Ct);
        await _content.AddMemberAsync(unlinked, other.Id, 5, Ct);
        await CaseAsync(mapped, owner.Id, Blind);
        await CaseAsync(mapped, owner.Id);
        await CaseAsync(unlinked, other.Id, Blind);

        var report = await RunAsync(mapped, unlinked);

        report.Should().BeEquivalentTo(new { GroupsSelected = 2, GroupsFinished = 2, GroupsResumed = 0 });
        report.GroupsSkipped.Should().BeEmpty();
        var (home, second, @default) = (await CommunityIdAsync(_fixture.MappedHome), await CommunityIdAsync(secondary), await DefaultCommunityIdAsync());
        var mappedGroup = await GroupAsync(mapped);
        mappedGroup.Should().BeEquivalentTo(new { CommunityId = home, Description = "First line\nsecond line", BlindOpinions = BlindOpinionsMode.Optional });
        (await GroupAsync(unlinked)).Should().BeEquivalentTo(new { CommunityId = @default, Description = (string?)null, BlindOpinions = BlindOpinionsMode.Default });
        (await _factory.WithDbContextAsync(db => db.GroupCommunityLinks.Where(l => l.GroupId == mappedGroup.Id).Select(l => l.CommunityId).ToListAsync(Ct))).Should().Equal(second);

        var (ownerId, moderatorId, memberId, otherId) = (await UserIdAsync(owner), await UserIdAsync(moderator), await UserIdAsync(member), await UserIdAsync(other));
        (await MembersAsync(mapped)).Should().BeEquivalentTo([ownerId, moderatorId, memberId]);
        (await ModeratorsAsync(mapped)).Should().Equal(moderatorId);
        (await MembersAsync(unlinked)).Should().Equal(otherId);
        (await ModeratorsAsync(unlinked)).Should().Equal(otherId);
        (await CommunityMembersAsync(home)).Should().BeEquivalentTo([(ownerId, CommunityRole.Member), (moderatorId, CommunityRole.Member), (memberId, CommunityRole.Member)]);
        (await CommunityMembersAsync(second)).Should().BeEmpty("a secondary link adds no membership");
        (await CommunityMembersAsync(@default)).Should().Contain((otherId, CommunityRole.Member));
        report.Communities.Added.Should().Be(4);

        var runs = await _factory.WithDbContextAsync(db => db.LegacyImportRuns.AsNoTracking().Where(r => r.LegacyGroupId == mapped || r.LegacyGroupId == unlinked).ToListAsync(Ct));
        runs.Should().HaveCount(2).And.OnlyContain(r => r.Phase == LegacyImportPhase.Done && r.FinishedOn != null && r.StartedBy == Guid.Empty);
        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => c.GroupId == mappedGroup.Id, Ct))).Should().Be(0);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.OccurredOn >= _factory.Time.GetUtcNow()).ToListAsync(Ct));
        audit.Should().ContainSingle(e => e.ObjectType == DomainEventMappings.LegacyStructureImportObjectType && e.ObjectId == report.RunId.ToString());
        audit.Should().ContainSingle(e => e.ObjectType == DomainEventMappings.LegacyImportObjectType && e.ObjectId == report.Users.RunId.ToString());
        foreach (var run in runs)
        {
            audit.Should().ContainSingle(e => e.ObjectType == DomainEventMappings.LegacyGroupImportObjectType && e.ObjectId == run.Id.ToString());
        }

        audit.Should().NotContain(e => e.Payload != null && e.Payload.Contains(ownerId.ToString(), StringComparison.Ordinal), "no audit entry per membership row");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Twice_SecondRunChangesNothing()
    {
        var (group, owner) = await SmallGroupAsync();
        var moderator = Row("twicemod");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, moderator);
        await _content.AddMemberAsync(group, moderator.Id, 4, Ct);
        await RunAsync(group);
        var before = await RowCountsAsync();

        var second = await RunAsync(group);

        (await RowCountsAsync()).Should().Be(before);
        second.Users.Should().BeEquivalentTo(new { Imported = 0, Updated = 0, StatusNotRelaxed = 0 });
        second.GroupRows.Keys.Should().OnlyContain(k => k.Contains(".Unchanged", StringComparison.Ordinal) || k.Contains(".Skipped", StringComparison.Ordinal), string.Join(", ", second.GroupRows.Keys));
        second.Communities.Should().BeEquivalentTo(new { Added = 0, AlreadyMember = 2 });
        _ = owner;
    }

    // Item 3: rows the import wrote mirror legacy (added, removed, re-added after a removal in iPath); a row added in iPath
    // stays; a moderator implies a member row; a moderator removed in legacy loses the moderator row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_LegacyMembersChanged_ImportedRowsMirrorLegacyManualRowsStay()
    {
        var (group, owner) = await SmallGroupAsync();
        var (removedHere, demoted, leaving, joining) = (Row("removedhere"), Row("demoted"), Row("leaving"), Row("joining"));
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, removedHere, demoted, leaving, joining);
        await _content.AddMemberAsync(group, removedHere.Id, 0, Ct);
        await _content.AddMemberAsync(group, demoted.Id, 4, Ct);
        await _content.AddMemberAsync(group, leaving.Id, 4, Ct);
        await RunAsync(group);
        var groupId = (await GroupAsync(group)).Id;
        var (admin, _) = await _factory.SignedInClientAsync("structureadmin", Ct, Roles.Admin);
        var removedId = await UserIdAsync(removedHere);
        (await _factory.SaveGroupRowAsync(admin, groupId, removedId, "None", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var manual = await _factory.CreateAccountAsync("manualmember", Ct);
        await _factory.SaveAsync(db => db.GroupMembers.Add(GroupMember.Add(Guid.CreateVersion7(), groupId, manual.Id, _factory.Time.GetUtcNow())), Ct);
        await _content.ExecuteAsync($"UPDATE group_member SET status = 0 WHERE user_id = {demoted.Id}; DELETE FROM group_member WHERE user_id = {leaving.Id}", Ct);
        await _content.AddMemberAsync(group, joining.Id, 4, Ct);

        var report = await RunAsync(group);

        (await MembersAsync(group)).Should().BeEquivalentTo(new[] { await UserIdAsync(owner), removedId, await UserIdAsync(demoted), await UserIdAsync(joining), manual.Id });
        (await ModeratorsAsync(group)).Should().Equal(await UserIdAsync(joining));
        report.GroupRows.Should().Contain(new KeyValuePair<string, int>("Member.Imported", 2))
            .And.Contain(new KeyValuePair<string, int>($"Member.Updated.{LegacyImportReasons.DeletedInLegacy}", 1))
            .And.Contain(new KeyValuePair<string, int>($"Moderator.Updated.{LegacyImportReasons.DeletedInLegacy}", 1))
            .And.Contain(new KeyValuePair<string, int>($"Moderator.Updated.{LegacyImportReasons.NotModeratorInLegacy}", 1));
    }

    // A moderator appointed here for someone whose member row was added here (not by the import) stays, even when that
    // person is a plain member in legacy: the import does not manage that row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_ModeratorAppointedHereForAManualMember_Stays()
    {
        var (group, _) = await SmallGroupAsync();
        var person = Row("manualmoderator");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, person);
        await RunAsync(group);
        var groupId = (await GroupAsync(group)).Id;
        var personId = await UserIdAsync(person);
        await _factory.SaveAsync(
            db =>
            {
                db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), groupId, personId, GroupRole.Moderator, false, null, _factory.Time.GetUtcNow()).Value);
            },
            Ct);
        await _content.AddMemberAsync(group, person.Id, 0, Ct);

        await RunAsync(group);

        (await ModeratorsAsync(group)).Should().Equal(personId);
    }

    // Item 5: plain members of the home community only; an admin row stays an admin row; members in none of the
    // community's imported groups are counted, never removed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_CommunityRebuild_AddsMissingKeepsAdminsCountsExtras()
    {
        var (group, owner) = await SmallGroupAsync();
        var newcomer = Row("newcomer");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, newcomer);
        await RunAsync(group);
        var community = (await GroupAsync(group)).CommunityId;
        var ownerId = await UserIdAsync(owner);
        await _factory.SaveAsync(db => db.CommunityMemberships.Single(m => m.CommunityId == community && m.UserId == ownerId).ChangeRole(CommunityRole.Admin, null, _factory.Time.GetUtcNow()), Ct);
        var extra = await _factory.CreateAccountAsync("extramember", Ct);
        await _factory.AddMembershipAsync(community, extra.Id, CommunityRole.Member, Ct);
        await _content.AddMemberAsync(group, newcomer.Id, 0, Ct);

        var report = await RunAsync(group);

        report.Communities.Should().BeEquivalentTo(new { Communities = 1, Added = 1, AlreadyMember = 0, AlreadyAdmin = 1, ExtraMembers = 1, ExtraAdmins = 0 });
        (await CommunityMembersAsync(community)).Should().BeEquivalentTo([(ownerId, CommunityRole.Admin), (await UserIdAsync(newcomer), CommunityRole.Member), (extra.Id, CommunityRole.Member)]);
    }

    // M1, the import owner rule 5: a Banned group row is never overwritten, relaxed or re-added, also when legacy says moderator or
    // has dropped the user; the report counts them as kept.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_BannedGroupRow_StaysBanned_NotReaddedNotOverwritten_CountedAsKept()
    {
        var (group, _) = await SmallGroupAsync();
        var (bannedMember, bannedGone) = (Row("bannedmember"), Row("bannedgone"));
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, bannedMember, bannedGone);
        await _content.AddMemberAsync(group, bannedMember.Id, 0, Ct);
        await _content.AddMemberAsync(group, bannedGone.Id, 0, Ct);
        await RunAsync(group);
        var groupId = (await GroupAsync(group)).Id;
        var (memberId, goneId) = (await UserIdAsync(bannedMember), await UserIdAsync(bannedGone));
        await _factory.BanGroupMemberAsync(groupId, memberId, "Banned here", Ct);
        await _factory.BanGroupMemberAsync(groupId, goneId, "Banned here too", Ct);
        await _content.ExecuteAsync($"UPDATE group_member SET status = 4 WHERE user_id = {bannedMember.Id}; DELETE FROM group_member WHERE user_id = {bannedGone.Id}", Ct);

        var report = await RunAsync(group);

        var rows = await _factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId && (m.UserId == memberId || m.UserId == goneId)).ToListAsync(Ct));
        rows.Should().HaveCount(2).And.OnlyContain(r => r.Role == GroupRole.Banned && r.BanReason != null);
        report.GroupRows.Should().Contain(new KeyValuePair<string, int>($"Member.Kept.{LegacyImportReasons.BannedHere}", 2));
        (await ModeratorsAsync(group)).Should().NotContain([memberId, goneId]);
    }

    // The same for a community ban: the user is not added to the group the ban excludes them from, the Banned community row is
    // not relaxed by the rebuild, and a Banned row stays when its user is gone from legacy.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_CommunityBannedUser_NotReadded_BannedCommunityRowKept_Counted()
    {
        var (group, _) = await SmallGroupAsync();
        var (existing, outsider) = (Row("cbanexisting"), Row("cbanoutsider"));
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, existing, outsider);
        await _content.AddMemberAsync(group, existing.Id, 0, Ct);
        await RunAsync(group);
        var community = (await GroupAsync(group)).CommunityId;
        var groupId = (await GroupAsync(group)).Id;
        var (existingId, outsiderId) = (await UserIdAsync(existing), await UserIdAsync(outsider));
        await _factory.SaveAsync(
            db =>
            {
                db.CommunityMemberships.Single(m => m.CommunityId == community && m.UserId == existingId).ChangeRole(CommunityRole.Banned, "Community ban", _factory.Time.GetUtcNow());
                db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), community, outsiderId, CommunityRole.Banned, "Community ban", _factory.Time.GetUtcNow()).Value);
            },
            Ct);
        await _content.AddMemberAsync(group, outsider.Id, 0, Ct);

        var report = await RunAsync(group);

        (await CommunityMembersAsync(community)).Should().Contain([(existingId, CommunityRole.Banned), (outsiderId, CommunityRole.Banned)]);
        (await _factory.WithDbContextAsync(db => db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == outsiderId, Ct))).Should().BeFalse("a user the ban excludes is not re-added");
        report.GroupRows.Should().Contain(new KeyValuePair<string, int>($"Member.Kept.{LegacyImportReasons.BannedHere}", 1));
        report.Communities.KeptBanned.Should().Be(1);
    }

    // Rule 6: a role change by the mirror keeps the Consultant flag; the import never sets it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_RoleChangeByTheMirror_KeepsTheConsultantFlag()
    {
        var (group, owner) = await SmallGroupAsync();
        await RunAsync(group);
        var groupId = (await GroupAsync(group)).Id;
        var ownerId = await UserIdAsync(owner);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.GroupMembers.Single(m => m.GroupId == groupId && m.UserId == ownerId);
                row.Change(GroupRole.Member, true, null, _factory.Time.GetUtcNow());
            },
            Ct);
        await _content.ExecuteAsync($"UPDATE group_member SET status = 4 WHERE user_id = {owner.Id}", Ct);

        await RunAsync(group);

        var row = await _factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking().SingleAsync(m => m.GroupId == groupId && m.UserId == ownerId, Ct));
        row.Role.Should().Be(GroupRole.Moderator);
        row.Consultant.Should().BeTrue();
    }

    // Rule 4: removals made in iPath are ignored; the old system wins. A moderator taken back to Member here is a moderator again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_ModeratorDemotedInIPath_IsAModeratorAgainBecauseLegacyWins()
    {
        var (group, _) = await SmallGroupAsync();
        var moderator = Row("demotedhere");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, moderator);
        await _content.AddMemberAsync(group, moderator.Id, 4, Ct);
        await RunAsync(group);
        var groupId = (await GroupAsync(group)).Id;
        var (admin, _) = await _factory.SignedInClientAsync("m1structureadmin", Ct, Roles.Admin);
        (await _factory.SaveGroupRowAsync(admin, groupId, await UserIdAsync(moderator), "Member", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ModeratorsAsync(group)).Should().BeEmpty();

        await RunAsync(group);

        (await ModeratorsAsync(group)).Should().Equal(await UserIdAsync(moderator));
    }

    // Item 4: name, description and blind mode follow legacy, except what was set by hand here.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_GroupSettings_FollowLegacyExceptValuesSetHere()
    {
        var (group, owner) = await SmallGroupAsync();
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>Old purpose</purpose></info>' WHERE id = {group}", Ct);
        await RunAsync(group);
        (await GroupAsync(group)).Should().BeEquivalentTo(new { Description = "Old purpose", BlindOpinions = BlindOpinionsMode.Never });
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>New purpose</purpose></info>', name = 'Renamed {group}' WHERE id = {group}", Ct);
        await CaseAsync(group, owner.Id, Blind);

        await RunAsync(group);

        (await GroupAsync(group)).Should().BeEquivalentTo(new { Name = $"Renamed {group}", Description = "New purpose", BlindOpinions = BlindOpinionsMode.Optional });
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Groups.Single(g => g.LegacyId == group);
                row.SetDescription("Written here", _factory.Time.GetUtcNow());
                row.SetBlindOpinions(BlindOpinionsMode.Never, _factory.Time.GetUtcNow());
            },
            Ct);
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>Newest purpose</purpose></info>', name = 'Renamed again {group}' WHERE id = {group}", Ct);
        await CaseAsync(group, owner.Id, Blind);

        var report = await RunAsync(group);

        (await GroupAsync(group)).Should().BeEquivalentTo(new { Name = $"Renamed {group}", Description = "Written here", BlindOpinions = BlindOpinionsMode.Never });
        report.GroupRows.Should().Contain(new KeyValuePair<string, int>("Group.Kept", 1)).And.Contain(new KeyValuePair<string, int>("BlindOpinions.Kept", 1));
    }

    // W1 rule C3: the community's settings JSON holds the General form link; the structure re-import renames the community and never
    // rewrites the JSON as a whole. Marked as not changed here since the import, so the re-import takes the rename path (not Kept).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_CommunityGeneralFormLink_SurvivesTheReimportThatRenamesTheCommunity()
    {
        var (group, _) = await SmallGroupAsync();
        await RunAsync(group);
        var legacyCommunity = await _factory.WithDbContextAsync(db => db.Groups.Where(g => g.LegacyId == group)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => c.LegacyId).SingleAsync(Ct));
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("w1"), Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Communities.Single(c => c.LegacyId == legacyCommunity);
                row.SetGeneralForm(form, _factory.Time.GetUtcNow());
                db.Entry(row).Property(c => c.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
            },
            Ct);
        await _content.ExecuteAsync($"UPDATE community SET name = 'Renamed community {legacyCommunity}' WHERE id = {legacyCommunity}", Ct);

        await RunAsync(group);

        var after = await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.LegacyId == legacyCommunity, Ct));
        after.Name.Should().Be($"Renamed community {legacyCommunity}");
        after.GeneralFormQuestionnaireId.Should().Be(form);
    }

    // S1 rules V9 and C1: the community's storage profile lives in the same settings JSON; the structure re-import renames the community
    // and never rewrites the JSON as a whole, so the profile is still there, and the rename moves the version (a stale page is caught).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_CommunityStorageProfile_SurvivesTheReimportThatRenamesTheCommunity()
    {
        var (group, _) = await SmallGroupAsync();
        await RunAsync(group);
        var legacyCommunity = await _factory.WithDbContextAsync(db => db.Groups.Where(g => g.LegacyId == group)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => c.LegacyId).SingleAsync(Ct));
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Communities.Single(c => c.LegacyId == legacyCommunity);
                row.SetStorageProfile("local", _factory.Time.GetUtcNow());
                db.Entry(row).Property(c => c.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
            },
            Ct);
        var versionBefore = (await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.LegacyId == legacyCommunity, Ct))).Version;
        await _content.ExecuteAsync($"UPDATE community SET name = 'Renamed profile community {legacyCommunity}' WHERE id = {legacyCommunity}", Ct);

        await RunAsync(group);

        var after = await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.LegacyId == legacyCommunity, Ct));
        after.Name.Should().Be($"Renamed profile community {legacyCommunity}");
        after.StorageProfile.Should().Be("local");
        after.Version.Should().BeGreaterThan(versionBefore);
    }

    // W1 rule G4: the group's case template lives in the settings JSON next to the description and the blind setting; the
    // re-import's ReimportDescription and ReimportBlindMode change their own fields and keep every other one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_GroupCaseTemplate_SurvivesDescriptionAndBlindModeReimport()
    {
        var (group, owner) = await SmallGroupAsync();
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>Old purpose</purpose></info>' WHERE id = {group}", Ct);
        await RunAsync(group);
        (await GroupAsync(group)).Should().BeEquivalentTo(new { Description = "Old purpose", BlindOpinions = BlindOpinionsMode.Never, CaseTemplate = (string?)null });
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Groups.Single(g => g.LegacyId == group);
                row.SetCaseTemplate("Patient: x", _factory.Time.GetUtcNow());
                db.Entry(row).Property(g => g.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
            },
            Ct);
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>New purpose</purpose></info>' WHERE id = {group}", Ct);
        await CaseAsync(group, owner.Id, Blind);

        await RunAsync(group);

        (await GroupAsync(group)).Should().BeEquivalentTo(new { Description = "New purpose", BlindOpinions = BlindOpinionsMode.Optional, CaseTemplate = "Patient: x" });
    }

    // W2 (rule S2, the import owner 7 Nov): the case template and the case-type list live in the same JSON; the re-import's description and blind
    // mode changes keep both (WIZ4: the wizard kind is gone).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_GroupCaseTemplateAndCaseTypes_SurviveDescriptionAndBlindModeReimport()
    {
        var (group, owner) = await SmallGroupAsync();
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>Old purpose</purpose></info>' WHERE id = {group}", Ct);
        await RunAsync(group);
        (await GroupAsync(group)).Should().BeEquivalentTo(new { CaseTemplate = (string?)null, CaseTypes = Array.Empty<string>() });
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Groups.Single(g => g.LegacyId == group);
                row.SetCaseTemplate("Patient:", _factory.Time.GetUtcNow());
                row.SetCaseTypes(["Core biopsy", "FNA"], _factory.Time.GetUtcNow());
                db.Entry(row).Property(g => g.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
            },
            Ct);
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>New purpose</purpose></info>' WHERE id = {group}", Ct);
        await CaseAsync(group, owner.Id, Blind);

        await RunAsync(group);

        (await GroupAsync(group)).Should().BeEquivalentTo(new
        {
            Description = "New purpose",
            BlindOpinions = BlindOpinionsMode.Optional,
            CaseTemplate = "Patient:",
            CaseTypes = new[] { "Core biopsy", "FNA" },
        });
    }

    // K1a, K1c: the comment types' "active" flags, the morphology toggles and the value set choices live in the same JSON of the group and of
    // the community; the structure re-import (rename, description, blind mode) never rewrites the JSON as a whole (the import owner's condition 1).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_CommentTypeFlagsTogglesAndValueSets_SurviveTheCommunityRenameAndTheGroupDescriptionAndBlindModeReimport()
    {
        var (group, owner) = await SmallGroupAsync();
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>Old purpose</purpose></info>' WHERE id = {group}", Ct);
        await RunAsync(group);
        var legacyCommunity = await _factory.WithDbContextAsync(db => db.Groups.Where(g => g.LegacyId == group)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => c.LegacyId).SingleAsync(Ct));
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                var now = _factory.Time.GetUtcNow();
                var community = db.Communities.Single(c => c.LegacyId == legacyCommunity);
                community.SetCommentTypeActive(CommentType.FinalAssessment, true, now);
                community.SetCommentTypeMorphology(CommentType.FinalAssessment, true, now);
                community.SetValueSet(ValueSetKind.Morphology, "icdo-morpho-4", now);
                community.SetValueSet(ValueSetKind.Topography, "icdo-topo-bones", now);
                db.Entry(community).Property(c => c.ImportedOn).CurrentValue = now;
                var row = db.Groups.Single(g => g.LegacyId == group);
                row.SetCommentTypeActive(CommentType.FollowUp, true, now);
                row.SetCommentTypeActive(CommentType.Comment, false, now);
                row.SetCommentTypeMorphology(CommentType.Comment, false, now);
                row.SetValueSet(ValueSetKind.Morphology, "icdo-morpho", now);
                db.Entry(row).Property(g => g.ImportedOn).CurrentValue = now;
            },
            Ct);
        await _content.ExecuteAsync($"UPDATE community SET name = 'Renamed community {legacyCommunity}' WHERE id = {legacyCommunity}", Ct);
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>New purpose</purpose></info>' WHERE id = {group}", Ct);
        await CaseAsync(group, owner.Id, Blind);

        await RunAsync(group);

        var community = await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.LegacyId == legacyCommunity, Ct));
        var after = await GroupAsync(group);
        community.Name.Should().Be($"Renamed community {legacyCommunity}");
        after.Description.Should().Be("New purpose");
        (community.CommentTypeActive(CommentType.FinalAssessment), after.CommentTypeActive(CommentType.FollowUp), after.CommentTypeActive(CommentType.Comment))
            .Should().Be((true, true, false));
        (community.CommentTypeMorphology(CommentType.FinalAssessment), community.ValueSetOf(ValueSetKind.Morphology), community.ValueSetOf(ValueSetKind.Topography))
            .Should().Be(((bool?)true, "icdo-morpho-4", "icdo-topo-bones"));
        (after.CommentTypeMorphology(CommentType.Comment), after.ValueSetOf(ValueSetKind.Morphology), after.ValueSetOf(ValueSetKind.Topography))
            .Should().Be(((bool?)false, "icdo-morpho", (string?)null));
    }

    // The same when the group was changed here since the import: the description is kept (Group.Kept), the blind mode is still
    // recomputed, and the template stays.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_GroupChangedHereWithATemplate_TemplateAndDescriptionStayBlindModeFollows()
    {
        var (group, owner) = await SmallGroupAsync();
        await RunAsync(group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Groups.Single(g => g.LegacyId == group);
                row.SetDescription("Written here", _factory.Time.GetUtcNow());
                row.SetCaseTemplate("Our template", _factory.Time.GetUtcNow());
            },
            Ct);
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose>Legacy again</purpose></info>' WHERE id = {group}", Ct);
        await CaseAsync(group, owner.Id, Blind);

        await RunAsync(group);

        (await GroupAsync(group)).Should().BeEquivalentTo(new { Description = "Written here", BlindOpinions = BlindOpinionsMode.Optional, CaseTemplate = "Our template" });
    }

    // Item 2: without a list in the request, LegacyImport:Structure:Groups decides (the fixture lists one group).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_NoListInTheRequest_TakesTheConfiguredGroups()
    {
        var (other, _) = await SmallGroupAsync();
        await SmallGroupAsync(_fixture.ConfiguredGroup);

        var report = await RunAsync(new LegacyStructureRequest("test-operator"));

        report.Should().BeEquivalentTo(new { GroupsSelected = 1, GroupsFinished = 1 });
        (await _factory.WithDbContextAsync(db => db.Groups.AnyAsync(g => g.LegacyId == _fixture.ConfiguredGroup, Ct))).Should().BeTrue();
        (await _factory.WithDbContextAsync(db => db.Groups.AnyAsync(g => g.LegacyId == other, Ct))).Should().BeFalse();
    }

    // A group linked to several communities without a mapping entry is skipped and listed; group 1 is never taken.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_UndecidedHomeAndGroup1_SkippedOrLeftOut()
    {
        var (a, b, undecided) = (LegacyMySql.NextId(), LegacyMySql.NextId(), LegacyMySql.NextId());
        await _content.AddCommunityAsync(a, $"A {a}", Ct);
        await _content.AddCommunityAsync(b, $"B {b}", Ct);
        await _content.AddGroupAsync(undecided, $"Undecided {undecided}", Ct, a, b);

        var report = await RunAsync(undecided, 1);

        report.GroupsSelected.Should().Be(1);
        report.GroupsSkipped.Should().Equal(new LegacyStructureGroupSkip(undecided, LegacyStructureReasons.HomeCommunityNotDecided));
        report.Complete.Should().BeTrue();
    }

    // A run interrupted inside the Members phase is resumed by the next structure run, not restarted: exact counts.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_AfterAFailureInsideTheMembersPhase_ResumesTheSameRun()
    {
        var (group, _) = await SmallGroupAsync();
        var more = new[] { Row("resume1"), Row("resume2"), Row("resume3") };
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, more);
        foreach (var row in more)
        {
            await _content.AddMemberAsync(group, row.Id, 0, Ct);
        }

        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        var failed = 0;
        hooks.AfterBatch = (phase, _) => phase == LegacyImportPhase.Members && Interlocked.Increment(ref failed) == 1
            ? throw new InvalidOperationException("Synthetic failure after the first member batch.")
            : Task.CompletedTask;
        LegacyStructureReport first;
        try
        {
            first = await RunAsync(group);
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        var second = await RunAsync(group);

        first.GroupsSkipped.Should().Equal(new LegacyStructureGroupSkip(group, $"{LegacyStructureReasons.Failed}:{nameof(InvalidOperationException)}"));
        first.Complete.Should().BeFalse();
        second.Should().BeEquivalentTo(new { GroupsFinished = 1, GroupsResumed = 1 });
        second.GroupRows.Should().Contain(new KeyValuePair<string, int>("Member.Imported", 4));
        (await MembersAsync(group)).Should().HaveCount(4);
        (await _factory.WithDbContextAsync(db => db.LegacyImportRuns.CountAsync(r => r.LegacyGroupId == group, Ct))).Should().Be(1);
    }

    // The structure run ends as Done, so the group's import from /dev still starts and brings the cases.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DevImport_AfterTheStructureRun_StillRunsAndImportsTheCases()
    {
        var (group, _) = await SmallGroupAsync();
        await RunAsync(group);
        var (client, _) = await _factory.SignedInClientAsync("structuredev", Ct, Roles.Developer, Roles.Admin);

        var response = await client.PostAsync($"/api/dev/legacy-import/groups/{group}/import", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var runId = (await response.Content.ReadFromJsonAsync<LegacyImportRunDto>(Admin.AdminUserTests.JsonOptions, Ct))!.Id;
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(2);
        LegacyImportRunDetailsDto details;
        do
        {
            await Task.Delay(100, Ct);
            details = (await client.GetFromJsonAsync<LegacyImportRunDetailsDto>($"/api/dev/legacy-import/runs/{runId}", Admin.AdminUserTests.JsonOptions, Ct))!;
        }
        while (details.Run.State is LegacyImportRunState.Queued or LegacyImportRunState.Running && TimeProvider.System.GetUtcNow() < deadline);

        details.Run.State.Should().Be(LegacyImportRunState.Succeeded, details.Run.LastError);
        details.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, 1));
        details.Counts.Should().Contain(new LegacyImportCount("Member", LegacyRowOutcome.Unchanged, null, 1));
    }

    // Fix round (the maintainer): moderators follow legacy like members; one removed here comes back.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_ModeratorRemovedHere_ComesBack()
    {
        var (group, _) = await SmallGroupAsync();
        var moderator = Row("removedmoderator");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, moderator);
        await _content.AddMemberAsync(group, moderator.Id, 4, Ct);
        await RunAsync(group);
        var groupId = (await GroupAsync(group)).Id;
        var moderatorId = await UserIdAsync(moderator);
        var (admin, _) = await _factory.SignedInClientAsync("unassignadmin", Ct, Roles.Admin);
        (await _factory.SaveGroupRowAsync(admin, groupId, moderatorId, "Member", Ct)).IsSuccessStatusCode.Should().BeTrue();
        (await ModeratorsAsync(group)).Should().BeEmpty();

        var report = await RunAsync(group);

        (await ModeratorsAsync(group)).Should().Equal(moderatorId);
        report.GroupRows.Should().Contain(new KeyValuePair<string, int>("Moderator.Imported", 1));
    }

    // Fix round: legacy now counts no blind case, but a case here still has blind opinions on: the mode is not set to Never.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rerun_LegacySaysNeverButABlindCaseExistsHere_ModeKept()
    {
        var (group, owner) = await SmallGroupAsync();
        await CaseAsync(group, owner.Id, Blind);
        await RunAsync(group);
        var imported = await GroupAsync(group);
        imported.BlindOpinions.Should().Be(BlindOpinionsMode.Optional);
        var @case = await _factory.CreateCaseAsync(imported.Id, await UserIdAsync(owner), Domain.Cases.CaseState.Published, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        await _content.ExecuteAsync($"UPDATE objects SET data = REPLACE(data, '<option_hidecomments>1', '<option_hidecomments>0') WHERE group_id = {group}", Ct);

        var report = await RunAsync(group);

        (await GroupAsync(group)).BlindOpinions.Should().Be(BlindOpinionsMode.Optional);
        report.GroupRows.Should().Contain(new KeyValuePair<string, int>("BlindOpinions.Kept.BlindCaseExists", 1));
    }

    // Fix round (the maintainer): the description is the full legacy purpose, line breaks kept, and a moderator can save it unchanged.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_MultiLinePurpose_ImportedInFullAndSavedUnchangedThroughTheApi()
    {
        var (group, _) = await SmallGroupAsync();
        var longLine = new string('a', 300);
        await _content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose><![CDATA[  First   line \n\n second\tline \n{longLine}  ]]></purpose></info>' WHERE id = {group}", Ct);
        await RunAsync(group);
        var imported = await GroupAsync(group);
        var expected = $"First line\n\nsecond line\n{longLine}";
        imported.Description.Should().Be(expected);
        var (admin, _) = await _factory.SignedInClientAsync("descriptionadmin", Ct, Roles.Admin);

        var response = await admin.PutAsJsonAsync($"/api/groups/{imported.Id}/description", new { description = imported.Description }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await GroupAsync(group)).Description.Should().Be(expected);
    }

    // Fix round: --dry-run runs the user part only, as a dry run; no account and no group is written.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_DryRun_UserPartOnlyWritesNothing()
    {
        var (group, owner) = await SmallGroupAsync();
        var before = await RowCountsAsync();

        var report = await RunAsync(new LegacyStructureRequest("test-operator", [group], DryRun: true));

        report.Users.Outcome.Should().Be(LegacyImportOutcome.DryRun);
        report.Users.Imported.Should().BeGreaterThanOrEqualTo(1);
        report.GroupsSelected.Should().Be(0);
        (await RowCountsAsync()).Should().Be(before);
        (await _factory.FindByLegacyIdAsync(owner.Id, Ct)).Should().BeNull();
    }

    private static LegacyRow Row(string prefix) => LegacyAccounts.Row(prefix);

    private Task<LegacyStructureReport> RunAsync(params int[] groups) => RunAsync(new LegacyStructureRequest("test-operator", groups));

    private async Task<LegacyStructureReport> RunAsync(LegacyStructureRequest request)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>().RunAsync(request, Ct);
    }

    private async Task<(int Group, LegacyRow Owner)> SmallGroupAsync(int? id = null)
    {
        var owner = Row("structureowner");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, owner);
        var group = id ?? LegacyMySql.NextId();
        var community = LegacyMySql.NextId();
        await _content.AddCommunityAsync(community, $"Structure community {community}", Ct);
        await _content.AddGroupAsync(group, $"Structure {group}", Ct, community);
        await _content.AddMemberAsync(group, owner.Id, 0, Ct);
        await CaseAsync(group, owner.Id);
        return (group, owner);
    }

    private Task CaseAsync(int group, int owner, string? data = null)
    {
        var id = LegacyMySql.NextId();
        return _content.AddObjectAsync(id, "case", group, null, owner, data ?? LegacyContent.CaseData($"Case {id}"), Ct);
    }

    private async Task<Guid> UserIdAsync(LegacyRow row) => (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;

    private Task<Group> GroupAsync(int legacyId) => _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.LegacyId == legacyId, Ct));

    private Task<Guid> CommunityIdAsync(int legacyId) => _factory.WithDbContextAsync(db => db.Communities.Where(c => c.LegacyId == legacyId).Select(c => c.Id).SingleAsync(Ct));

    private Task<Guid> DefaultCommunityIdAsync() => _factory.WithDbContextAsync(async db => (await db.SystemSettings.SingleAsync(Ct)).DefaultCommunityId!.Value);

    private Task<List<Guid>> MembersAsync(int legacyGroup) => _factory.WithDbContextAsync(db =>
        db.GroupMembers.Where(m => db.Groups.Any(g => g.Id == m.GroupId && g.LegacyId == legacyGroup)).Select(m => m.UserId).ToListAsync(Ct));

    private Task<List<Guid>> ModeratorsAsync(int legacyGroup) => _factory.WithDbContextAsync(db =>
        db.GroupMembers.Where(m => m.Role == GroupRole.Moderator && db.Groups.Any(g => g.Id == m.GroupId && g.LegacyId == legacyGroup)).Select(m => m.UserId).ToListAsync(Ct));

    private async Task<List<(Guid UserId, CommunityRole Role)>> CommunityMembersAsync(Guid communityId) =>
        (await _factory.WithDbContextAsync(db => db.CommunityMemberships.AsNoTracking().Where(m => m.CommunityId == communityId).Select(m => new { m.UserId, m.Role }).ToListAsync(Ct)))
        .Select(m => (m.UserId, m.Role))
        .ToList();

    private Task<(int Users, int Groups, int Members, int Moderators, int Memberships, int Links, int Communities)> RowCountsAsync() =>
        _factory.WithDbContextAsync(async db => (
            await db.Users.CountAsync(Ct),
            await db.Groups.CountAsync(Ct),
            await db.GroupMembers.CountAsync(Ct),
            await db.GroupMembers.CountAsync(m => m.Role == GroupRole.Moderator, Ct),
            await db.CommunityMemberships.CountAsync(Ct),
            await db.GroupCommunityLinks.CountAsync(Ct),
            await db.Communities.CountAsync(Ct)));
}

public sealed class SqliteLegacyStructureImportTests(SqliteLegacyStructureImportFixture fixture)
    : LegacyStructureImportTests(fixture), IClassFixture<SqliteLegacyStructureImportFixture>;

public sealed class PostgresLegacyStructureImportTests(PostgresLegacyStructureImportFixture fixture)
    : LegacyStructureImportTests(fixture), IClassFixture<PostgresLegacyStructureImportFixture>;

// I1 item 2, the default selection, against its own legacy database: every group but 1 with a case that is not deleted.
public sealed class LegacyStructureSelectionTests(LegacyMySql legacy)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReadGroupsWithCases_DefaultSelection_GroupsWithACaseThatIsNotDeletedExceptGroup1()
    {
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        var content = await LegacyContent.CreateAsync(legacy, Ct);
        var (withCase, nullStatus, onlyDeleted, empty) = (LegacyMySql.NextId(), LegacyMySql.NextId(), LegacyMySql.NextId(), LegacyMySql.NextId());
        foreach (var id in new[] { 1, withCase, nullStatus, onlyDeleted, empty })
        {
            await content.AddGroupAsync(id, $"Group {id}", Ct);
        }

        await content.AddObjectAsync(LegacyMySql.NextId(), "case", 1, null, 7, LegacyContent.CaseData("Admin case"), Ct);
        await content.AddObjectAsync(LegacyMySql.NextId(), "case", withCase, null, 7, LegacyContent.CaseData("Case"), Ct, status: 16);
        var nullCase = LegacyMySql.NextId();
        await content.AddObjectAsync(nullCase, "case", nullStatus, null, 7, LegacyContent.CaseData("Case"), Ct);
        await content.ExecuteAsync($"UPDATE objects SET status = NULL WHERE id = {nullCase}", Ct);
        await content.AddObjectAsync(LegacyMySql.NextId(), "case", onlyDeleted, null, 7, LegacyContent.CaseData("Case"), Ct, status: 2);
        await content.AddObjectAsync(LegacyMySql.NextId(), "folder", empty, null, 7, LegacyContent.FolderData("Folder"), Ct);
        var source = new LegacyContentSource(new LegacyImportSettings(content.ConnectionString, null, 6), new LegacyImportOptions(new Dictionary<int, int>(), "iPath"), TimeZoneInfo.Utc);

        var groups = await source.ReadGroupsWithCasesAsync(Ct);

        groups.Should().Equal(new[] { withCase, nullStatus }.Order());
    }
}
