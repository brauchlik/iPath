using iPath.Application.Accounts;
using iPath.Application.Mail;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using iPath.Domain.ApiTokens;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.EmailImport;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Files.Drive;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace iPath.Api.Tests.Host;

// Migrations that change existing rows, run against a database with such rows. A5 adds a required, unique slug to
// communities that may already exist (A1 could create them): each one gets a slug from its id. A6 marks the accounts
// that must accept the general terms.
public abstract class MigrationTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract string BeforeSUMTPL1 { get; }

    protected abstract string InsertCommunityWithSettings(Guid id, string json);

    protected abstract string BeforeA5 { get; }

    // X5 (H1): the model and the migrations never drift apart silently.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Model_AfterTheLastMigration_HasNoPendingModelChanges()
    {
        factory.SkipIfUnavailable();
        using var db = DesignTimeContext();

        db.Database.HasPendingModelChanges().Should().BeFalse();
    }

    // X5 (H1): the model differ does not look inside JSON columns, so HasPendingModelChanges stays false when a property is added to
    // one; the snapshot must still list it, or the next migration carries someone else's change.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void ModelSnapshot_JsonColumns_ListEveryPropertyOfTheModel()
    {
        factory.SkipIfUnavailable();
        using var db = DesignTimeContext();
        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;

        JsonPaths(snapshot).Should().BeEquivalentTo(JsonPaths(db.GetService<IDesignTimeModel>().Model));
    }

    private AppDbContext DesignTimeContext()
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, factory.Backend.Database.ConnectionString);
        return new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
    }

    private static List<string> JsonPaths(IModel model) =>
        model.GetEntityTypes()
            .SelectMany(e => e.GetComplexProperties().SelectMany(p => JsonPaths(p, $"{e.Name}.{p.Name}")))
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IEnumerable<string> JsonPaths(IComplexProperty property, string path) =>
        property.ComplexType.GetProperties().Select(p => $"{path}.{p.Name}")
            .Concat(property.ComplexType.GetComplexProperties().SelectMany(c => JsonPaths(c, $"{path}.{c.Name}")));

    // SUMTPL1: the two retired new-case subject switches are migrated per community to the effective summary template;
    // only stored keys are touched, other settings and the audit stamp stay, and a second run changes nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToSUMTPL1_LegacySubjectSwitches_BecomeSummaryTemplateOverrides()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeSUMTPL1, cancellationToken: Ct);
        var rows = new Dictionary<string, string>
        {
            ["none"] = "{}",
            ["bothOn"] = "{\"CaseTitleInMailSubject\":true,\"CaseDetailsInMailSubject\":true,\"Other\":7}",
            ["titleOff"] = "{\"CaseTitleInMailSubject\":false}",
            ["detailsOff"] = "{\"CaseDetailsInMailSubject\":false}",
            ["bothOff"] = "{\"CaseTitleInMailSubject\":false,\"CaseDetailsInMailSubject\":false}",
            ["titleOnlyFalse"] = "{\"CaseTitleInMailSubject\":false,\"CaseDetailsInMailSubject\":true}",
            ["detailsOnlyFalse"] = "{\"CaseTitleInMailSubject\":true,\"CaseDetailsInMailSubject\":false}",
            ["existing"] = "{\"SummaryTemplate\":\"{title}\",\"CaseTitleInMailSubject\":false}",
        };
        var ids = rows.Keys.ToDictionary(k => k, _ => Guid.CreateVersion7());
        foreach (var (name, json) in rows)
        {
            await db.Database.ExecuteSqlRawAsync(InsertCommunityWithSettings(ids[name], json), Ct);
        }

        await migrator.MigrateAsync(cancellationToken: Ct);

        var after = await db.Communities.AsNoTracking().ToDictionaryAsync(c => c.Id, Ct);
        after[ids["none"]].SummaryTemplate.Should().BeNull();
        after[ids["bothOn"]].SummaryTemplate.Should().BeNull();
        after[ids["bothOn"]].Settings.CaseTitleInMailSubject.Should().BeTrue("the legacy switch stays for the comment mail rule");
        after[ids["bothOn"]].Settings.CaseDetailsInMailSubject.Should().BeTrue();
        after[ids["bothOn"]].Version.Should().Be(7, "nothing changed for both switches on");
        after[ids["titleOff"]].SummaryTemplate.Should().Be(CaseSummaryTemplates.SummaryWithoutTitle);
        after[ids["detailsOff"]].SummaryTemplate.Should().Be("{title}");
        after[ids["bothOff"]].SummaryTemplate.Should().Be(CaseSummaryTemplates.EmptyOverride);
        after[ids["titleOnlyFalse"]].SummaryTemplate.Should().Be(CaseSummaryTemplates.SummaryWithoutTitle);
        after[ids["detailsOnlyFalse"]].SummaryTemplate.Should().Be("{title}");
        after[ids["existing"]].SummaryTemplate.Should().Be("{title}");
        after[ids["titleOff"]].Version.Should().Be(8);
        after[ids["bothOff"]].SummaryTemplate.Should().NotBeNullOrEmpty("a deliberately empty summary is a stored defined value");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToA5_ExistingCommunities_EachGetsAUniqueValidSlugFromItsId()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        var options = builder.Options;
        await using var db = new AppDbContext(options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeA5, cancellationToken: Ct);
        var ids = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        foreach (var id in ids)
        {
            await db.Database.ExecuteSqlRawAsync(InsertCommunity(id), Ct);
        }

        await migrator.MigrateAsync(cancellationToken: Ct);

        var slugs = await db.Communities.AsNoTracking().OrderBy(c => c.Slug).Select(c => new { c.Id, c.Slug }).ToListAsync(Ct);
        slugs.Should().BeEquivalentTo(ids.Select(id => new { Id = id, Slug = $"c-{id:N}" }));
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // A6 marks the accounts created without the general terms, imported ones and those with a Google login, so the terms
    // gate asks them once; an account registered with a password before A6 is left alone.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToA6_ImportedAndGoogleAccounts_MustAcceptTermsOthersNot()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeA6, cancellationToken: Ct);
        var (imported, google, plain) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertUser(imported, "imported", isImported: true), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertUser(google, "google", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertGoogleLogin(google), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertUser(plain, "plain", isImported: false), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var flags = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.MustAcceptTerms, Ct);
        flags.Should().BeEquivalentTo(new Dictionary<Guid, bool> { [imported] = true, [google] = true, [plain] = false });
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // P1b turns each existing image into a root-level Image document with the image's id and order.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToDocumentTree_ExistingImages_BecomeRootImageDocumentsInTheirOrder()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeDocumentTree, cancellationToken: Ct);
        var (user, community, group, @case) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var images = new[] { (Id: Guid.CreateVersion7(), Sort: 1), (Id: Guid.CreateVersion7(), Sort: 0) };
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "owner", isImported: false), Ct);
        foreach (var statement in InsertCaseWithImages(user, community, group, @case, images))
        {
            await db.Database.ExecuteSqlRawAsync(statement, Ct);
        }

        await migrator.MigrateAsync(BeforeMeta1, cancellationToken: Ct);

        var documents = await db.Database.SqlQueryRaw<string>(DocumentRowsSql).ToListAsync(Ct);
        documents.Should().Equal(images.OrderBy(i => i.Sort).Select(i => $"{i.Id}|{@case}||{i.Sort}|Image|local"), "root documents, in their order, with the image's id");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // UI P3 gives every group a blind opinions setting from its cases' stored legacy flags: Default where strictly more than
    // half have it, Optional where at least one has it (exactly half included), Never otherwise.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToUiP3_GroupSetting_FollowsTheMajorityOfTheCasesFlags()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeUiP3, cancellationToken: Ct);
        var (user, community) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "owner", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunity(community), Ct);
        var expected = new Dictionary<Guid, BlindOpinionsMode>();
        foreach (var (flags, mode) in new (bool[] Flags, BlindOpinionsMode Mode)[]
        {
            ([true, true, false], BlindOpinionsMode.Default),
            ([true, true], BlindOpinionsMode.Default),
            ([true, false], BlindOpinionsMode.Optional),
            ([true, false, false], BlindOpinionsMode.Optional),
            ([true], BlindOpinionsMode.Default),
            ([false, false], BlindOpinionsMode.Never),
            ([], BlindOpinionsMode.Never),
        })
        {
            var group = Guid.CreateVersion7();
            await db.Database.ExecuteSqlRawAsync(InsertGroup(community, group), Ct);
            foreach (var flag in flags)
            {
                await db.Database.ExecuteSqlRawAsync(InsertCase(group, user, Guid.CreateVersion7(), flag), Ct);
            }

            expected[group] = mode;
        }

        await migrator.MigrateAsync(BeforeMeta1, cancellationToken: Ct);

        var actual = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.BlindOpinions, Ct);
        actual.Should().BeEquivalentTo(expected);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // Group memberships the import wrote (made by the system, for a user with a legacy login) get an import date; a membership of
    // a user, or of a user without a legacy login, does not.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToUiP3_ImportedGroupMemberships_AreMarked()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeUiP3, cancellationToken: Ct);
        var (legacy, legacyToo, plain, community, group) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        foreach (var (user, name) in new[] { (legacy, "legacy"), (legacyToo, "legacytoo") })
        {
            await db.Database.ExecuteSqlRawAsync(InsertUser(user, name, isImported: true), Ct);
            await db.Database.ExecuteSqlRawAsync(InsertLegacyLogin(user), Ct);
        }

        await db.Database.ExecuteSqlRawAsync(InsertUser(plain, "plain", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunity(community), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertGroup(community, group), Ct);
        var (imported, byUser, noLogin) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertGroupMember(group, legacy, imported, "system"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertGroupMember(group, plain, noLogin, "system"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertGroupMember(group, legacyToo, byUser, Guid.CreateVersion7().ToString()), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var marked = await db.GroupMembers.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.ImportedOn != null, Ct);
        marked.Should().BeEquivalentTo(new Dictionary<Guid, bool> { [imported] = true, [noLogin] = false, [byUser] = false });
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // Admin P1 moves the profile fields and the group's description and blind setting into one json column each, with the data.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToAdminP1_OldProfileAndGroupColumns_MoveIntoTheJsonColumns()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeAdminP1, cancellationToken: Ct);
        var (user, community, group) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "profiled", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertOldProfile(user), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunity(community), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertOldGroup(community, group), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var profile = await db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == user, Ct);
        profile.Data.Should().BeEquivalentTo(new ProfileData
        {
            FirstName = "Anna", FamilyName = "Muster", Initials = "AM", Specialisation = "Breast", Organisation = "Test Hospital",
            Phone = "000 00 00", Street = "Teststreet 1", PostalCode = "0000", City = "Testville", Country = "Testland", Title = "Resident",
        });
        var moved = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == group, Ct);
        moved.Settings.Should().BeEquivalentTo(new GroupSettingsData { Description = "Old text", BlindOpinions = BlindOpinionsMode.Default });
        (await db.UserProfiles.AsNoTracking().Where(p => p.Id == user && p.Data.City == "Testville").CountAsync(Ct)).Should().Be(1, "queries read the json");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // The way back: Down copies the values out of the json into the old columns (and a valid blind mode), then drops the json.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateBackFromAdminP1_JsonValues_ComeBackIntoTheOldColumns()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeAdminP1, cancellationToken: Ct);
        var (user, community, group) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "profiled", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertOldProfile(user), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunity(community), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertOldGroup(community, group), Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);

        await migrator.MigrateAsync(BeforeAdminP1, cancellationToken: Ct);

        (await ReadAsync(db, OldProfileColumn("City", user))).Should().Be("Testville");
        (await ReadAsync(db, OldProfileColumn("Phone", user))).Should().Be("000 00 00");
        (await ReadAsync(db, OldGroupColumn("BlindOpinions", group))).Should().Be("Default");
        (await ReadAsync(db, OldGroupColumn("Description", group))).Should().Be("Old text");
        await db.Database.EnsureDeletedAsync(Ct);
    }


    // M1 makes a membership one row with one role: a moderator with a member row turns that row into a Moderator (ImportedOn kept),
    // a moderator without one gets a new row (ImportedOn null, the moderator row's id and audit fields), plain members stay
    // members, community rows survive; nothing is lost.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToM1_MembersAndModerators_BecomeOneRowWithOneRole()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeM1, cancellationToken: Ct);
        var now = DateTimeOffset.UtcNow;
        var people = new[] { "plain", "both", "modonly", "imported" }
            .ToDictionary(name => name, name => User.Register(Guid.CreateVersion7(), $"m1{name}", $"m1{name}@example.test", RegistrationMethods.EmailAndPassword, true, now));
        // Raw rows: the schema is older than the model (E1 added columns to the users), so the model cannot insert them.
        foreach (var person in people.Values)
        {
            await db.Database.ExecuteSqlRawAsync(InsertUserRow(person.Id, person.UserName!, person.Email!), Ct);
        }

        var communityId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertCommunityRow(communityId, $"M1 old {Guid.NewGuid():N}"[..20], $"m1-old-{communityId:N}"), Ct);
        var group = Group.Create(Guid.CreateVersion7(), communityId, "M1 old group", GroupMembershipMode.Own, null, now).Value;
        db.Groups.Add(group);
        await db.SaveChangesAsync(Ct);
        var (plainRow, bothRow, importedRow, bothModerator, onlyModerator) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertQ1Member(group.Id, people["plain"].Id, plainRow, imported: false, "creator"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertQ1Member(group.Id, people["both"].Id, bothRow, imported: true, "creator"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertQ1Member(group.Id, people["imported"].Id, importedRow, imported: true, "creator"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertQ1Moderator(group.Id, people["both"].Id, bothModerator, "appointer"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertQ1Moderator(group.Id, people["modonly"].Id, onlyModerator, "appointer"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertQ1CommunityMember(communityId, people["both"].Id, "Admin"), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var rows = await db.GroupMembers.AsNoTracking().ToListAsync(Ct);
        rows.Should().HaveCount(4, "one row per user and group; no row lost");
        GroupMember Row(string name) => rows.Single(r => r.UserId == people[name].Id);
        Row("plain").Role.Should().Be(GroupRole.Member);
        Row("plain").ImportedOn.Should().BeNull();
        Row("imported").Role.Should().Be(GroupRole.Member);
        Row("imported").ImportedOn.Should().NotBeNull();
        Row("both").Role.Should().Be(GroupRole.Moderator);
        Row("both").Id.Should().Be(bothRow, "the member row becomes the moderator row");
        Row("both").ImportedOn.Should().NotBeNull("ImportedOn is kept");
        Row("modonly").Role.Should().Be(GroupRole.Moderator);
        Row("modonly").Id.Should().Be(onlyModerator);
        Row("modonly").ImportedOn.Should().BeNull("a row made for a moderator without a member row");
        Row("modonly").CreatedBy.Should().Be("appointer");
        rows.Should().OnlyContain(r => !r.Consultant && r.BanReason == null);
        (await db.CommunityMemberships.AsNoTracking().SingleAsync(Ct)).Role.Should().Be(CommunityRole.Admin);
        await db.Database.EnsureDeletedAsync(Ct);
    }


    // Down is lossy on purpose (a ban cannot be written in the old shape): moderators go back to the moderator table, Banned rows are
    // dropped, never turned into memberships.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateDownFromM1_ModeratorsComeBack_BannedRowsAreDropped_NeverMemberships()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: Ct);
        var now = DateTimeOffset.UtcNow;
        var people = new[] { "member", "moderator", "banned", "cbanned" }
            .ToDictionary(name => name, name => User.Register(Guid.CreateVersion7(), $"m1d{name}", $"m1d{name}@example.test", RegistrationMethods.EmailAndPassword, true, now));
        db.Users.AddRange(people.Values);
        var community = Community.Create(Guid.CreateVersion7(), TestCommunities.Values($"M1 down {Guid.NewGuid():N}"[..20]), now).Value;
        db.Communities.Add(community);
        var group = Group.Create(Guid.CreateVersion7(), community.Id, "M1 down group", GroupMembershipMode.Own, null, now).Value;
        db.Groups.Add(group);
        db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), group.Id, people["member"].Id, GroupRole.Member, false, null, now).Value);
        db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), group.Id, people["moderator"].Id, GroupRole.Moderator, false, null, now).Value);
        db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), group.Id, people["banned"].Id, GroupRole.Banned, false, "Spam", now).Value);
        db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), community.Id, people["cbanned"].Id, CommunityRole.Banned, "Spam", now).Value);
        await db.SaveChangesAsync(Ct);

        await migrator.MigrateAsync(BeforeM1, cancellationToken: Ct);

        (await ReadAsync(db, GroupRowsCountSql)).Should().Be("2", "the Banned row is dropped, the member and the moderator stay as rows");
        (await ReadAsync(db, ModeratorRowsCountSql)).Should().Be("1");
        (await ReadAsync(db, CommunityRowsCountSql)).Should().Be("0", "a community ban is dropped, not turned into a membership");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // W1 adds the community's settings json (default {}) and the QuestionnaireResponses table. A populated database (communities, groups with
    // settings json, cases with images) keeps every row as it was: the group's json reads back without a case template, the community's
    // settings read as empty, no response exists; and Down takes the new parts away without touching the old rows.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToW1_PopulatedDatabase_NoExistingRowChanges_AndDownKeepsThem()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeW1, cancellationToken: Ct);
        var (user, community, group, @case) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "w1owner", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunityRow(community, "Old", "old"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertGroupWithSettings(community, group, "{\"Description\":\"Old text\",\"BlindOpinions\":\"Default\"}"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCase(group, user, @case, blind: true), Ct);

        await migrator.MigrateAsync(BeforeMeta1, cancellationToken: Ct);

        var community1 =await db.Communities.AsNoTracking().SingleAsync(Ct);
        community1.Should().BeEquivalentTo(new { Id = community, Name = "Old", Slug = "old" });
        community1.Settings.Should().BeEquivalentTo(new CommunitySettingsData());
        community1.Version.Should().Be(0, "the Version column of the fix round defaults to 0");
        var group1 = await db.Groups.AsNoTracking().SingleAsync(Ct);
        group1.Should().BeEquivalentTo(new { Id = group, CommunityId = community, Name = "Old group" });
        group1.Settings.Should().BeEquivalentTo(new GroupSettingsData { Description = "Old text", BlindOpinions = BlindOpinionsMode.Default, CaseTemplate = null });
        group1.Should().BeEquivalentTo(new { CaseTypes = Array.Empty<string>() }, "W2: a JSON without the key has no case types");
        (await ReadAsync(db, CountOldCasesSql(blind: true))).Should().Be("1");
        (await db.QuestionnaireResponses.CountAsync(Ct)).Should().Be(0);

        await migrator.MigrateAsync(BeforeW1, cancellationToken: Ct);

        (await ReadAsync(db, CountRowsSql("Communities", "communities"))).Should().Be("1");
        (await ReadAsync(db, CountRowsSql("Cases", "cases"))).Should().Be("1");
        (await ReadAsync(db, CountRowsSql("Groups", "groups"))).Should().Be("1");
        (await ReadAsync(db, CountRowsSql("Users", "users"))).Should().Be("1");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // TOKEN2: a token row of TOKEN1 acts as its creator, so the new CreatedById column is filled from AccountId before its foreign key exists;
    // Down takes the column away and keeps the row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToToken2_ExistingTokens_ActAsTheirCreator_AndDownKeepsThem()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Token1, cancellationToken: Ct);
        var user = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "token2owner", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertTokenRow(Guid.CreateVersion7(), user), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        (await ReadAsync(db, TokensActingAsTheirCreatorSql)).Should().Be("1");
        await migrator.MigrateAsync(Token1, cancellationToken: Ct);

        (await ReadAsync(db, CountRowsSql("ApiTokens", "api_tokens"))).Should().Be("1");
        await migrator.MigrateAsync(cancellationToken: Ct);

        (await ReadAsync(db, TokensActingAsTheirCreatorSql)).Should().Be("1");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // PWSET1 adds a property to the settings json only (empty migration): a row saved with the setting on keeps it through Down and Up.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToPwset1_SettingsRow_KeepsTheSettingThroughDownAndUp()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: Ct);
        var settings = SystemSettings.CreateDefaults();
        settings.Update(settings.Settings with { AdminSetsImportedPasswords = true }, DateTimeOffset.UtcNow.AddDays(-1));
        db.Add(settings);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(Token2, cancellationToken: Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);

        (await db.SystemSettings.AsNoTracking().SingleAsync(Ct)).AdminSetsImportedPasswords.Should().BeTrue();
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // STORE1 adds the Drive mapping tables and two properties of the settings json: a settings row from before keeps reading, a row of each table round-trips, and
    // Down drops the tables (the mapping of files in Drive) without touching the settings.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToStore1_SettingsRowKept_MappingRowsRoundTrip_AndDownDropsTheTables()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeStore1, cancellationToken: Ct);
        var settings = SystemSettings.CreateDefaults();
        settings.Update(settings.Settings with { AdminSetsImportedPasswords = true }, DateTimeOffset.UtcNow.AddDays(-1));
        db.Add(settings);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(cancellationToken: Ct);

        var row = await db.SystemSettings.SingleAsync(Ct);
        row.AdminSetsImportedPasswords.Should().BeTrue();
        row.GetStorageProfiles().Should().BeEmpty();
        row.SaveStorageProfile(new StorageProfileData("drive-a", "GoogleDrive", new Dictionary<string, string> { ["rootFolderId"] = "abc" }, "protected", null), ["rootFolderId"], true, DateTimeOffset.UtcNow);
        db.Add(new ExternalBlob { ProfileId = "drive-a", BlobKey = "cases/a/b", FileId = "f1", FolderId = "d1", Name = "x.png", Size = 3, Sha256 = new string('0', 64), CreatedOn = DateTimeOffset.UtcNow });
        db.Add(new ExternalFolder { ProfileId = "drive-a", Kind = ExternalFolder.CaseKind, EntityId = Guid.NewGuid(), FolderId = "d1", ParentFolderId = "p1", Name = "n", SourceName = "n", CreatedOn = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.Set<ExternalBlob>().AsNoTracking().SingleAsync(Ct)).Should().BeEquivalentTo(new { ProfileId = "drive-a", FileId = "f1", Size = 3L });
        (await db.SystemSettings.AsNoTracking().SingleAsync(Ct)).GetStorageProfiles().Should().ContainSingle(p => p.Id == "drive-a");

        await migrator.MigrateAsync(BeforeStore1, cancellationToken: Ct);

        (await db.SystemSettings.AsNoTracking().SingleAsync(Ct)).AdminSetsImportedPasswords.Should().BeTrue("Down keeps the settings row");
        await migrator.MigrateAsync(cancellationToken: Ct);
        (await db.Set<ExternalBlob>().CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // STORE3 adds two tables (the case.json queue and its state): the Drive mapping of STORE1 is untouched, a row of each round-trips, Down drops only the two.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToStore3_DriveMappingKept_CaseJsonRowsRoundTrip_AndDownDropsOnlyTheTwoTables()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeStore3, cancellationToken: Ct);
        db.Add(new ExternalBlob { ProfileId = "drive-a", BlobKey = "cases/a/b", FileId = "f1", FolderId = "d1", Name = "x.png", Size = 3, Sha256 = new string('0', 64), CreatedOn = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(cancellationToken: Ct);

        var caseId = Guid.NewGuid();
        db.Add(new CaseJsonChange { Id = Guid.CreateVersion7(), CaseId = caseId, ChangedOn = DateTimeOffset.UtcNow });
        db.Add(new ExternalCaseJson { ProfileId = "drive-a", CaseId = caseId, WrittenOn = DateTimeOffset.UtcNow, Sha256 = new string('1', 64), SyncAttempts = 2, SyncError = "RateLimited" });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.Set<ExternalBlob>().CountAsync(Ct)).Should().Be(1, "the mapping of STORE1 is untouched");
        (await db.Set<ExternalCaseJson>().AsNoTracking().SingleAsync(Ct)).Should().BeEquivalentTo(new { ProfileId = "drive-a", CaseId = caseId, SyncAttempts = 2, SyncError = "RateLimited" });
        (await db.Set<CaseJsonChange>().CountAsync(c => c.CaseId == caseId, Ct)).Should().Be(1);

        await migrator.MigrateAsync(BeforeStore3, cancellationToken: Ct);

        (await db.Set<ExternalBlob>().CountAsync(Ct)).Should().Be(1, "Down drops only the two new tables");
        await migrator.MigrateAsync(cancellationToken: Ct);
        (await db.Set<CaseJsonChange>().CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // STORE4 adds one table (the originals waiting in the spool); nothing else changes, Down drops only it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToStore4_PendingUploadRowRoundTrips_OneRowPerImage_AndDownDropsOnlyThatTable()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeStore4, cancellationToken: Ct);
        db.Add(new ExternalBlob { ProfileId = "drive-a", BlobKey = "cases/a/b", FileId = "f1", FolderId = "d1", Name = "x.png", Size = 3, Sha256 = new string('0', 64), CreatedOn = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(cancellationToken: Ct);

        var image = Guid.CreateVersion7();
        var created = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        db.Add(new PendingUpload { ImageId = image, CaseId = Guid.NewGuid(), StorageProfileId = "drive-a", BlobKey = "cases/a/b", Size = 3, Sha256 = new string('1', 64), CreatedOn = created, Attempts = 2, NextAttemptOn = created.AddMinutes(2), LastError = "RateLimited" });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.PendingUploads.AsNoTracking().SingleAsync(Ct)).Should().BeEquivalentTo(new { ImageId = image, StorageProfileId = "drive-a", Size = 3L, Attempts = 2, LastError = "RateLimited", CreatedOn = created, FailedOn = (DateTimeOffset?)null });
        db.Add(new PendingUpload { ImageId = image, CaseId = Guid.NewGuid(), StorageProfileId = "drive-a", BlobKey = "cases/a/c", Sha256 = new string('2', 64) });
        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateException>("one row per image");
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(BeforeStore4, cancellationToken: Ct);

        (await db.Set<ExternalBlob>().CountAsync(Ct)).Should().Be(1, "Down drops only the new table");
        await migrator.MigrateAsync(cancellationToken: Ct);
        (await db.PendingUploads.CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }


    // EMAILIN1 adds one table (what became of each message of a mailbox); nothing else changes, Down drops only it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToEmailin1_ImportLogRowRoundTrips_OneRowPerMessageOfAMailbox_AndDownDropsOnlyThatTable()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeEmailin1, cancellationToken: Ct);
        db.Add(new PendingUpload { ImageId = Guid.CreateVersion7(), CaseId = Guid.NewGuid(), StorageProfileId = "drive-a", BlobKey = "cases/a/b", Size = 3, Sha256 = new string('1', 64), CreatedOn = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(cancellationToken: Ct);

        var created = new DateTimeOffset(2026, 11, 30, 11, 0, 0, TimeSpan.Zero);
        var caseId = Guid.CreateVersion7();
        db.Add(new EmailImportLog { Id = Guid.CreateVersion7(), MailboxId = "box-a", MessageKey = new string('a', 64), Sender = "a@example.org", Status = EmailImportStatus.Draft, Reason = "ContentRequired", CaseId = caseId, Attempts = 1, Files = 2, FilesSkipped = 1, CreatedOn = created, ProcessedOn = created.AddSeconds(3) });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.EmailImportLogs.AsNoTracking().SingleAsync(Ct)).Should().BeEquivalentTo(new { MailboxId = "box-a", Sender = "a@example.org", Status = EmailImportStatus.Draft, Reason = "ContentRequired", CaseId = (Guid?)caseId, Files = 2, FilesSkipped = 1, CreatedOn = created, ProcessedOn = (DateTimeOffset?)created.AddSeconds(3) });
        db.Add(new EmailImportLog { Id = Guid.CreateVersion7(), MailboxId = "box-a", MessageKey = new string('a', 64), Status = EmailImportStatus.Published, CreatedOn = created });
        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateException>("one row per message of a mailbox");
        db.ChangeTracker.Clear();
        db.Add(new EmailImportLog { Id = Guid.CreateVersion7(), MailboxId = "box-b", MessageKey = new string('a', 64), Status = EmailImportStatus.Published, CreatedOn = created });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(BeforeEmailin1, cancellationToken: Ct);

        (await db.PendingUploads.CountAsync(Ct)).Should().Be(1, "Down drops only the new table");
        await migrator.MigrateAsync(cancellationToken: Ct);
        (await db.EmailImportLogs.CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // UPLINK1 adds one table (the case upload links, no foreign keys); nothing else changes, Down drops only it. A row for a case that does not exist is accepted: the check is at use time.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToUplink1_UploadLinkRowRoundTrips_HashIsUnique_NoForeignKeys_AndDownDropsOnlyThatTable()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeUplink1, cancellationToken: Ct);
        db.Add(new PendingUpload { ImageId = Guid.CreateVersion7(), CaseId = Guid.NewGuid(), StorageProfileId = "drive-a", BlobKey = "cases/a/b", Size = 3, Sha256 = new string('1', 64), CreatedOn = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(cancellationToken: Ct);

        var created = new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
        var link = iPath.Domain.UploadLinks.UploadLink.Create(Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), new string('a', 64), "ipu_abcdefgh", created, created.AddHours(24));
        db.Add(link);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.UploadLinks.AsNoTracking().SingleAsync(Ct)).Should().BeEquivalentTo(new { link.Id, link.CaseId, link.CreatedById, TokenHash = new string('a', 64), DisplayPrefix = "ipu_abcdefgh", CreatedOn = created, ExpiresOn = created.AddHours(24), LastUsedOn = (DateTimeOffset?)null, RevokedOn = (DateTimeOffset?)null });
        db.Add(iPath.Domain.UploadLinks.UploadLink.Create(Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), new string('a', 64), "ipu_other", created, created.AddHours(24)));
        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateException>("a ticket's hash is unique");
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(BeforeUplink1, cancellationToken: Ct);

        (await db.PendingUploads.CountAsync(Ct)).Should().Be(1, "Down drops only the new table");
        await migrator.MigrateAsync(cancellationToken: Ct);
        (await db.UploadLinks.CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // WSI1: Slide Scan upload (default off) is switched on, by one set-based update, for every community that holds at least one stored Wsi file in a live case of one of its groups. A Wsi only in a
    // removed case or in a trashed draft does not count, a Wsi document without a file row does not count, and a File or an Image does not count. Other settings keep their values; the version moves
    // for the updated communities only (an open admin page then sees a stale version). The migration itself writes nothing else.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToWsi1_SwitchesOnTheCommunitiesThatHoldASlide_AndOnlyThose()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeWsi1, cancellationToken: Ct);
        var owner = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertUser(owner, "wsi1owner", isImported: false), Ct);
        var now = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

        // absent: the JSON has no SlideScanUpload property, as every row stored before this sprint (a community made through the model holds it as false, which is an explicit value).
        async Task<Community> NewCommunityAsync(string name, bool absent = true)
        {
            var community = Community.Create(Guid.CreateVersion7(), new CommunityValues($"Wsi1 {name}", $"Keep {name}", $"wsi1-{name}-{Guid.NewGuid():N}"[..30], null, false), now).Value;
            db.Communities.Add(community);
            await db.SaveChangesAsync(Ct);
            if (absent)
            {
                await TestCommunities.RemoveSlideScanPropertyAsync(db, community.Id, Ct);
            }

            return community;
        }

        async Task<Guid> NewCaseAsync(Community community, Func<Case, Case> change, CaseDocumentKind[] files, bool fileRows = true)
        {
            var group = Group.Create(Guid.CreateVersion7(), community.Id, $"Group {Guid.NewGuid():N}", GroupMembershipMode.Inherit, null, now).Value;
            db.Groups.Add(group);
            var created = Case.Create(Guid.CreateVersion7(), group.Id, owner, new CaseValues("Wsi1 case", "T-1", null, DescriptionFormat.Plain, "Histology", "C44.6", null), now, null, now).Value;
            var @case = change(created);
            db.Cases.Add(@case);
            for (var sort = 0; sort < files.Length; sort++)
            {
                var kind = files[sort];
                var document = CaseDocument.StoredFile(kind, Guid.CreateVersion7(), @case.Id, null, sort, null).Value;
                db.CaseDocuments.Add(document);
                if (fileRows)
                {
                    db.CaseImages.Add(kind == CaseDocumentKind.Image
                        ? CaseImage.Create(document.Id, @case.Id, "a.png", "image/png", 3, "local", CaseImage.BlobKeyFor(@case.Id, document.Id), new string('0', 64)).Value
                        : CaseImage.CreateFile(document.Id, @case.Id, "f.bin", "application/zip", 3, "local", CaseImage.BlobKeyFor(@case.Id, document.Id), new string('0', 64)).Value);
                }
            }

            await db.SaveChangesAsync(Ct);
            return @case.Id;
        }

        Case Published(Case c) { c.Publish(now); return c; }
        Case Draft(Case c) => c;
        Case Removed(Case c) { c.Publish(now); c.Remove("Test removal", now); return c; }
        Case Trashed(Case c) { c.MoveToTrash(1, now); return c; }

        var withSlide = await NewCommunityAsync("slide");
        await NewCaseAsync(withSlide, Published, [CaseDocumentKind.Image, CaseDocumentKind.Wsi]);
        var withSlideInADraft = await NewCommunityAsync("draft");
        await NewCaseAsync(withSlideInADraft, Draft, [CaseDocumentKind.Wsi]);
        var withSlideInSecondGroup = await NewCommunityAsync("second");
        await NewCaseAsync(withSlideInSecondGroup, Published, [CaseDocumentKind.Image]);
        await NewCaseAsync(withSlideInSecondGroup, Published, [CaseDocumentKind.Wsi]);
        var withoutSlide = await NewCommunityAsync("none");
        await NewCaseAsync(withoutSlide, Published, [CaseDocumentKind.Image, CaseDocumentKind.File]);
        var onlyRemoved = await NewCommunityAsync("removed");
        await NewCaseAsync(onlyRemoved, Removed, [CaseDocumentKind.Wsi]);
        var onlyTrashed = await NewCommunityAsync("trashed");
        await NewCaseAsync(onlyTrashed, Trashed, [CaseDocumentKind.Wsi]);
        var explicitOff = await NewCommunityAsync("explicit", absent: false);
        await NewCaseAsync(explicitOff, Published, [CaseDocumentKind.Wsi]);
        var withoutFileRow = await NewCommunityAsync("norow");
        await NewCaseAsync(withoutFileRow, Published, [CaseDocumentKind.Wsi], fileRows: false);
        var empty = await NewCommunityAsync("empty");
        db.ChangeTracker.Clear();
        var before = await db.Communities.AsNoTracking().ToDictionaryAsync(c => c.Id, Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var after = await db.Communities.AsNoTracking().ToDictionaryAsync(c => c.Id, Ct);
        foreach (var on in new[] { withSlide, withSlideInADraft, withSlideInSecondGroup })
        {
            after[on.Id].SlideScanUpload.Should().BeTrue($"{on.Name} holds a slide");
            after[on.Id].Version.Should().Be(before[on.Id].Version + 1, "the version moves like any settings save");
        }

        foreach (var off in new[] { withoutSlide, onlyRemoved, onlyTrashed, withoutFileRow, empty, explicitOff })
        {
            after[off.Id].SlideScanUpload.Should().BeFalse($"{off.Name} holds no live slide");
            after[off.Id].Version.Should().Be(before[off.Id].Version);
        }

        foreach (var community in after.Values)
        {
            community.Settings.Should().BeEquivalentTo(before[community.Id].Settings with { SlideScanUpload = community.SlideScanUpload }, "no other setting changed");
            community.Description.Should().Be(before[community.Id].Description);
        }

        (await db.Groups.AsNoTracking().CountAsync(g => g.Settings.SlideScanUpload != null, Ct)).Should().Be(0, "no group gets its own value");
        await migrator.MigrateAsync(BeforeWsi1, cancellationToken: Ct);
        (await db.Communities.AsNoTracking().CountAsync(c => c.Settings.SlideScanUpload, Ct)).Should().Be(3, "Down keeps the settings");
        await migrator.MigrateAsync(cancellationToken: Ct);
        var again = await db.Communities.AsNoTracking().ToDictionaryAsync(c => c.Id, Ct);
        again.Values.Should().OnlyContain(c => c.Version == after[c.Id].Version && c.SlideScanUpload == after[c.Id].SlideScanUpload, "a second run changes nothing: only an absent property is touched, so the explicit off of a community that holds a slide survives too");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    protected abstract string BeforeWsi1 { get; }

    protected abstract string BeforeUplink1 { get; }

    protected abstract string BeforeEmailin1 { get; }

    protected abstract string BeforeStore4 { get; }

    protected abstract string BeforeStore3 { get; }

    protected abstract string BeforeCgrace1 { get; }

    protected abstract string BeforeToken3 { get; }

    protected abstract string BeforeStore1 { get; }

    protected abstract string Token2 { get; }

    protected abstract string Pwset1 { get; }

    // ADMIN2FA1 adds the UserTwoFactors table only: an account that exists before gets no row, a row round-trips, and Down drops the table
    // (the secret and the recovery codes) without touching the account.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToAdmin2fa1_ExistingAccountHasNoRow_ARowRoundTrips_AndDownKeepsTheAccount()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Pwset1, cancellationToken: Ct);
        var user = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "tfaowner", isImported: false), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        (await db.UserTwoFactors.CountAsync(Ct)).Should().Be(0);
        var row = UserTwoFactor.Create(user);
        row.StartSetup("protected", DateTimeOffset.UtcNow);
        row.Enable(7, UserTwoFactor.NewRecoveryCodes().Hashes, DateTimeOffset.UtcNow);
        db.Add(row);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.UserTwoFactors.AsNoTracking().SingleAsync(Ct)).Should().BeEquivalentTo(new { Id = user, ProtectedSecret = "protected", LastUsedStep = 7L });

        await migrator.MigrateAsync(Pwset1, cancellationToken: Ct);

        (await ReadAsync(db, CountRowsSql("Users", "users"))).Should().Be("1");
        await migrator.MigrateAsync(cancellationToken: Ct);
        (await db.UserTwoFactors.CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // TASK1a adds the TaskAssignments table; the three group settings live in the settings JSON (a group stored before reads with the defaults).
    // A row round-trips, at most one open task of one type per case is held by the database, a deleted assignee takes the task, a deleted assigner
    // leaves it; Down drops the table only.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToTask1a_OldGroupReadsWithTheDefaults_ARowRoundTrips_OneOpenPerCase_AndDownKeepsTheRest()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Admin2fa1, cancellationToken: Ct);
        var owner = Guid.CreateVersion7();
        var assignee = Guid.CreateVersion7();
        var moderator = Guid.CreateVersion7();
        foreach (var (id, name) in new[] { (owner, "task1aowner"), (assignee, "task1aassignee"), (moderator, "task1amoderator") })
        {
            await db.Database.ExecuteSqlRawAsync(InsertUser(id, name, isImported: false), Ct);
        }

        await migrator.MigrateAsync(cancellationToken: Ct);

        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var community = Community.Create(Guid.CreateVersion7(), new CommunityValues("Task1a community", null, "task1a-community", null, false), now).Value;
        var group = Group.Create(Guid.CreateVersion7(), community.Id, "Task1a group", GroupMembershipMode.Own, null, now).Value;
        var @case = Case.Create(Guid.CreateVersion7(), group.Id, owner, new CaseValues("Task1a case", "T-1", null, DescriptionFormat.Plain, "Histology", "C44.6", null), now, null, now).Value;
        db.Communities.Add(community);
        db.Groups.Add(group);
        db.Cases.Add(@case);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        var read = await db.Groups.AsNoTracking().SingleAsync(Ct);
        (read.TaskStrategy, read.TaskTimeoutHours, read.TaskMaxAttempts).Should().Be((null, null, null));
        TaskSettings.Strategy(read.TaskStrategy, null).Should().Be(AssignmentStrategy.None);

        var open = TaskAssignment.Propose(Guid.CreateVersion7(), @case.Id, TaskType.DiagnosticReview, assignee, moderator, "A note", now.AddDays(1), now);
        open.Apply(TaskAction.Accept, assignee, null, now.AddHours(1));
        db.TaskAssignments.Add(open);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.TaskAssignments.AsNoTracking().SingleAsync(Ct)).Should().BeEquivalentTo(new
        {
            open.Id,
            CaseId = @case.Id,
            AssigneeId = assignee,
            AssignerId = (Guid?)moderator,
            Type = TaskType.DiagnosticReview,
            Mode = TaskMode.Moderator,
            State = TaskState.Accepted,
            Note = "A note",
            Attempt = 1,
            Version = 1,
        });

        // The unique index: a second open task of the same type fails, another type or a closed one does not.
        db.TaskAssignments.Add(TaskAssignment.Propose(Guid.CreateVersion7(), @case.Id, TaskType.DiagnosticReview, moderator, owner, null, null, now));
        var second = () => db.SaveChangesAsync(Ct);
        await second.Should().ThrowAsync<DbUpdateException>();
        db.ChangeTracker.Clear();
        var closed = TaskAssignment.Propose(Guid.CreateVersion7(), @case.Id, TaskType.DiagnosticReview, moderator, owner, null, null, now);
        closed.Apply(TaskAction.Decline, moderator, null, now);
        db.TaskAssignments.Add(closed);
        db.TaskAssignments.Add(TaskAssignment.Take(Guid.CreateVersion7(), @case.Id, TaskType.FollowUp, owner, null, now));
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.TaskAssignments.CountAsync(Ct)).Should().Be(3);

        // A deleted assigner leaves the task without one; a deleted assignee takes it along.
        db.Remove(await db.Users.SingleAsync(u => u.Id == moderator, Ct));
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.TaskAssignments.AsNoTracking().SingleAsync(t => t.Id == open.Id, Ct)).AssignerId.Should().BeNull();
        db.Remove(await db.Users.SingleAsync(u => u.Id == assignee, Ct));
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        (await db.TaskAssignments.AsNoTracking().AnyAsync(t => t.Id == open.Id, Ct)).Should().BeFalse();

        await migrator.MigrateAsync(Admin2fa1, cancellationToken: Ct);

        (await db.Database.GetAppliedMigrationsAsync(Ct)).Last().Should().Be(Admin2fa1);
        (await ReadAsync(db, CountRowsSql("Cases", "cases"))).Should().Be("1");
        (await ReadAsync(db, CountRowsSql("Groups", "groups"))).Should().Be("1");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    protected abstract string Admin2fa1 { get; }

    // K1a (the import owner's condition 2): the migration gives every existing comment the one default rule, Comment, or Note when it is on a
    // document (Comment.DefaultType, the rule Comment.Import uses), in SQL, so no other column of any row changes (ModifiedOn included: a
    // changed ModifiedOn would freeze every imported comment on the next re-import). The rows are written at the new schema, the schema is
    // taken back before the K1a migrations (which drops the columns) and forward again, so the backfill runs on populated data.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToK1a_PopulatedComments_GetTheDefaultRule_NoOtherColumnChanges_AndTheRemovalColumnsAreEmpty()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: Ct);
        var now = DateTimeOffset.UtcNow.AddDays(-3);
        var user = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "k1aowner", isImported: false), Ct);
        var community = Community.Create(Guid.CreateVersion7(), new CommunityValues("K1a migration", null, $"k1a-{Guid.NewGuid():N}"[..20], null, false), now).Value;
        var group = Group.Create(Guid.CreateVersion7(), community.Id, "K1a group", GroupMembershipMode.Own, null, now).Value;
        var @case = Case.Create(Guid.CreateVersion7(), group.Id, user, new CaseValues("K1a case", null, null, DescriptionFormat.Plain, null, null), now, null, now).Value;
        var image = CaseDocument.Image(Guid.CreateVersion7(), @case.Id, null, 0, null).Value;
        db.AddRange(community, group, @case, image);
        await db.SaveChangesAsync(Ct);
        var comments = new[]
        {
            Comment.Post(Guid.CreateVersion7(), @case.Id, null, user, "On the case.", now, TimeSpan.Zero).Value,
            Comment.Post(Guid.CreateVersion7(), @case.Id, image.Id, user, "On the image.", now, TimeSpan.Zero, CommentType.Note).Value,
            Comment.Post(Guid.CreateVersion7(), @case.Id, null, user, "An assessment.", now, TimeSpan.Zero, CommentType.FinalAssessment).Value,
            Comment.Import(Guid.CreateVersion7(), @case.Id, null, user, "Imported on the case.", now, "final", 1, 910_001, now).Value,
            Comment.Import(Guid.CreateVersion7(), @case.Id, image.Id, user, "Imported on the image.", now, null, null, 910_002, now).Value,
        };
        db.Comments.AddRange(comments);
        await db.SaveChangesAsync(Ct);
        var importedTypes = (await db.Comments.AsNoTracking().Where(c => c.LegacyId != null).OrderBy(c => c.LegacyId).Select(c => c.Type).ToListAsync(Ct));
        var before = await OtherColumnsAsync(db);

        await migrator.MigrateAsync(BeforeK1a, cancellationToken: Ct);
        await migrator.MigrateAsync(BeforeMeta1, cancellationToken: Ct);

        (await OtherColumnsAsync(db)).Should().BeEquivalentTo(before, options => options.WithStrictOrdering());
        // The columns named here only: the schema is taken back below the VIEW1 column, which the entity would still select.
        var after = await db.Comments.AsNoTracking().OrderBy(c => c.PostedOn).ThenBy(c => c.LegacyId)
            .Select(c => new { c.DocumentId, c.Type, c.LegacyId, c.RemovedOn, c.RemovedBy })
            .ToListAsync(Ct);
        after.Should().OnlyContain(c => c.Type == Comment.DefaultType(c.DocumentId), "the migration's SQL and Comment.DefaultType are one rule");
        after.Where(c => c.LegacyId != null).OrderBy(c => c.LegacyId).Select(c => c.Type).Should().Equal(importedTypes, "Comment.Import and the migration agree for the same inputs");
        after.Should().OnlyContain(c => c.RemovedOn == null && c.RemovedBy == null);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // K1b (the import owner's condition 1): the new comment columns are nullable and additive. Populated comments (own and imported, a tombstone)
    // keep every other column through the migration and read a null code; nothing is written to the new table.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToK1b_PopulatedComments_KeepEveryColumn_NullMorphologyCode()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: Ct);
        var now = DateTimeOffset.UtcNow.AddDays(-3);
        var user = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "k1bowner", isImported: false), Ct);
        var community = Community.Create(Guid.CreateVersion7(), new CommunityValues("K1b migration", null, $"k1b-{Guid.NewGuid():N}"[..20], null, false), now).Value;
        var group = Group.Create(Guid.CreateVersion7(), community.Id, "K1b group", GroupMembershipMode.Own, null, now).Value;
        var @case = Case.Create(Guid.CreateVersion7(), group.Id, user, new CaseValues("K1b case", null, null, DescriptionFormat.Plain, null, null), now, null, now).Value;
        db.AddRange(community, group, @case);
        await db.SaveChangesAsync(Ct);
        var removed = Comment.Post(Guid.CreateVersion7(), @case.Id, null, user, "Gone.", now, TimeSpan.Zero).Value;
        removed.Remove(CommentRemover.Manager, now);
        db.Comments.AddRange(
            Comment.Post(Guid.CreateVersion7(), @case.Id, null, user, "On the case.", now, TimeSpan.Zero).Value,
            Comment.Import(Guid.CreateVersion7(), @case.Id, null, user, "Imported.", now, null, 1, 920_001, now).Value,
            removed);
        await db.SaveChangesAsync(Ct);
        var before = await OtherColumnsAsync(db);

        await migrator.MigrateAsync(BeforeK1b, cancellationToken: Ct);
        await migrator.MigrateAsync(BeforeMeta1, cancellationToken: Ct);

        (await OtherColumnsAsync(db)).Should().BeEquivalentTo(before, options => options.WithStrictOrdering());
        (await db.Comments.AsNoTracking().Select(c => c.MorphologyCode).ToListAsync(Ct)).Should().OnlyContain(code => code == null);
        (await db.CommentResponses.CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // CGRACE1: the comments' notification marker. Every comment that exists when the migration runs counts as told (nothing old is sent: no backfill of
    // notifications), the other columns are untouched, an imported comment carries the marker from the import on, and Down drops only the column.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToCgrace1_ExistingComments_CountAsTold_OtherColumnsKept_AndDownKeepsTheRows()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: Ct);
        var now = DateTimeOffset.UtcNow.AddDays(-3);
        var user = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "cgrace1owner", isImported: false), Ct);
        var community = Community.Create(Guid.CreateVersion7(), new CommunityValues("Cgrace1 migration", null, $"cg1-{Guid.NewGuid():N}"[..20], null, false), now).Value;
        var group = Group.Create(Guid.CreateVersion7(), community.Id, "Cgrace1 group", GroupMembershipMode.Own, null, now).Value;
        var @case = Case.Create(Guid.CreateVersion7(), group.Id, user, new CaseValues("Cgrace1 case", null, null, DescriptionFormat.Plain, null, null), now, null, now).Value;
        db.AddRange(community, group, @case);
        await db.SaveChangesAsync(Ct);
        var pending = Comment.Post(Guid.CreateVersion7(), @case.Id, null, user, "Still in its grace time.", now, TimeSpan.FromMinutes(15)).Value;
        var imported = Comment.Import(Guid.CreateVersion7(), @case.Id, null, user, "Imported.", now, null, 1, 930_001, now).Value;
        imported.NotifiedOn.Should().NotBeNull("an imported comment never notifies");
        pending.NotifiedOn.Should().BeNull("a comment posted by a user waits for its grace time");
        db.Comments.AddRange(pending, imported);
        await db.SaveChangesAsync(Ct);
        var before = await OtherColumnsAsync(db);

        await migrator.MigrateAsync(BeforeCgrace1, cancellationToken: Ct);
        (await OtherColumnsAsync(db)).Should().BeEquivalentTo(before, options => options.WithStrictOrdering(), "Down drops only the new column");
        await migrator.MigrateAsync(cancellationToken: Ct);

        (await OtherColumnsAsync(db)).Should().BeEquivalentTo(before, options => options.WithStrictOrdering());
        var rows = await db.Comments.AsNoTracking().Select(c => new { c.Id, c.NotifiedOn, c.EditableUntil }).ToListAsync(Ct);
        rows.Should().HaveCount(2).And.OnlyContain(c => c.NotifiedOn == c.EditableUntil, "every comment that existed counts as told, so the job finds none");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // TOKEN3 adds the use counters of the API tokens (one row per token and day, unique on both): a row round-trips, a second row for the same token and day
    // is refused by the key, deleting the token takes its rows along, and Down drops only the new table and keeps the token.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToToken3_UsageRowsRoundTrip_UniquePerTokenAndDay_AndDownKeepsTheTokens()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: Ct);
        var user = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "token3owner", isImported: false), Ct);
        var (_, hash) = BearerTokens.Generate(ApiTokenFormat.Prefix);
        var token = ApiToken.Create(Guid.CreateVersion7(), user, user, "Script", hash, "ipt_abcdefgh", ["questionnaires:read"], DateTimeOffset.UtcNow, null);
        var other = ApiToken.Create(Guid.CreateVersion7(), user, user, "Other", BearerTokens.Generate(ApiTokenFormat.Prefix).Hash, "ipt_ijklmnop", ["questionnaires:read"], DateTimeOffset.UtcNow, null);
        var day = new DateOnly(2026, 11, 30);
        db.ApiTokens.AddRange(token, other);
        db.ApiTokenUsage.AddRange(
            new ApiTokenUsageDay { TokenId = token.Id, Day = day, Reads = 5, Writes = 2, Refused = 1 },
            new ApiTokenUsageDay { TokenId = other.Id, Day = day, Reads = 1 });
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        (await db.ApiTokenUsage.AsNoTracking().SingleAsync(u => u.TokenId == token.Id, Ct)).Should().BeEquivalentTo(new { Day = day, Reads = 5, Writes = 2, Refused = 1 });
        db.ApiTokenUsage.Add(new ApiTokenUsageDay { TokenId = token.Id, Day = day, Reads = 9 });
        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateException>("one row per token and day");
        db.ChangeTracker.Clear();
        (await db.ApiTokens.Where(t => t.Id == other.Id).ExecuteDeleteAsync(Ct)).Should().Be(1);
        (await db.ApiTokenUsage.CountAsync(Ct)).Should().Be(1, "the rows of a deleted token go with it");

        await migrator.MigrateAsync(BeforeToken3, cancellationToken: Ct);

        (await db.ApiTokens.CountAsync(Ct)).Should().Be(1, "Down drops only the use table");
        await migrator.MigrateAsync(cancellationToken: Ct);
        (await db.ApiTokenUsage.CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    private static async Task<List<string>> OtherColumnsAsync(AppDbContext db) =>
        (await db.Comments.AsNoTracking()
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.CaseId, c.DocumentId, c.AuthorId, c.Text, c.PostedOn, c.EditableUntil, c.LockedAt, c.LegacyType, c.LegacyStatus, c.LegacyId, c.ImportedOn, c.CreatedOn, c.CreatedBy, c.ModifiedOn, c.ModifiedBy })
            .ToListAsync(Ct))
        .Select(c => c.ToString()!)
        .ToList();

    // FX1: META1 drops the old content columns without moving data, so it refuses to run on a database that holds any, and the
    // refusal leaves the database as it was.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToMeta1_DatabaseWithACase_FailsWithTheMessage_AndChangesNothing()
    {
        factory.SkipIfUnavailable();
        await using var db = await NewMigratedToMeta1PredecessorAsync();
        var (user, community, group) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "meta1owner", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunity(community), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertGroupWithSettings(community, group, "{}"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCase(group, user, Guid.CreateVersion7(), blind: false), Ct);

        await AssertMeta1RefusesAsync(db);

        (await ReadAsync(db, CountOldCasesSql(blind: false))).Should().Be("1", "the old content columns are still there, with their row");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Description")]
    [InlineData("PortalText")]
    [InlineData("AcceptsRegistrations")]
    [InlineData("FoldersAllowed")]
    public async Task MigrateToMeta1_CommunityWithAValueInADroppedColumn_FailsWithTheMessage_AndChangesNothing(string column)
    {
        factory.SkipIfUnavailable();
        await using var db = await NewMigratedToMeta1PredecessorAsync();
        var community = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertCommunity(community), Ct);
        await db.Database.ExecuteSqlRawAsync(SetCommunityColumn(community, column), Ct);

        await AssertMeta1RefusesAsync(db);

        (await ReadAsync(db, CountRowsSql("Communities", "communities"))).Should().Be("1");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // A community row that carries only defaults loses nothing, so a database with such rows (and users, groups) still migrates.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToMeta1_DefaultCommunitiesAndNoCases_Migrates()
    {
        factory.SkipIfUnavailable();
        await using var db = await NewMigratedToMeta1PredecessorAsync();
        var (user, community, group) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "meta1plain", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunity(community), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertGroupWithSettings(community, group, "{}"), Ct);

        await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);

        (await db.Database.GetPendingMigrationsAsync(Ct)).Should().BeEmpty();
        (await db.Communities.AsNoTracking().SingleAsync(Ct)).Id.Should().Be(community);
        (await db.Cases.CountAsync(Ct)).Should().Be(0);
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // The refusal comes on every attempt, not only the first (Sqlite keeps its guard objects per connection).
    private async Task AssertMeta1RefusesAsync(AppDbContext db)
    {
        var migrator = db.GetService<IMigrator>();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var migrate = () => migrator.MigrateAsync(cancellationToken: Ct);
            await migrate.Should().ThrowAsync<Exception>().WithMessage("*This database predates META1 (content columns moved into JSON): recreate it, see docs/first-real-import.md*");
        }

        (await db.Database.GetAppliedMigrationsAsync(Ct)).Last().Should().Be(BeforeMeta1, "the failed migration is rolled back, not half applied");
    }

    private async Task<AppDbContext> NewMigratedToMeta1PredecessorAsync()
    {
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        await db.GetService<IMigrator>().MigrateAsync(BeforeMeta1, cancellationToken: Ct);
        return db;
    }

    protected abstract string BeforeMeta1 { get; }

    protected abstract string CountOldCasesSql(bool blind);

    protected abstract string DocumentRowsSql { get; }

    protected abstract string SetCommunityColumn(Guid communityId, string column);

    protected abstract string BeforeK1a { get; }

    protected abstract string BeforeK1b { get; }

    // S1: the system settings row that exists before S1 keeps its default community; the new settings column reads as the defaults ({}),
    // and the profile and system settings tokens need no column. The schema is taken back to before S1 (which drops the column) and
    // forward again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToS1_ExistingSystemSettingsRow_KeepsTheDefaultCommunity_AndReadsTheNewSettingsAsDefaults()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: Ct);
        var now = DateTimeOffset.UtcNow.AddDays(-3);
        var community = Community.Create(Guid.CreateVersion7(), new CommunityValues("S1 migration", null, $"s1-{Guid.NewGuid():N}"[..20], null, false), now).Value;
        var settings = SystemSettings.CreateDefaults();
        settings.SetDefaultCommunity(community.Id, now);
        db.Add(community);
        await db.SaveChangesAsync(Ct);
        db.Add(settings);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(BeforeS1, cancellationToken: Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);

        var row = await db.SystemSettings.AsNoTracking().SingleAsync(Ct);
        row.DefaultCommunityId.Should().Be(community.Id);
        (row.DraftRetentionDays, row.EventLogRetentionDays, row.ReadOnly, row.ContactAddress, row.ActiveLanguages).Should().Be((30, 365, false, null, null));
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // IMG1 adds the import status of an image: rows without an original (the import's placeholders) start as NotChecked and wait
    // for the check pass, every other row stays null; the column is indexed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToImg1_PlaceholderRows_AreNotChecked_OtherRowsHaveNoStatus()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeImg1, cancellationToken: Ct);
        var (placeholder, stored) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.OpenConnectionAsync(Ct);
        await db.Database.ExecuteSqlRawAsync(DisableForeignKeys, Ct);
        await db.Database.ExecuteSqlRawAsync(InsertBareImage(placeholder, hasOriginal: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertBareImage(stored, hasOriginal: true), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        (await ReadAsync(db, ImportStatusSql(placeholder))).Should().Be("NotChecked");
        (await ReadAsync(db, ImportStatusSql(stored))).Should().Be("none");
        (await ReadAsync(db, ImportStatusIndexCountSql)).Should().Be("1");
        await db.Database.CloseConnectionAsync();
        await db.Database.EnsureDeletedAsync(Ct);
    }

    protected abstract string BeforeImg1 { get; }

    protected abstract string DisableForeignKeys { get; }

    protected abstract string InsertBareImage(Guid id, bool hasOriginal);

    protected abstract string ImportStatusSql(Guid id);

    protected abstract string ImportStatusIndexCountSql { get; }

    protected abstract string BeforeS1 { get; }


    // Q2 renames the text modes: PlainList is the answer list, the two case-description modes (never built) become Template; every
    // row gets an empty template list, so it reads back. Checked up to QPREV2, which later switches the answer list to Summary.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToQ2_OldTextModes_BecomeAnswerListOrTemplateWithNoTemplates()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeQ2, cancellationToken: Ct);
        var rows = new Dictionary<Guid, (string Old, QuestionnaireTextMode New)>
        {
            [Guid.CreateVersion7()] = ("PlainList", QuestionnaireTextMode.AnswerList),
            [Guid.CreateVersion7()] = ("CaseDescriptionCompact", QuestionnaireTextMode.Template),
            [Guid.CreateVersion7()] = ("CaseDescriptionExpanded", QuestionnaireTextMode.Template),
        };
        foreach (var (id, (old, _)) in rows)
        {
            await db.Database.ExecuteSqlRawAsync(InsertQ1Questionnaire(id, old), Ct);
        }

        await migrator.MigrateAsync(BeforeQprev2, cancellationToken: Ct);

        var settings = await db.Questionnaires.AsNoTracking().ToDictionaryAsync(q => q.Id, q => q.Settings, Ct);
        settings.Should().HaveCount(3);
        foreach (var (id, (_, mode)) in rows)
        {
            settings[id].TextMode.Should().Be(mode);
            settings[id].Templates.Should().BeEmpty();
            settings[id].BodySites.Should().Equal("C77");
        }

        (await db.Questionnaires.AsNoTracking().ToListAsync(Ct)).Should().OnlyContain(q => q.SortOrder == 0, "W2: a JSON without the key sorts as 0");

        await db.Database.EnsureDeletedAsync(Ct);
    }

    // CTPL1 adds one column to Questionnaires: an existing form has no additional usage, is offered for its main usage only, and Down drops
    // the column without touching the row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToCtpl1_ExistingQuestionnaire_HasNoAdditionalUsage_OfferedForItsMainUsageOnly_AndDownKeepsTheRow()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeCtpl1, cancellationToken: Ct);
        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertQ1Questionnaire(id, "AnswerList"), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var row = await db.Questionnaires.AsNoTracking().SingleAsync(q => q.Id == id, Ct);
        row.AlsoUsages.Should().BeEmpty();
        row.Usage.Should().Be(QuestionnaireUsage.CaseDescription);
        (await db.Questionnaires.AsNoTracking().Where(Questionnaire.Offering(QuestionnaireUsage.CaseDescription)).CountAsync(q => q.Id == id, Ct)).Should().Be(1);
        (await db.Questionnaires.AsNoTracking().Where(Questionnaire.Offering(QuestionnaireUsage.Annotation)).CountAsync(q => q.Id == id, Ct)).Should().Be(0);

        await migrator.MigrateAsync(BeforeCtpl1, cancellationToken: Ct);

        (await ReadAsync(db, CountRowsSql("Questionnaires", "questionnaires"))).Should().Be("1");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    protected abstract string BeforeCtpl1 { get; }

    // QPREV2 is data only: a questionnaire on the answer list gets the text mode Summary; Template and Summary rows and the rest of the
    // settings stay as they are; applying it again (Down is empty, then Up) changes nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToQprev2_AnswerListBecomesSummary_OthersStay_AndAgainChangesNothing()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeQprev2, cancellationToken: Ct);
        var rows = new Dictionary<Guid, (string Old, QuestionnaireTextMode New)>
        {
            [Guid.CreateVersion7()] = ("AnswerList", QuestionnaireTextMode.Summary),
            [Guid.CreateVersion7()] = ("AnswerList", QuestionnaireTextMode.Summary),
            [Guid.CreateVersion7()] = ("Template", QuestionnaireTextMode.Template),
            [Guid.CreateVersion7()] = ("Summary", QuestionnaireTextMode.Summary),
        };
        foreach (var (id, (old, _)) in rows)
        {
            await db.Database.ExecuteSqlRawAsync(InsertQ1Questionnaire(id, old), Ct);
        }

        await migrator.MigrateAsync(cancellationToken: Ct);

        async Task AssertAfterAsync()
        {
            var settings = await db.Questionnaires.AsNoTracking().ToDictionaryAsync(q => q.Id, q => q.Settings, Ct);
            settings.Should().HaveCount(4);
            foreach (var (id, (_, mode)) in rows)
            {
                settings[id].TextMode.Should().Be(mode);
                settings[id].BodySites.Should().Equal("C77");
            }
        }

        await AssertAfterAsync();

        await migrator.MigrateAsync(BeforeQprev2, cancellationToken: Ct);
        await migrator.MigrateAsync(cancellationToken: Ct);

        await AssertAfterAsync();
        await db.Database.EnsureDeletedAsync(Ct);
    }

    protected abstract string BeforeQprev2 { get; }

    // N1a adds the Notifications table only. A profile stored before (its json without InAppMessagesBlocked) reads back as
    // "messages allowed" with every field as it was (rule P1); a published case keeps its row; Down drops the table only.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToN1a_OldProfileJson_ReadsAsMessagesAllowed_AndDownKeepsTheRows()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeN1a, cancellationToken: Ct);
        var (user, community, group, @case) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "n1aowner", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertProfileJson(user, "{\"FirstName\":\"Anna\",\"FamilyName\":\"Muster\",\"City\":\"Testville\",\"IsConsultant\":true}"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunityRow(community, "Old", "old"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertGroupWithSettings(community, group, "{}"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCase(group, user, @case, blind: false), Ct);

        await migrator.MigrateAsync(BeforeMeta1, cancellationToken: Ct);

        var profile = await db.UserProfiles.AsNoTracking().SingleAsync(Ct);
        profile.Should().BeEquivalentTo(new { Id = user, FirstName = "Anna", FamilyName = "Muster", City = "Testville", IsConsultant = true, InAppMessagesBlocked = false });
        (await db.Notifications.CountAsync(Ct)).Should().Be(0);
        (await ReadAsync(db, CountOldCasesSql(blind: false))).Should().Be("1");

        await migrator.MigrateAsync(BeforeN1a, cancellationToken: Ct);

        (await ReadAsync(db, CountRowsSql("UserProfiles", "user_profiles"))).Should().Be("1");
        (await ReadAsync(db, CountRowsSql("Cases", "cases"))).Should().Be("1");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // NOTIF1 adds the GroupSubscriptions table; the default filter lives inside the profile's JSON, so a profile stored before reads back with an empty
    // filter and every other field as it was. A row survives a round trip (sources, own filter, summary start); Down drops the table only.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToNotif1_OldProfileJsonReadsWithAnEmptyFilter_ARowRoundTrips_AndDownKeepsTheRows()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeNotif1, cancellationToken: Ct);
        var user = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(InsertUser(user, "notif1user", isImported: false), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertProfileJson(user, "{\"FirstName\":\"Anna\",\"FamilyName\":\"Muster\",\"InAppMessagesBlocked\":true}"), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var community = Community.Create(Guid.CreateVersion7(), new CommunityValues("Notif1 community", null, "notif1-community", null, false), now).Value;
        var groupEntity = Group.Create(Guid.CreateVersion7(), community.Id, "Notif1 group", GroupMembershipMode.Own, null, now).Value;
        var group = groupEntity.Id;
        db.Communities.Add(community);
        db.Groups.Add(groupEntity);
        await db.SaveChangesAsync(Ct);

        var profile = await db.UserProfiles.AsNoTracking().SingleAsync(Ct);
        profile.Should().BeEquivalentTo(new { Id = user, FirstName = "Anna", FamilyName = "Muster", InAppMessagesBlocked = true });
        profile.NotificationBodySites.Should().BeEmpty();
        var since = now;
        var row = GroupSubscription.Create(Guid.CreateVersion7(), user, group);
        row.Apply(NotificationSources.CommentOnAnyCase, false, ["C34.1", "C18"], [], true, since);
        db.GroupSubscriptions.Add(row);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        var read = await db.GroupSubscriptions.AsNoTracking().SingleAsync(Ct);
        read.Should().BeEquivalentTo(new { UserId = user, GroupId = group, Sources = NotificationSources.CommentOnAnyCase, UseProfileFilter = false, DailySummary = true, SummarySince = (DateTimeOffset?)since });
        read.FilterCodes.Should().Equal("C34.1", "C18");

        await migrator.MigrateAsync(BeforeNotif1, cancellationToken: Ct);

        (await db.Database.GetAppliedMigrationsAsync(Ct)).Last().Should().Be(BeforeNotif1);
        (await ReadAsync(db, CountRowsSql("UserProfiles", "user_profiles"))).Should().Be("1");
        (await ReadAsync(db, CountRowsSql("Groups", "groups"))).Should().Be("1");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    // QCOMM1 adds two nullable columns to the community links (the community's own text mode and templates). A link stored before reads as null (the
    // global setting applies, so the effective text is the questionnaire's); Down drops the columns and keeps the row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MigrateToQcomm1_OldCommunityLink_ReadsWithoutOwnText_AndDownKeepsTheRow()
    {
        factory.SkipIfUnavailable();
        var connectionString = await NewDatabaseAsync();
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseIPathDatabase(factory.Backend.Database.Provider, connectionString);
        await using var db = new AppDbContext(builder.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeQcomm1, cancellationToken: Ct);
        var (community, questionnaire, link) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await db.Database.ExecuteSqlRawAsync(InsertQcomm1Community(community), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertQ1Questionnaire(questionnaire, "Summary"), Ct);
        await db.Database.ExecuteSqlRawAsync(InsertCommunityLinkRow(link, community, questionnaire), Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var row = await db.CommunityQuestionnaireLinks.AsNoTracking().SingleAsync(l => l.Id == link, Ct);
        row.TextMode.Should().BeNull();
        row.Templates.Should().BeNull();
        var form = await db.Questionnaires.AsNoTracking().SingleAsync(q => q.Id == questionnaire, Ct);
        QuestionnaireText.EffectiveText(form, row).TextMode.Should().Be(QuestionnaireTextMode.Summary);

        await migrator.MigrateAsync(BeforeQcomm1, cancellationToken: Ct);

        (await ReadAsync(db, CountRowsSql("CommunityQuestionnaireLinks", "community_questionnaire_links"))).Should().Be("1");
        await db.Database.EnsureDeletedAsync(Ct);
    }

    protected abstract string BeforeQcomm1 { get; }

    protected abstract string InsertCommunityLinkRow(Guid id, Guid communityId, Guid questionnaireId);

    // A community row as the schema just before QCOMM1 has it (settings in the JSON column).
    protected abstract string InsertQcomm1Community(Guid id);

    protected abstract string BeforeNotif1 { get; }

    protected abstract string BeforeN1a { get; }

    protected abstract string Token1 { get; }

    protected abstract string TokensActingAsTheirCreatorSql { get; }

    protected abstract string InsertTokenRow(Guid id, Guid accountId);

    protected abstract string InsertProfileJson(Guid userId, string json);

    protected abstract string BeforeQ2 { get; }

    protected abstract string BeforeW1 { get; }

    // ExecuteSqlRaw formats its text: braces are doubled.
    protected static string Escape(string json) => json.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);

    protected abstract string InsertCommunityRow(Guid id, string name, string slug);

    protected abstract string InsertGroupWithSettings(Guid communityId, Guid groupId, string json);

    protected abstract string CountRowsSql(string sqliteTable, string postgresTable);

    protected abstract string InsertQ1Questionnaire(Guid id, string textMode);

    protected abstract string GroupRowsCountSql { get; }

    protected abstract string ModeratorRowsCountSql { get; }

    protected abstract string CommunityRowsCountSql { get; }

    protected abstract string BeforeM1 { get; }

    protected abstract string InsertUserRow(Guid id, string userName, string email);

    protected abstract string InsertQ1Member(Guid groupId, Guid userId, Guid id, bool imported, string createdBy);

    protected abstract string InsertQ1Moderator(Guid groupId, Guid userId, Guid id, string createdBy);

    protected abstract string InsertQ1CommunityMember(Guid communityId, Guid userId, string role);

    private static async Task<string?> ReadAsync(AppDbContext db, string sql) =>
        (await db.Database.SqlQueryRaw<string>(sql).ToListAsync(Ct)).Single();

    protected abstract string OldProfileColumn(string column, Guid userId);

    protected abstract string OldGroupColumn(string column, Guid groupId);

    protected abstract string BeforeAdminP1 { get; }

    protected abstract string InsertOldProfile(Guid userId);

    protected abstract string InsertOldGroup(Guid communityId, Guid groupId);

    protected abstract string InsertLegacyLogin(Guid userId);

    protected abstract string InsertGroupMember(Guid groupId, Guid userId, Guid id, string createdBy);

    protected abstract string BeforeUiP3 { get; }

    protected abstract string InsertGroup(Guid communityId, Guid groupId);

    protected abstract string InsertCase(Guid groupId, Guid ownerId, Guid caseId, bool blind);

    protected abstract string BeforeA6 { get; }

    protected abstract string BeforeDocumentTree { get; }

    protected abstract IEnumerable<string> InsertCaseWithImages(Guid userId, Guid communityId, Guid groupId, Guid caseId, (Guid Id, int Sort)[] images);

    protected abstract Task<string> NewDatabaseAsync();

    protected abstract string InsertCommunity(Guid id);

    protected abstract string InsertUser(Guid id, string name, bool isImported);

    protected abstract string InsertGoogleLogin(Guid userId);
}

public sealed class SqliteMigrationTests(SqliteApiFactory factory) : MigrationTests(factory), IClassFixture<SqliteApiFactory>
{
    protected override string BeforeA5 => "20261030230516_KeepOnReimport";

    protected override string BeforeQ2 => "20261106173914_DocumentStain";

    protected override string BeforeCtpl1 => "20261128202751_TOKEN1ApiTokens";

    protected override string BeforeW1 => "20261106194250_Q2QuestionnaireTextModes";

    protected override string BeforeN1a => "20261106230007_W1FixCommunityVersion";

    protected override string BeforeNotif1 => "20261128202751_TOKEN1ApiTokens";

    protected override string Token1 => "20261128202751_TOKEN1ApiTokens";

    protected override string Token2 => "20261129161404_TOKEN2ApiTokenSubject";

    protected override string Pwset1 => "20261129172333_PWSET1ImportedPasswordSetting";

    protected override string Admin2fa1 => "20261129181714_ADMIN2FA1TwoFactor";

    protected override string BeforeStore1 => "20261129201700_TASK1aTaskAssignments";

    protected override string BeforeStore3 => "20261129204148_STORE1StorageProfiles";

    protected override string BeforeCgrace1 => "20261129211518_STORE3CaseJson";

    protected override string BeforeToken3 => "20261130061847_CGRACE1CommentNotifiedOn";

    protected override string BeforeStore4 => "20261130072320_TOKEN3ApiTokenUsage";

    protected override string BeforeEmailin1 => "20261130101308_STORE4PendingUploads";

    protected override string BeforeUplink1 => "20261203155756_PUSH1DeviceFcmToken";

    protected override string BeforeQprev2 => "20261203211727_UPLINK1UploadLinks";

    protected override string BeforeQcomm1 => "20261218093432_CFIELD1ShowCaseFields";

    protected override string InsertQcomm1Community(Guid id) =>
        "INSERT INTO \"Communities\" (\"Id\", \"Name\", \"NormalizedName\", \"Slug\", \"Settings\", \"Version\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', 'Old {id:N}', 'OLD {id:N}', 'old-{id:N}', '{{{{\"AcceptsRegistrations\":false,\"FoldersAllowed\":false,\"SlideScanUpload\":false}}}}', 0, 0, 'system', 0, 'system')";

    protected override string InsertCommunityLinkRow(Guid id, Guid communityId, Guid questionnaireId) =>
        "INSERT INTO \"CommunityQuestionnaireLinks\" (\"Id\", \"CommunityId\", \"QuestionnaireId\", \"Usage\", \"Priority\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', '{communityId.ToString().ToUpperInvariant()}', '{questionnaireId.ToString().ToUpperInvariant()}', 'CaseDescription', 0, 0, 'system', 0, 'system')";
    protected override string BeforeWsi1 => "20261204074909_QPREV2ExistingQuestionnairesSummary";

    protected override string TokensActingAsTheirCreatorSql => "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM \"ApiTokens\" WHERE \"CreatedById\" = \"AccountId\"";

    protected override string InsertTokenRow(Guid id, Guid accountId) =>
        "INSERT INTO \"ApiTokens\" (\"Id\", \"AccountId\", \"Name\", \"TokenHash\", \"DisplayPrefix\", \"Scopes\", \"CreatedOn\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', '{accountId.ToString().ToUpperInvariant()}', 'Old script', '{new string('a', 64)}', 'ipt_abcdefgh', 'questionnaires:read', 0)";

    protected override string BeforeMeta1 => "20261113105856_CT1Content";

    protected override string CountOldCasesSql(bool blind) =>
        $"SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM \"Cases\" WHERE \"Title\" = 'Old case' AND \"State\" = 'Published' AND \"CommentsHiddenUntilOwnComment\" = {(blind ? 1 : 0)}";

    protected override string DocumentRowsSql =>
        "SELECT lower(d.\"Id\") || '|' || lower(d.\"CaseId\") || '|' || ifnull(lower(d.\"ParentId\"), '') || '|' || d.\"SortOrder\" || '|' || d.\"Kind\" || '|' || i.\"StorageProfileId\" AS \"Value\" " +
        "FROM \"CaseDocuments\" d JOIN \"CaseImages\" i ON i.\"Id\" = d.\"Id\" ORDER BY d.\"SortOrder\"";

    protected override string SetCommunityColumn(Guid communityId, string column) =>
        $"UPDATE \"Communities\" SET \"{column}\" = {(column is "Description" or "PortalText" ? "'text'" : "1")} WHERE \"Id\" = '{communityId.ToString().ToUpperInvariant()}'";

    protected override string BeforeK1a => "20261112122614_H1SnapshotSync";

    protected override string BeforeK1b => "20261113011826_S1SystemSettings";

    protected override string BeforeS1 => "20261112224419_K1aCommentRemoval";

    protected override string BeforeImg1 => "20261114154042_QL2DropExplicitVersion";

    protected override string DisableForeignKeys => "PRAGMA foreign_keys = OFF";

    protected override string InsertBareImage(Guid id, bool hasOriginal) =>
        "INSERT INTO \"CaseImages\" (\"Id\", \"CaseId\", \"OriginalFileName\", \"ContentType\", \"Size\", \"BlobKey\", \"ContentHash\", \"StorageProfileId\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', '{Guid.CreateVersion7().ToString().ToUpperInvariant()}', 'a.png', 'image/png', 1, 'cases/{id:N}/{id:N}', {(hasOriginal ? $"'{new string('0', 64)}'" : "NULL")}, 'local', 0, 'system', 0, 'system')";

    protected override string ImportStatusSql(Guid id) =>
        $"SELECT ifnull(\"ImportStatus\", 'none') AS \"Value\" FROM \"CaseImages\" WHERE \"Id\" = '{id.ToString().ToUpperInvariant()}'";

    protected override string ImportStatusIndexCountSql =>
        "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM sqlite_master WHERE type = 'index' AND name = 'IX_CaseImages_ImportStatus'";

    protected override string InsertProfileJson(Guid userId, string json) =>
        "INSERT INTO \"UserProfiles\" (\"Id\", \"Data\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{userId.ToString().ToUpperInvariant()}', '{Escape(json)}', 0, 'system', 0, 'system')";

    protected override string InsertCommunityRow(Guid id, string name, string slug) =>
        "INSERT INTO \"Communities\" (\"Id\", \"Name\", \"NormalizedName\", \"Slug\", \"AcceptsRegistrations\", \"FoldersAllowed\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', '{name}', '{name.ToUpperInvariant()}', '{slug}', 0, 0, 0, 'system', 0, 'system')";

    protected override string BeforeSUMTPL1 => "20261222115008_BSQ1SUMTPL1SnapshotSync";

    protected override string InsertCommunityWithSettings(Guid id, string json) =>
        "INSERT INTO \"Communities\" (\"Id\", \"Name\", \"NormalizedName\", \"Slug\", \"Settings\", \"Version\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', 'Old {id:N}', 'OLD {id:N}', 'old-{id:N}', '{Escape(json)}', 7, 0, 'system', 0, 'system')";

    protected override string InsertGroupWithSettings(Guid communityId, Guid groupId, string json) =>
        "INSERT INTO \"Groups\" (\"Id\", \"CommunityId\", \"Name\", \"NormalizedName\", \"MembershipMode\", \"Settings\", \"Version\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{groupId.ToString().ToUpperInvariant()}', '{communityId.ToString().ToUpperInvariant()}', 'Old group', 'OLD GROUP', 'Own', '{Escape(json)}', 0, 0, 'system', 0, 'system')";

    protected override string CountRowsSql(string sqliteTable, string postgresTable) => $"SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM \"{sqliteTable}\"";

    protected override string InsertQ1Questionnaire(Guid id, string textMode) =>
        "INSERT INTO \"Questionnaires\" (\"Id\", \"FhirId\", \"Name\", \"Usage\", \"Active\", \"CurrentVersionNumber\", \"Revision\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\", \"Settings\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', 'q-{id:N}', 'Old', 'CaseDescription', 1, 1, 0, 0, 'system', 0, 'system', '{{{{\"BodySites\":[\"C77\"],\"TextMode\":\"{textMode}\"}}}}')";

    protected override string GroupRowsCountSql => "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM \"GroupMembers\"";

    protected override string ModeratorRowsCountSql => "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM \"GroupModerators\"";

    protected override string CommunityRowsCountSql => "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM \"CommunityMemberships\"";

    protected override string BeforeM1 => "20261102094034_Q1Questionnaires";

    protected override string InsertUserRow(Guid id, string userName, string email) =>
        "INSERT INTO \"Users\" (\"Id\", \"AccessFailedCount\", \"CreatedBy\", \"CreatedOn\", \"EmailConfirmed\", \"KeepOnReimport\", \"LockoutEnabled\", \"ModifiedBy\", \"ModifiedOn\", \"MustAcceptTerms\", \"MustChangePassword\", \"PhoneNumberConfirmed\", \"Status\", \"TwoFactorEnabled\", \"UserName\", \"Email\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', 0, 'system', 0, 1, 0, 0, 'system', 0, 0, 0, 0, 'Active', 0, '{userName}', '{email}')";

    protected override string InsertQ1Member(Guid groupId, Guid userId, Guid id, bool imported, string createdBy) =>
        "INSERT INTO \"GroupMembers\" (\"Id\", \"GroupId\", \"UserId\", \"ImportedOn\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', '{groupId.ToString().ToUpperInvariant()}', '{userId.ToString().ToUpperInvariant()}', {(imported ? "0" : "NULL")}, 0, '{createdBy}', 0, '{createdBy}')";

    protected override string InsertQ1Moderator(Guid groupId, Guid userId, Guid id, string createdBy) =>
        "INSERT INTO \"GroupModerators\" (\"Id\", \"GroupId\", \"UserId\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', '{groupId.ToString().ToUpperInvariant()}', '{userId.ToString().ToUpperInvariant()}', 0, '{createdBy}', 0, '{createdBy}')";

    protected override string InsertQ1CommunityMember(Guid communityId, Guid userId, string role) =>
        "INSERT INTO \"CommunityMemberships\" (\"Id\", \"CommunityId\", \"UserId\", \"Role\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{Guid.CreateVersion7().ToString().ToUpperInvariant()}', '{communityId.ToString().ToUpperInvariant()}', '{userId.ToString().ToUpperInvariant()}', '{role}', 0, 'system', 0, 'system')";


    protected override string BeforeA6 => "20261031002036_CommunitiesAndAdmin";

    protected override string BeforeDocumentTree => "20261031155046_StorageProfiles";

    protected override string BeforeUiP3 => "20261101090435_D1Decisions";

    protected override string BeforeAdminP1 => "20261101125413_UiP3GroupBlindAndProfileTitle";

    protected override string OldProfileColumn(string column, Guid userId) =>
        $"SELECT \"{column}\" AS \"Value\" FROM \"UserProfiles\" WHERE \"Id\" = '{userId.ToString().ToUpperInvariant()}'";

    protected override string OldGroupColumn(string column, Guid groupId) =>
        $"SELECT \"{column}\" AS \"Value\" FROM \"Groups\" WHERE \"Id\" = '{groupId.ToString().ToUpperInvariant()}'";

    protected override string InsertOldProfile(Guid userId) =>
        "INSERT INTO \"UserProfiles\" (\"Id\", \"FirstName\", \"FamilyName\", \"Initials\", \"Specialisation\", \"Organisation\", \"Phone\", \"Street\", \"PostalCode\", \"City\", \"Country\", \"Title\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{userId.ToString().ToUpperInvariant()}', 'Anna', 'Muster', 'AM', 'Breast', 'Test Hospital', '000 00 00', 'Teststreet 1', '0000', 'Testville', 'Testland', 'Resident', 0, 'system', 0, 'system')";

    protected override string InsertOldGroup(Guid communityId, Guid groupId) =>
        "INSERT INTO \"Groups\" (\"Id\", \"CommunityId\", \"Name\", \"NormalizedName\", \"MembershipMode\", \"BlindOpinions\", \"Description\", \"Version\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{groupId.ToString().ToUpperInvariant()}', '{communityId.ToString().ToUpperInvariant()}', 'G {groupId:N}', 'G {groupId:N}', 'Own', 'Default', 'Old text', 0, 0, 'system', 0, 'system')";

    protected override string InsertLegacyLogin(Guid userId) =>
        "INSERT INTO \"UserLogins\" (\"LoginProvider\", \"ProviderKey\", \"ProviderDisplayName\", \"UserId\") " +
        $"VALUES ('iPath.Legacy', '{userId:N}', 'iPath.Legacy', '{userId.ToString().ToUpperInvariant()}')";

    protected override string InsertGroupMember(Guid groupId, Guid userId, Guid id, string createdBy) =>
        "INSERT INTO \"GroupMembers\" (\"Id\", \"GroupId\", \"UserId\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', '{groupId.ToString().ToUpperInvariant()}', '{userId.ToString().ToUpperInvariant()}', 0, '{createdBy}', 0, '{createdBy}')";

    protected override string InsertGroup(Guid communityId, Guid groupId) =>
        "INSERT INTO \"Groups\" (\"Id\", \"CommunityId\", \"Name\", \"NormalizedName\", \"MembershipMode\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{groupId.ToString().ToUpperInvariant()}', '{communityId.ToString().ToUpperInvariant()}', 'G {groupId:N}', 'G {groupId:N}', 'Own', 0, 'system', 0, 'system')";

    protected override string InsertCase(Guid groupId, Guid ownerId, Guid caseId, bool blind) =>
        "INSERT INTO \"Cases\" (\"Id\", \"GroupId\", \"OwnerId\", \"Title\", \"DescriptionFormat\", \"State\", \"EnteredOn\", \"CommentsHiddenUntilOwnComment\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{caseId.ToString().ToUpperInvariant()}', '{groupId.ToString().ToUpperInvariant()}', '{ownerId.ToString().ToUpperInvariant()}', 'Old case', 'Plain', 'Published', 0, {(blind ? 1 : 0)}, 0, 'system', 0, 'system')";

    protected override IEnumerable<string> InsertCaseWithImages(Guid userId, Guid communityId, Guid groupId, Guid caseId, (Guid Id, int Sort)[] images)
    {
        static string Id(Guid id) => $"'{id.ToString().ToUpperInvariant()}'";
        const string Audit = "0, 'system', 0, 'system'";
        yield return "INSERT INTO \"Communities\" (\"Id\", \"Name\", \"NormalizedName\", \"Slug\", \"AcceptsRegistrations\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
            $"VALUES ({Id(communityId)}, 'Old', 'OLD', 'old', 0, {Audit})";
        yield return "INSERT INTO \"Groups\" (\"Id\", \"CommunityId\", \"Name\", \"NormalizedName\", \"MembershipMode\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
            $"VALUES ({Id(groupId)}, {Id(communityId)}, 'Old group', 'OLD GROUP', 'Own', {Audit})";
        yield return "INSERT INTO \"Cases\" (\"Id\", \"GroupId\", \"OwnerId\", \"Title\", \"DescriptionFormat\", \"State\", \"EnteredOn\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
            $"VALUES ({Id(caseId)}, {Id(groupId)}, {Id(userId)}, 'Old case', 'Plain', 'Published', 0, {Audit})";
        foreach (var (id, sort) in images)
        {
            yield return "INSERT INTO \"CaseImages\" (\"Id\", \"CaseId\", \"SortOrder\", \"OriginalFileName\", \"ContentType\", \"Size\", \"BlobKey\", \"ContentHash\", \"StorageProfileId\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
                $"VALUES ({Id(id)}, {Id(caseId)}, {sort}, 'a.png', 'image/png', 1, 'cases/{caseId:N}/{id:N}', '{new string('0', 64)}', 'local', {Audit})";
        }
    }

    protected override string InsertUser(Guid id, string name, bool isImported) =>
        "INSERT INTO \"Users\" (\"Id\", \"UserName\", \"NormalizedUserName\", \"Email\", \"NormalizedEmail\", \"EmailConfirmed\", " +
        "\"PhoneNumberConfirmed\", \"TwoFactorEnabled\", \"LockoutEnabled\", \"AccessFailedCount\", \"Status\", \"KeepOnReimport\", " +
        "\"ImportedOn\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', '{name}', '{name.ToUpperInvariant()}', '{name}@example.test', " +
        $"'{name.ToUpperInvariant()}@EXAMPLE.TEST', 1, 0, 0, 1, 0, 'Active', 0, {(isImported ? "0" : "NULL")}, 0, 'system', 0, 'system')";

    protected override string InsertGoogleLogin(Guid userId) =>
        "INSERT INTO \"UserLogins\" (\"LoginProvider\", \"ProviderKey\", \"ProviderDisplayName\", \"UserId\") " +
        $"VALUES ('Google', 'g-{userId:N}', 'Google', '{userId.ToString().ToUpperInvariant()}')";

    protected override Task<string> NewDatabaseAsync() =>
        Task.FromResult(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Path.GetTempPath(), $"ipath-migration-{Guid.NewGuid():N}.db"), Pooling = false }.ToString());

    // Ids as EF Core stores them on Sqlite: upper-case text.
    protected override string InsertCommunity(Guid id) =>
        $"INSERT INTO \"Communities\" (\"Id\", \"Name\", \"NormalizedName\", \"CreatedOn\", \"CreatedBy\", \"ModifiedOn\", \"ModifiedBy\") " +
        $"VALUES ('{id.ToString().ToUpperInvariant()}', 'Old {id:N}', 'OLD {id:N}', 0, 'system', 0, 'system')";
}

public sealed class PostgresMigrationTests(PostgresApiFactory factory) : MigrationTests(factory), IClassFixture<PostgresApiFactory>
{
    private readonly ApiFactory _factory = factory;

    protected override string GroupRowsCountSql => "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM group_members";

    protected override string ModeratorRowsCountSql => "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM group_moderators";

    protected override string CommunityRowsCountSql => "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM community_memberships";

    protected override string BeforeM1 => "20261102094053_Q1Questionnaires";

    protected override string InsertUserRow(Guid id, string userName, string email) =>
        "INSERT INTO users (id, access_failed_count, created_by, created_on, email_confirmed, keep_on_reimport, lockout_enabled, modified_by, modified_on, must_accept_terms, must_change_password, phone_number_confirmed, status, two_factor_enabled, user_name, email) " +
        $"VALUES ('{id}', 0, 'system', now(), true, false, false, 'system', now(), false, false, false, 'Active', false, '{userName}', '{email}')";

    protected override string InsertQ1Member(Guid groupId, Guid userId, Guid id, bool imported, string createdBy) =>
        "INSERT INTO group_members (id, group_id, user_id, imported_on, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', '{groupId}', '{userId}', {(imported ? "'2026-10-31T12:00:00Z'" : "NULL")}, '2026-10-31T12:00:00Z', '{createdBy}', '2026-10-31T12:00:00Z', '{createdBy}')";

    protected override string InsertQ1Moderator(Guid groupId, Guid userId, Guid id, string createdBy) =>
        "INSERT INTO group_moderators (id, group_id, user_id, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', '{groupId}', '{userId}', '2026-11-01T12:00:00Z', '{createdBy}', '2026-11-01T12:00:00Z', '{createdBy}')";

    protected override string InsertQ1CommunityMember(Guid communityId, Guid userId, string role) =>
        "INSERT INTO community_memberships (id, community_id, user_id, role, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{Guid.CreateVersion7()}', '{communityId}', '{userId}', '{role}', now(), 'system', now(), 'system')";

    protected override string BeforeA5 => "20261030230520_KeepOnReimport";

    protected override string BeforeQ2 => "20261106173927_DocumentStain";

    protected override string BeforeCtpl1 => "20261128202754_TOKEN1ApiTokens";

    protected override string BeforeW1 => "20261106194256_Q2QuestionnaireTextModes";

    protected override string BeforeN1a => "20261106230012_W1FixCommunityVersion";

    protected override string BeforeNotif1 => "20261128202754_TOKEN1ApiTokens";

    protected override string Token1 => "20261128202754_TOKEN1ApiTokens";

    protected override string Token2 => "20261129161408_TOKEN2ApiTokenSubject";

    protected override string Pwset1 => "20261129172336_PWSET1ImportedPasswordSetting";

    protected override string Admin2fa1 => "20261129181718_ADMIN2FA1TwoFactor";

    protected override string BeforeStore1 => "20261129201705_TASK1aTaskAssignments";

    protected override string BeforeStore3 => "20261129204156_STORE1StorageProfiles";

    protected override string BeforeCgrace1 => "20261129211522_STORE3CaseJson";

    protected override string BeforeToken3 => "20261130061855_CGRACE1CommentNotifiedOn";

    protected override string BeforeStore4 => "20261130072324_TOKEN3ApiTokenUsage";

    protected override string BeforeEmailin1 => "20261130101312_STORE4PendingUploads";

    protected override string BeforeUplink1 => "20261203155800_PUSH1DeviceFcmToken";

    protected override string BeforeQprev2 => "20261203211732_UPLINK1UploadLinks";

    protected override string BeforeQcomm1 => "20261218093421_CFIELD1ShowCaseFields";

    protected override string InsertQcomm1Community(Guid id) =>
        "INSERT INTO communities (id, name, normalized_name, slug, settings, version, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', 'Old {id:N}', 'OLD {id:N}', 'old-{id:N}', '{{{{\"AcceptsRegistrations\":false,\"FoldersAllowed\":false,\"SlideScanUpload\":false}}}}'::jsonb, 0, now(), 'system', now(), 'system')";

    protected override string InsertCommunityLinkRow(Guid id, Guid communityId, Guid questionnaireId) =>
        "INSERT INTO community_questionnaire_links (id, community_id, questionnaire_id, usage, priority, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', '{communityId}', '{questionnaireId}', 'CaseDescription', 0, now(), 'system', now(), 'system')";
    protected override string BeforeWsi1 => "20261204074914_QPREV2ExistingQuestionnairesSummary";

    protected override string TokensActingAsTheirCreatorSql => "SELECT COUNT(*)::text AS \"Value\" FROM api_tokens WHERE created_by_id = account_id";

    protected override string InsertTokenRow(Guid id, Guid accountId) =>
        "INSERT INTO api_tokens (id, account_id, name, token_hash, display_prefix, scopes, created_on) " +
        $"VALUES ('{id}', '{accountId}', 'Old script', '{new string('a', 64)}', 'ipt_abcdefgh', 'questionnaires:read', now())";

    protected override string BeforeMeta1 => "20261113105905_CT1Content";

    protected override string CountOldCasesSql(bool blind) =>
        $"SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM cases WHERE title = 'Old case' AND state = 'Published' AND comments_hidden_until_own_comment = {(blind ? "true" : "false")}";

    protected override string DocumentRowsSql =>
        "SELECT lower(CAST(d.id AS text)) || '|' || lower(CAST(d.case_id AS text)) || '|' || coalesce(lower(CAST(d.parent_id AS text)), '') || '|' || d.sort_order || '|' || d.kind || '|' || i.storage_profile_id AS \"Value\" " +
        "FROM case_documents d JOIN case_images i ON i.id = d.id ORDER BY d.sort_order";

    protected override string SetCommunityColumn(Guid communityId, string column) =>
        $"UPDATE communities SET {Snake(column)} = {(column is "Description" or "PortalText" ? "'text'" : "true")} WHERE id = '{communityId}'";

    protected override string BeforeK1a => "20261112122621_H1SnapshotSync";

    protected override string BeforeK1b => "20261113011831_S1SystemSettings";

    protected override string BeforeS1 => "20261112224424_K1aCommentRemoval";

    protected override string BeforeImg1 => "20261114154048_QL2DropExplicitVersion";

    protected override string DisableForeignKeys => "SET session_replication_role = replica";

    protected override string InsertBareImage(Guid id, bool hasOriginal) =>
        "INSERT INTO case_images (id, case_id, original_file_name, content_type, size, blob_key, content_hash, storage_profile_id, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', '{Guid.CreateVersion7()}', 'a.png', 'image/png', 1, 'cases/{id:N}/{id:N}', {(hasOriginal ? $"'{new string('0', 64)}'" : "NULL")}, 'local', now(), 'system', now(), 'system')";

    protected override string ImportStatusSql(Guid id) =>
        $"SELECT coalesce(import_status, 'none') AS \"Value\" FROM case_images WHERE id = '{id}'";

    protected override string ImportStatusIndexCountSql =>
        "SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM pg_indexes WHERE indexname = 'ix_case_images_import_status'";

    protected override string InsertProfileJson(Guid userId, string json) =>
        "INSERT INTO user_profiles (id, data, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{userId}', '{Escape(json)}'::jsonb, now(), 'system', now(), 'system')";

    protected override string InsertCommunityRow(Guid id, string name, string slug) =>
        "INSERT INTO communities (id, name, normalized_name, slug, accepts_registrations, folders_allowed, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', '{name}', '{name.ToUpperInvariant()}', '{slug}', false, false, now(), 'system', now(), 'system')";

    protected override string BeforeSUMTPL1 => "20261222115006_BSQ1SUMTPL1SnapshotSync";

    protected override string InsertCommunityWithSettings(Guid id, string json) =>
        "INSERT INTO communities (id, name, normalized_name, slug, settings, version, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', 'Old {id:N}', 'OLD {id:N}', 'old-{id:N}', '{Escape(json)}'::jsonb, 7, now(), 'system', now(), 'system')";

    protected override string InsertGroupWithSettings(Guid communityId, Guid groupId, string json) =>
        "INSERT INTO groups (id, community_id, name, normalized_name, membership_mode, settings, version, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{groupId}', '{communityId}', 'Old group', 'OLD GROUP', 'Own', '{Escape(json)}'::jsonb, 0, now(), 'system', now(), 'system')";

    protected override string CountRowsSql(string sqliteTable, string postgresTable) => $"SELECT CAST(COUNT(*) AS TEXT) AS \"Value\" FROM {postgresTable}";

    protected override string InsertQ1Questionnaire(Guid id, string textMode) =>
        "INSERT INTO questionnaires (id, fhir_id, name, usage, active, current_version_number, revision, created_on, created_by, modified_on, modified_by, settings) " +
        $"VALUES ('{id}', 'q-{id:N}', 'Old', 'CaseDescription', true, 1, 0, now(), 'system', now(), 'system', '{{{{\"BodySites\":[\"C77\"],\"TextMode\":\"{textMode}\"}}}}')";

    protected override string BeforeA6 => "20261031002040_CommunitiesAndAdmin";

    protected override string BeforeDocumentTree => "20261031155052_StorageProfiles";

    protected override string BeforeUiP3 => "20261101090440_D1Decisions";

    protected override string BeforeAdminP1 => "20261101125418_UiP3GroupBlindAndProfileTitle";

    protected override string OldProfileColumn(string column, Guid userId) =>
        $"SELECT {Snake(column)} AS \"Value\" FROM user_profiles WHERE id = '{userId}'";

    protected override string OldGroupColumn(string column, Guid groupId) =>
        $"SELECT {Snake(column)} AS \"Value\" FROM groups WHERE id = '{groupId}'";

    private static string Snake(string name) => string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? $"_{char.ToLowerInvariant(c)}" : $"{char.ToLowerInvariant(c)}"));

    protected override string InsertOldProfile(Guid userId) =>
        "INSERT INTO user_profiles (id, first_name, family_name, initials, specialisation, organisation, phone, street, postal_code, city, country, title, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{userId}', 'Anna', 'Muster', 'AM', 'Breast', 'Test Hospital', '000 00 00', 'Teststreet 1', '0000', 'Testville', 'Testland', 'Resident', now(), 'system', now(), 'system')";

    protected override string InsertOldGroup(Guid communityId, Guid groupId) =>
        "INSERT INTO groups (id, community_id, name, normalized_name, membership_mode, blind_opinions, description, version, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{groupId}', '{communityId}', 'G {groupId:N}', 'G {groupId:N}', 'Own', 'Default', 'Old text', 0, now(), 'system', now(), 'system')";

    protected override string InsertLegacyLogin(Guid userId) =>
        "INSERT INTO user_logins (login_provider, provider_key, provider_display_name, user_id) " +
        $"VALUES ('iPath.Legacy', '{userId:N}', 'iPath.Legacy', '{userId}')";

    protected override string InsertGroupMember(Guid groupId, Guid userId, Guid id, string createdBy) =>
        "INSERT INTO group_members (id, group_id, user_id, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', '{groupId}', '{userId}', now(), '{createdBy}', now(), '{createdBy}')";

    protected override string InsertGroup(Guid communityId, Guid groupId) =>
        "INSERT INTO groups (id, community_id, name, normalized_name, membership_mode, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{groupId}', '{communityId}', 'G {groupId:N}', 'G {groupId:N}', 'Own', now(), 'system', now(), 'system')";

    protected override string InsertCase(Guid groupId, Guid ownerId, Guid caseId, bool blind) =>
        "INSERT INTO cases (id, group_id, owner_id, title, description_format, state, entered_on, comments_hidden_until_own_comment, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{caseId}', '{groupId}', '{ownerId}', 'Old case', 'Plain', 'Published', now(), {(blind ? "true" : "false")}, now(), 'system', now(), 'system')";

    protected override IEnumerable<string> InsertCaseWithImages(Guid userId, Guid communityId, Guid groupId, Guid caseId, (Guid Id, int Sort)[] images)
    {
        const string Audit = "now(), 'system', now(), 'system'";
        yield return "INSERT INTO communities (id, name, normalized_name, slug, accepts_registrations, created_on, created_by, modified_on, modified_by) " +
            $"VALUES ('{communityId}', 'Old', 'OLD', 'old', false, {Audit})";
        yield return "INSERT INTO groups (id, community_id, name, normalized_name, membership_mode, created_on, created_by, modified_on, modified_by) " +
            $"VALUES ('{groupId}', '{communityId}', 'Old group', 'OLD GROUP', 'Own', {Audit})";
        yield return "INSERT INTO cases (id, group_id, owner_id, title, description_format, state, entered_on, created_on, created_by, modified_on, modified_by) " +
            $"VALUES ('{caseId}', '{groupId}', '{userId}', 'Old case', 'Plain', 'Published', now(), {Audit})";
        foreach (var (id, sort) in images)
        {
            yield return "INSERT INTO case_images (id, case_id, sort_order, original_file_name, content_type, size, blob_key, content_hash, storage_profile_id, created_on, created_by, modified_on, modified_by) " +
                $"VALUES ('{id}', '{caseId}', {sort}, 'a.png', 'image/png', 1, 'cases/{caseId:N}/{id:N}', '{new string('0', 64)}', 'local', {Audit})";
        }
    }

    protected override string InsertUser(Guid id, string name, bool isImported) =>
        "INSERT INTO users (id, user_name, normalized_user_name, email, normalized_email, email_confirmed, phone_number_confirmed, " +
        "two_factor_enabled, lockout_enabled, access_failed_count, status, keep_on_reimport, imported_on, created_on, created_by, " +
        "modified_on, modified_by) " +
        $"VALUES ('{id}', '{name}', '{name.ToUpperInvariant()}', '{name}@example.test', '{name.ToUpperInvariant()}@EXAMPLE.TEST', " +
        $"true, false, false, true, 0, 'Active', false, {(isImported ? "now()" : "NULL")}, now(), 'system', now(), 'system')";

    protected override string InsertGoogleLogin(Guid userId) =>
        "INSERT INTO user_logins (login_provider, provider_key, provider_display_name, user_id) " +
        $"VALUES ('Google', 'g-{userId:N}', 'Google', '{userId}')";

    protected override async Task<string> NewDatabaseAsync()
    {
        var name = $"migration_{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(_factory.Backend.Database.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(_factory.Backend.Database.ConnectionString) { Database = name, Pooling = false }.ToString();
    }

    protected override string InsertCommunity(Guid id) =>
        "INSERT INTO communities (id, name, normalized_name, created_on, created_by, modified_on, modified_by) " +
        $"VALUES ('{id}', 'Old {id:N}', 'OLD {id:N}', now(), 'system', now(), 'system')";
}
