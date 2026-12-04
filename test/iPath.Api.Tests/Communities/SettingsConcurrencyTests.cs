using iPath.Domain.Common;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Communities;

// W1 review B1: the settings of a group and of a community are one JSON column that EF writes as a whole. Every writer increments the
// aggregate's Version, so a save made from a stale read fails instead of overwriting the other writer's field. Two scopes (two DbContexts,
// as in the real host) make the order deterministic. One test per writer.
public abstract class SettingsConcurrencyTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    private async Task<Guid> NewGroupAsync()
    {
        var home = await _factory.CreateCommunityAsync(Ct, "Race");
        return (await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct)).Id;
    }

    private async Task<Group> StoredAsync(Guid group) => await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.Id == group, Ct));

    // The loser's save: the stale row is loaded first, the other writer commits, then the stale writer saves.
    private async Task StaleSaveAsync(Guid group, Action<Group> other, Action<Group> stale)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Groups.SingleAsync(g => g.Id == group, Ct);
        await _factory.SaveAsync(d => other(d.Groups.Single(g => g.Id == group)), Ct);
        stale(row);
        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReimportDescription_StaleAfterATemplateSave_FailsAndTheTemplateSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCaseTemplate("Template T1", Now), g => g.ReimportDescription("Imported purpose", Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { CaseTemplate = "Template T1", Description = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCaseTemplate_StaleAfterAnImportedDescription_FailsAndTheDescriptionSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.ReimportDescription("Imported purpose", Now), g => g.SetCaseTemplate("Template T1", Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { CaseTemplate = (string?)null, Description = "Imported purpose" });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetDescription_StaleAfterATemplateSave_FailsAndTheTemplateSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCaseTemplate("Template T1", Now), g => g.SetDescription("A description", Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { CaseTemplate = "Template T1", Description = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCaseTemplate_StaleAfterADescriptionSave_FailsAndTheDescriptionSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetDescription("A description", Now), g => g.SetCaseTemplate("Template T1", Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { CaseTemplate = (string?)null, Description = "A description" });
    }

    // W2 (rule S1): the two new writers, against the import's two writers and against each other.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReimportDescription_StaleAfterACaseTypesSave_FailsAndTheListSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCaseTypes(["FNA"], Now), g => g.ReimportDescription("Imported purpose", Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { CaseTypes = new[] { "FNA" }, Description = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReimportBlindMode_StaleAfterACaseTemplateSave_FailsAndTheTemplateSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCaseTemplate("T", Now), g => g.ReimportBlindMode(BlindOpinionsMode.Default, false, Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { CaseTemplate = "T", BlindOpinions = BlindOpinionsMode.Optional });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCaseTypes_StaleAfterACaseTemplateSave_FailsAndTheTemplateSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCaseTemplate("T", Now), g => g.SetCaseTypes(["FNA"], Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { CaseTemplate = "T", CaseTypes = Array.Empty<string>() });
    }

    // K1a: the comment types' flags are in the same JSON; a stale writer of any field fails.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReimportDescription_StaleAfterACommentTypeSave_FailsAndTheFlagSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCommentTypeActive(CommentType.FinalAssessment, true, Now), g => g.ReimportDescription("Imported purpose", Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { Description = (string?)null });
        (await StoredAsync(group)).CommentTypeActive(CommentType.FinalAssessment).Should().Be(true);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCommentTypeActive_StaleAfterACaseTemplateSave_FailsAndTheTemplateSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCaseTemplate("T", Now), g => g.SetCommentTypeActive(CommentType.FollowUp, true, Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { CaseTemplate = "T" });
        (await StoredAsync(group)).CommentTypeActive(CommentType.FollowUp).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCommentTypeActive_StaleAfterABlindModeReimport_FailsAndTheModeSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.ReimportBlindMode(BlindOpinionsMode.Default, false, Now), g => g.SetCommentTypeActive(CommentType.FollowUp, true, Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { BlindOpinions = BlindOpinionsMode.Default });
        (await StoredAsync(group)).CommentTypeActive(CommentType.FollowUp).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunitySetCommentTypeActive_StaleAfterAGeneralFormSave_FailsAndTheLinkSurvives()
    {
        var community = (await _factory.CreateCommunityAsync(Ct, "RaceTypes")).Id;
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("racetype"), Ct);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Communities.SingleAsync(c => c.Id == community, Ct);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetGeneralForm(form, Now), Ct);

        row.SetCommentTypeActive(CommentType.FinalAssessment, true, Now);

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        var stored = await _factory.WithDbContextAsync(d => d.Communities.AsNoTracking().SingleAsync(c => c.Id == community, Ct));
        (stored.GeneralFormQuestionnaireId, stored.CommentTypeActive(CommentType.FinalAssessment)).Should().Be((form, (bool?)null));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetGeneralForm_StaleAfterACommunityCommentTypeSave_FailsAndTheFlagSurvives()
    {
        var community = (await _factory.CreateCommunityAsync(Ct, "RaceTypes2")).Id;
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("racetype2"), Ct);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Communities.SingleAsync(c => c.Id == community, Ct);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetCommentTypeActive(CommentType.FollowUp, true, Now), Ct);

        row.SetGeneralForm(form, Now);

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        var stored = await _factory.WithDbContextAsync(d => d.Communities.AsNoTracking().SingleAsync(c => c.Id == community, Ct));
        (stored.GeneralFormQuestionnaireId, stored.CommentTypeActive(CommentType.FollowUp)).Should().Be(((Guid?)null, (bool?)true));
    }

    // K1c: the morphology toggles and value set choices live in the same settings JSON; both directions, the loser is stale and the winner's field survives.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCommentTypeMorphology_StaleAfterATemplateSave_FailsAndTheTemplateSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCaseTemplate("Template", Now), g => g.SetCommentTypeMorphology(CommentType.Comment, true, Now));

        var stored = await StoredAsync(group);
        (stored.CaseTemplate, stored.CommentTypeMorphology(CommentType.Comment)).Should().Be(("Template", (bool?)null));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCaseTemplate_StaleAfterAMorphologySave_FailsAndTheSetSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetCommentTypeMorphology(CommentType.FinalAssessment, true, Now), g => g.SetCaseTemplate("Template", Now));

        var stored = await StoredAsync(group);
        (stored.CaseTemplate, stored.CommentTypeMorphology(CommentType.FinalAssessment)).Should().Be(((string?)null, (bool?)true));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunitySetCommentTypeMorphology_StaleAfterAGeneralFormSave_FailsAndTheLinkSurvives()
    {
        var community = (await _factory.CreateCommunityAsync(Ct, "RaceMorph")).Id;
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("racemorph"), Ct);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Communities.SingleAsync(c => c.Id == community, Ct);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetGeneralForm(form, Now), Ct);

        row.SetCommentTypeMorphology(CommentType.Comment, true, Now);

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        var stored = await _factory.WithDbContextAsync(d => d.Communities.AsNoTracking().SingleAsync(c => c.Id == community, Ct));
        (stored.GeneralFormQuestionnaireId, stored.CommentTypeMorphology(CommentType.Comment)).Should().Be((form, (bool?)null));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetGeneralForm_StaleAfterACommunityMorphologySave_FailsAndTheSetSurvives()
    {
        var community = (await _factory.CreateCommunityAsync(Ct, "RaceMorph2")).Id;
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("racemorph2"), Ct);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Communities.SingleAsync(c => c.Id == community, Ct);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetValueSet(ValueSetKind.Morphology, "icdo-morpho-4", Now), Ct);

        row.SetGeneralForm(form, Now);

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        var stored = await _factory.WithDbContextAsync(d => d.Communities.AsNoTracking().SingleAsync(c => c.Id == community, Ct));
        (stored.GeneralFormQuestionnaireId, stored.ValueSetOf(ValueSetKind.Morphology)).Should().Be(((Guid?)null, "icdo-morpho-4"));
    }

    // W2 (rule S3): the questionnaire's sort order lives in its settings JSON; Revision is the token, so a stale settings save fails.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task QuestionnaireSettings_StaleAfterASortOrderSave_FailsAndTheOrderSurvives()
    {
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("raceorder"), Ct);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Questionnaires.SingleAsync(q => q.Id == form, Ct);
        await _factory.SaveAsync(
            d =>
            {
                var q = d.Questionnaires.Single(x => x.Id == form);
                q.ChangeSettings(q.Revision, q.Name, q.Usage, q.Settings.BodySites, q.Settings.TextMode, [], Now, sortOrder: 7);
            },
            Ct);

        row.ChangeSettings(row.Revision, row.Name, row.Usage, ["C77"], row.Settings.TextMode, [], Now).IsSuccess.Should().BeTrue();

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        (await _factory.WithDbContextAsync(d => d.Questionnaires.AsNoTracking().SingleAsync(q => q.Id == form, Ct)))
            .Should().BeEquivalentTo(new { SortOrder = 7, Settings = new { BodySites = Array.Empty<string>() } });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetGeneralForm_Stale_FailsAndTheOtherLinkSurvives()
    {
        var community = (await _factory.CreateCommunityAsync(Ct, "RaceLink")).Id;
        var (first, second) = (await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("race"), Ct), await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("race"), Ct));
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Communities.SingleAsync(c => c.Id == community, Ct);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetGeneralForm(first, Now), Ct);

        row.SetGeneralForm(second, Now);

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        (await _factory.FindCommunityAsync(community, Ct)).GeneralFormQuestionnaireId.Should().Be(first);
    }

    // S1 (X12, rule V7): the name is not in the JSON, but a stale page must still be caught, so a rename moves the version too.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rename_StaleAfterADescriptionSave_FailsAndTheDescriptionSurvives()
    {
        var group = await NewGroupAsync();

        await StaleSaveAsync(group, g => g.SetDescription("A description", Now), g => g.Rename($"Renamed {Guid.NewGuid():N}", Now));

        (await StoredAsync(group)).Description.Should().Be("A description");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetDescription_StaleAfterARename_FailsAndTheNameSurvives()
    {
        var group = await NewGroupAsync();
        var renamed = $"Renamed {Guid.NewGuid():N}";

        await StaleSaveAsync(group, g => g.Rename(renamed, Now), g => g.SetDescription("A description", Now));

        (await StoredAsync(group)).Should().BeEquivalentTo(new { Name = renamed, Description = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityEdit_StaleAfterAStorageProfileSave_FailsAndTheProfileSurvives()
    {
        var community = (await _factory.CreateCommunityAsync(Ct, "RaceEdit")).Id;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Communities.SingleAsync(c => c.Id == community, Ct);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetStorageProfile("local", Now), Ct);

        row.Edit(new CommunityValues(row.Name, "Edited description", row.Slug, null, false), Now);

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        (await _factory.FindCommunityAsync(community, Ct)).Should().BeEquivalentTo(new { StorageProfile = "local", Description = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunitySetStorageProfile_StaleAfterAGraceTimeSave_FailsAndTheGraceTimeSurvives()
    {
        var community = (await _factory.CreateCommunityAsync(Ct, "RaceGrace")).Id;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Communities.SingleAsync(c => c.Id == community, Ct);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetCommentGraceMinutes(45, Now), Ct);

        row.SetStorageProfile("local", Now);

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        (await _factory.FindCommunityAsync(community, Ct)).Should().BeEquivalentTo(new { CommentGraceMinutes = 45, StorageProfile = (string?)null });
    }

    // The profile's token rides on ModifiedOn (X12 rule V4): two saves from the same read, the second fails instead of overwriting.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ProfileUpdate_StaleAfterAnotherSave_FailsAndTheFirstSaveSurvives()
    {
        var account = await _factory.CreateAccountAsync("raceprofile", Ct, password: null);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.UserProfiles.SingleAsync(p => p.Id == account.Id, Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        await _factory.SaveAsync(d => d.UserProfiles.Single(p => p.Id == account.Id).Update(row.ToValues() with { FirstName = "First" }), Ct);

        row.Update(row.ToValues() with { FirstName = "Second" });

        await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        (await _factory.WithDbContextAsync(d => d.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == account.Id, Ct))).FirstName.Should().Be("First");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EveryWriterOfTheSettingsJson_IncrementsTheVersion()
    {
        var group = await NewGroupAsync();
        var community = (await _factory.CreateCommunityAsync(Ct, "RaceVersion")).Id;
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("race"), Ct);
        var versions = new List<int>();
        var steps = new Action<Group>[]
        {
            g => g.SetDescription("D", Now),
            g => g.SetCaseTemplate("T", Now),
            g => g.SetBlindOpinions(BlindOpinionsMode.Default, Now),
            g => g.ReimportDescription("Imported", Now),
            g => g.SetCaseTypes(["FNA"], Now),
            g => g.SetCommentTypeMorphology(CommentType.Comment, true, Now),
            g => g.SetValueSet(ValueSetKind.Morphology, "icdo-morpho-4", Now),
            g => g.SetValueSet(ValueSetKind.Topography, "icdo-topo-bones", Now),
        };
        foreach (var step in steps)
        {
            await _factory.SaveAsync(d => step(d.Groups.Single(g => g.Id == group)), Ct);
            versions.Add((await StoredAsync(group)).Version);
        }

        versions.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetGeneralForm(form, Now), Ct);
        (await _factory.FindCommunityAsync(community, Ct)).Version.Should().Be(1);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetCommentTypeMorphology(CommentType.Comment, true, Now), Ct);
        (await _factory.FindCommunityAsync(community, Ct)).Version.Should().Be(2);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetValueSet(ValueSetKind.Morphology, "icdo-morpho-4", Now), Ct);
        (await _factory.FindCommunityAsync(community, Ct)).Version.Should().Be(3);
        await _factory.SaveAsync(d => d.Communities.Single(c => c.Id == community).SetValueSet(ValueSetKind.Topography, "icdo-topo-bones", Now), Ct);
        (await _factory.FindCommunityAsync(community, Ct)).Version.Should().Be(4);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteSettingsConcurrencyTests(SqliteApiFactory factory) : SettingsConcurrencyTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresSettingsConcurrencyTests(PostgresApiFactory factory) : SettingsConcurrencyTests(factory), IClassFixture<PostgresApiFactory>;
