using iPath.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// W1 rule R10: the content import writes no QuestionnaireResponse, not on the first run and not on a re-import, even where the
// community has a General form. Legacy text stays in the description; the old type stays in LegacyType (the case type is null).
public abstract partial class LegacyGroupImportTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CasesOfACommunityWithAGeneralForm_WritesNoQuestionnaireResponse()
    {
        var community = LegacyMySql.NextId();
        await _content.AddCommunityAsync(community, $"Form community {community}", Ct);
        var (group, _, owner) = await SmallGroupAsync(communities: [community]);
        var typed = LegacyMySql.NextId();
        await _content.AddObjectAsync(typed, "case", group, null, owner, "<data><title>Typed</title><type>12-26</type><description>Legacy text</description></data>", Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("import"), Ct);
        await _factory.SaveAsync(db => db.Communities.Single(c => c.LegacyId == community).SetGeneralForm(form, _factory.Time.GetUtcNow()), Ct);
        await _content.AddObjectAsync(LegacyMySql.NextId(), "case", group, null, owner, LegacyContent.CaseData("Added later"), Ct);

        await ImportAsync(client, group);

        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => c.LegacyId != null, Ct))).Should().BeGreaterThan(2);
        (await _factory.WithDbContextAsync(db => db.QuestionnaireResponses.CountAsync(Ct))).Should().Be(0);
        (await CaseAsync(typed)).Should().BeEquivalentTo(new { CaseType = (string?)null, LegacyType = "12-26", Description = "Legacy text" });
    }
}
