using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.Communities;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace iPath.Api.Tests.Cases;

// K1c, rule table S of the K1c report (project archive): the value set choices and the per-type morphology toggle in the group settings PUT and the
// community edit PUT, their effective resolution, and the old stored shape (the import owner's condition 2).
public abstract class ValueSetSettingsTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpStatusCode ExpectedForGroup(K1Role role) => role switch
    {
        K1Role.Moderator or K1Role.CommunityAdmin or K1Role.SystemAdmin => HttpStatusCode.OK,
        K1Role.Outsider or K1Role.OtherCommunityAdmin => HttpStatusCode.NotFound,
        _ => HttpStatusCode.Forbidden,
    };

    private static HttpStatusCode ExpectedForCommunity(K1Role role) => role is K1Role.CommunityAdmin or K1Role.SystemAdmin ? HttpStatusCode.OK : HttpStatusCode.Forbidden;

    public static TheoryData<K1Role> Roles() => new(Enum.GetValues<K1Role>());

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Roles))]
    public async Task GroupSettingsPut_ByRole_AnswersAsTheTableSays(K1Role role)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);

        var response = await PutGroupAsync(scene, role, group, new { morphologyField = new { FinalAssessment = "on" }, morphologyValueSet = ValueSetFixture.MorphologyFive, topographyValueSet = ValueSetFixture.TopographyBones });

        var expected = ExpectedForGroup(role);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var stored = await StoredGroupAsync(group);
        var applied = expected == HttpStatusCode.OK;
        (stored.CommentTypeMorphology(CommentType.FinalAssessment), stored.ValueSetOf(ValueSetKind.Morphology), stored.ValueSetOf(ValueSetKind.Topography))
            .Should().Be(applied ? ((bool?)true, ValueSetFixture.MorphologyFive, ValueSetFixture.TopographyBones) : (null, null, null));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Roles))]
    public async Task CommunityEditPut_ByRole_AnswersAsTheTableSays(K1Role role)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "K1c settings");
        await _factory.AddMembershipAsync(community.Id, scene.Ids[K1Role.CommunityAdmin], CommunityRole.Admin, Ct);

        var response = await PutCommunityAsync(scene, role, community.Id, new { morphologyField = new { FollowUp = "on" }, morphologyValueSet = ValueSetFixture.MorphologyFive, topographyValueSet = ValueSetFixture.TopographyBones });

        var expected = ExpectedForCommunity(role);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var stored = await StoredCommunityAsync(community.Id);
        (stored.CommentTypeMorphology(CommentType.FollowUp), stored.ValueSetOf(ValueSetKind.Morphology), stored.ValueSetOf(ValueSetKind.Topography))
            .Should().Be(expected == HttpStatusCode.OK ? ((bool?)true, ValueSetFixture.MorphologyFive, ValueSetFixture.TopographyBones) : (null, null, null));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSettingsPut_SetsInheritsAndClears_OthersUntouched_VersionMoves()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        var before = await StoredGroupAsync(group);

        var response = await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyField = new { Comment = "on", FollowUp = "off" }, morphologyValueSet = ValueSetFixture.MorphologyFive });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var dto = (await response.Content.ReadFromJsonAsync<GroupSettingsDto>(K1Scene.JsonOptions, Ct))!;
        dto.CommentTypes.Single(t => t.Type == CommentType.Comment).Should().BeEquivalentTo(new { OwnMorphology = true, EffectiveMorphology = true });
        dto.CommentTypes.Single(t => t.Type == CommentType.FollowUp).Should().BeEquivalentTo(new { OwnMorphology = false, EffectiveMorphology = false });
        dto.CommentTypes.Single(t => t.Type == CommentType.FinalAssessment).Should().BeEquivalentTo(new { OwnMorphology = (bool?)null, EffectiveMorphology = false });
        dto.ValueSets.Should().BeEquivalentTo(new { Morphology = ValueSetFixture.MorphologyFive, Topography = (string?)null, EffectiveMorphology = ValueSetFixture.MorphologyFive, EffectiveTopography = ValueSetFixture.Topography });
        var stored = await StoredGroupAsync(group);
        stored.Version.Should().BeGreaterThan(before.Version);

        var back = await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyField = new { Comment = "inherit" }, morphologyValueSet = string.Empty });
        back.StatusCode.Should().Be(HttpStatusCode.OK, await back.Content.ReadAsStringAsync(Ct));
        var after = await StoredGroupAsync(group);
        (after.CommentTypeMorphology(CommentType.Comment), after.CommentTypeMorphology(CommentType.FollowUp), after.ValueSetOf(ValueSetKind.Morphology))
            .Should().Be(((bool?)null, (bool?)false, (string?)null));
    }

    // Effective resolution: the system default, the community's choice, the group's override, null inherits again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Effective_DefaultThenCommunityThenGroupOverrideThenInherit_ForValueSetsAndToggles()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);

        var initial = await GroupDtoAsync(scene, group);
        try
        {
            (await PutCommunityAsync(scene, K1Role.CommunityAdmin, scene.Home, new { morphologyField = new { Comment = "on" }, morphologyValueSet = ValueSetFixture.MorphologyFive, topographyValueSet = ValueSetFixture.TopographyBones })).EnsureSuccessStatusCode();
            var inherited = await GroupDtoAsync(scene, group);
            (await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyField = new { Comment = "off" }, morphologyValueSet = ValueSetFixture.Morphology })).EnsureSuccessStatusCode();
            var overridden = await GroupDtoAsync(scene, group);
            (await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyField = new { Comment = "inherit" }, morphologyValueSet = string.Empty })).EnsureSuccessStatusCode();
            var inheritedAgain = await GroupDtoAsync(scene, group);

            Summary(initial).Should().Be((ValueSetFixture.Morphology, ValueSetFixture.Topography, false));
            Summary(inherited).Should().Be((ValueSetFixture.MorphologyFive, ValueSetFixture.TopographyBones, true));
            Summary(overridden).Should().Be((ValueSetFixture.Morphology, ValueSetFixture.TopographyBones, false));
            Summary(inheritedAgain).Should().Be((ValueSetFixture.MorphologyFive, ValueSetFixture.TopographyBones, true));
        }
        finally
        {
            await K1Scene.SetCommunityMorphologyAsync(_factory, scene.Home, CommentType.Comment, null, Ct);
            await K1Scene.SetCommunityValueSetAsync(_factory, scene.Home, ValueSetKind.Morphology, null, Ct);
            await K1Scene.SetCommunityValueSetAsync(_factory, scene.Home, ValueSetKind.Topography, null, Ct);
        }

        static (string, string, bool) Summary(GroupDto g) =>
            (g.ValueSets.EffectiveMorphology, g.ValueSets.EffectiveTopography, g.CommentTypes.Single(t => t.Type == CommentType.Comment).EffectiveMorphology);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSettingsPut_StaleVersion_409AndNothingSaved()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        var opened = (await StoredGroupAsync(group)).Version;
        (await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyField = new { Comment = "on" } }, opened)).EnsureSuccessStatusCode();

        var stale = await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyField = new { Comment = "off" }, morphologyValueSet = ValueSetFixture.MorphologyFive }, opened);

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var stored = await StoredGroupAsync(group);
        (stored.CommentTypeMorphology(CommentType.Comment), stored.ValueSetOf(ValueSetKind.Morphology)).Should().Be(((bool?)true, (string?)null));
    }

    // An id the catalog does not hold, of the wrong kind or malformed refuses the whole request (S1): nothing else is saved either.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("nope-set", "morphology")]
    [InlineData(ValueSetFixture.Topography, "morphology")]
    [InlineData(ValueSetFixture.Morphology, "topography")]
    [InlineData("../ValueSet/icdo-morpho", "morphology")]
    [InlineData("C:\\secret", "topography")]
    public async Task SettingsPut_UnknownOrWrongKindOrMalformedValueSet_400AndNothingSaved_OnBothScopes(string id, string kind)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "K1c bad set");
        var groupBefore = await StoredGroupAsync(group);
        var communityBefore = await StoredCommunityAsync(community.Id);
        var body = new JsonObject { ["morphologyField"] = new JsonObject { ["Comment"] = "on" }, [kind == "morphology" ? "morphologyValueSet" : "topographyValueSet"] = id };

        var onGroup = await PutGroupAsync(scene, K1Role.Moderator, group, body);
        var onCommunity = await PutCommunityAsync(scene, K1Role.SystemAdmin, community.Id, body);

        (onGroup.StatusCode, onCommunity.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (await onGroup.ProblemCodeAsync(Ct)).Should().Be(ValueSetErrors.Unknown.Code);
        var groupAfter = await StoredGroupAsync(group);
        var communityAfter = await StoredCommunityAsync(community.Id);
        (groupAfter.Version, groupAfter.CommentTypeMorphology(CommentType.Comment)).Should().Be((groupBefore.Version, (bool?)null));
        (communityAfter.Version, communityAfter.CommentTypeMorphology(CommentType.Comment)).Should().Be((communityBefore.Version, (bool?)null));
    }

    // Only a change is checked: a set whose file is gone does not lock the other settings, and naming another unknown set is still refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SettingsPut_ANotLoadedValueSetThatIsUnchanged_DoesNotBlockOtherSaves()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        await K1Scene.SetValueSetAsync(_factory, group, ValueSetKind.Morphology, "removed-later", Ct);

        var same = await PutGroupAsync(scene, K1Role.Moderator, group, new { description = "Still saves.", morphologyValueSet = "removed-later" });
        var other = await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyValueSet = "removed-too" });

        (same.StatusCode, other.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.BadRequest));
        (await StoredGroupAsync(group)).Description.Should().Be("Still saves.");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Note", "on")]
    [InlineData("Bogus", "on")]
    [InlineData("Comment", "maybe")]
    [InlineData("Comment", "")]
    public async Task SettingsPut_BadToggle_400UnknownType_AndNothingSaved_OnBothScopes(string type, string value)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "K1c bad toggle");
        var body = new JsonObject { ["description"] = "Changed.", ["morphologyField"] = new JsonObject { ["FollowUp"] = "on", [type] = value } };

        var onGroup = await PutGroupAsync(scene, K1Role.Moderator, group, body);
        var onCommunity = await PutCommunityAsync(scene, K1Role.SystemAdmin, community.Id, body);

        (onGroup.StatusCode, onCommunity.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (await onGroup.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentUnknownType.Code);
        var stored = await StoredGroupAsync(group);
        (stored.Description, stored.CommentTypeMorphology(CommentType.FollowUp)).Should().Be(((string?)null, (bool?)null));
        (await StoredCommunityAsync(community.Id)).CommentTypeMorphology(CommentType.FollowUp).Should().BeNull();
    }

    // A type named twice (the names are case-insensitive) refuses the whole save.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SettingsPut_TypeNamedTwice_400AndNothingSaved_OnBothScopes()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "K1c twice");
        var body = new JsonObject { ["morphologyField"] = new JsonObject { ["Comment"] = "on", ["comment"] = "off" } };

        var onGroup = await PutGroupAsync(scene, K1Role.Moderator, group, body);
        var onCommunity = await PutCommunityAsync(scene, K1Role.SystemAdmin, community.Id, body);

        (onGroup.StatusCode, onCommunity.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (await StoredGroupAsync(group)).CommentTypeMorphology(CommentType.Comment).Should().BeNull();
        (await StoredCommunityAsync(community.Id)).CommentTypeMorphology(CommentType.Comment).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityEditPut_SetsAndBumpsTheVersion_ABadIdRefusesTheWholeSave()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "K1c community");
        var before = await StoredCommunityAsync(community.Id);

        var ok = await PutCommunityAsync(scene, K1Role.SystemAdmin, community.Id, new { morphologyField = new { Comment = "on" }, morphologyValueSet = ValueSetFixture.MorphologyFive });
        var bad = await PutCommunityAsync(scene, K1Role.SystemAdmin, community.Id, new { topographyValueSet = "nope-set" }, description: "Changed.");

        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync(Ct));
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var after = await StoredCommunityAsync(community.Id);
        (after.Version, after.Description).Should().Be((before.Version + 2, before.Description));
        var dto = (await ok.Content.ReadFromJsonAsync<CommunityDto>(K1Scene.JsonOptions, Ct))!;
        dto.CommentTypes!.Single(t => t.Type == "Comment").Should().BeEquivalentTo(new { OwnMorphology = true, EffectiveMorphology = true });
        dto.ValueSets.Should().BeEquivalentTo(new { Morphology = ValueSetFixture.MorphologyFive, Topography = (string?)null, EffectiveMorphology = ValueSetFixture.MorphologyFive, EffectiveTopography = ValueSetFixture.Topography });
    }

    // Two saves from the same version: the second is stale and the first one's choices survive (both directions).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSettingsPut_SecondSaveOnTheSameVersion_IsStale_TheFirstOnesChoicesSurvive()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        var opened = (await StoredGroupAsync(group)).Version;
        var first = await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyValueSet = ValueSetFixture.MorphologyFive }, opened);

        var second = await PutGroupAsync(scene, K1Role.Moderator, group, new { description = "Second." }, opened);

        (first.StatusCode, second.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.Conflict));
        var stored = await StoredGroupAsync(group);
        (stored.Description, stored.ValueSetOf(ValueSetKind.Morphology)).Should().Be(((string?)null, ValueSetFixture.MorphologyFive));

        var latest = stored.Version;
        var description = await PutGroupAsync(scene, K1Role.Moderator, group, new { description = "Third." }, latest);
        var stale = await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyField = new { Comment = "on" } }, latest);
        (description.StatusCode, stale.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.Conflict));
        (await StoredGroupAsync(group)).CommentTypeMorphology(CommentType.Comment).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EveryWriter_AuditsTheTypeTheToggleAndTheValueSetId_NoCodesAnywhere()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);

        (await PutGroupAsync(scene, K1Role.Moderator, group, new { morphologyField = new { Comment = "on" }, topographyValueSet = ValueSetFixture.TopographyBones })).EnsureSuccessStatusCode();

        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectId == group.ToString() && (e.Action == "MorphologyChanged" || e.Action == "ValueSetChanged")).ToListAsync(Ct));
        audit.Select(e => e.Action).Should().BeEquivalentTo("MorphologyChanged", "ValueSetChanged");
        audit.Single(e => e.Action == "MorphologyChanged").Payload.Should().Contain("Comment").And.Contain("true");
        audit.Single(e => e.Action == "ValueSetChanged").Payload.Should().Contain("Topography").And.Contain(ValueSetFixture.TopographyBones);
    }

    // the import owner's condition 2: a row whose JSON still holds K1b's code lists loads, reads the new fields as defaults, and saves.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OldShapeGroupRow_LoadsWithDefaults_SavesWithoutError_TheOldListsAreDropped()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        await WriteSettingsJsonAsync<Group>(group, """{"Description":"Old","CommentActive":true,"CommentMorphology":["9901/3"],"FinalAssessmentMorphology":[],"FollowUpMorphology":null}""");

        var read = await GroupDtoAsync(scene, group);
        var save = await PutGroupAsync(scene, K1Role.Moderator, group, new { description = "New", morphologyField = new { Comment = "on" } });

        read.Description.Should().Be("Old");
        read.CommentTypes.Single(t => t.Type == CommentType.Comment).Should().BeEquivalentTo(new { Own = true, OwnMorphology = (bool?)null, EffectiveMorphology = false });
        read.ValueSets.Should().BeEquivalentTo(new { Morphology = (string?)null, Topography = (string?)null, EffectiveMorphology = ValueSetFixture.Morphology, EffectiveTopography = ValueSetFixture.Topography });
        save.StatusCode.Should().Be(HttpStatusCode.OK, await save.Content.ReadAsStringAsync(Ct));
        var raw = (await ReadSettingsJsonAsync<Group>(group)).Replace(" ", string.Empty, StringComparison.Ordinal);
        raw.Should().NotContain("\"CommentMorphology\"").And.NotContain("\"FinalAssessmentMorphology\"").And.NotContain("\"FollowUpMorphology\"");
        raw.Should().Contain("\"CommentActive\":true").And.Contain("New");
    }

    // WIZ4: a row written before the wizard kind was removed still holds "WizardKind" in its JSON: it loads, the case types and the other
    // settings read as stored, the next save works and drops the key.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Forms")]
    [InlineData("Simple")]
    public async Task OldShapeGroupRow_WithTheRemovedWizardKind_LoadsEnforcesTheCaseTypesAndSavesWithoutIt(string kind)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        await WriteSettingsJsonAsync<Group>(group, $$"""{"Description":"Old","BlindOpinions":"Default","WizardKind":"{{kind}}","CaseTypes":["FNA","Core biopsy"]}""");

        var read = await GroupDtoAsync(scene, group);
        var stored = await StoredGroupAsync(group);
        var save = await PutGroupAsync(scene, K1Role.Moderator, group, new { description = "New", caseTemplate = "Patient:" });

        read.Should().BeEquivalentTo(new { Description = "Old", BlindOpinions = BlindOpinionsMode.Default, CaseTypes = new[] { "FNA", "Core biopsy" } });
        stored.AcceptsCaseType("FNA").Should().BeTrue();
        stored.AcceptsCaseType("Excision").Should().BeFalse("the list is enforced for every group, whatever the old kind was");
        save.StatusCode.Should().Be(HttpStatusCode.OK, await save.Content.ReadAsStringAsync(Ct));
        var raw = await ReadSettingsJsonAsync<Group>(group);
        raw.Should().NotContain("WizardKind");
        raw.Should().Contain("New").And.Contain("Core biopsy");
        (await StoredGroupAsync(group)).Should().BeEquivalentTo(new { Description = "New", CaseTemplate = "Patient:", CaseTypes = new[] { "FNA", "Core biopsy" } });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OldShapeCommunityRow_LoadsWithDefaults_SavesWithoutError_TheOldListsAreDropped()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "K1c old shape");
        await WriteSettingsJsonAsync<Community>(community.Id, """{"FinalAssessmentActive":true,"CommentMorphology":["9901/3"],"FollowUpMorphology":[]}""");

        var save = await PutCommunityAsync(scene, K1Role.SystemAdmin, community.Id, new { morphologyField = new { FollowUp = "on" } }, description: "New");

        save.StatusCode.Should().Be(HttpStatusCode.OK, await save.Content.ReadAsStringAsync(Ct));
        var dto = (await save.Content.ReadFromJsonAsync<CommunityDto>(K1Scene.JsonOptions, Ct))!;
        dto.CommentTypes!.Single(t => t.Type == "Comment").Should().BeEquivalentTo(new { OwnMorphology = (bool?)null, EffectiveMorphology = false });
        dto.CommentTypes!.Single(t => t.Type == "FinalAssessment").Own.Should().BeTrue();
        var raw = await ReadSettingsJsonAsync<Community>(community.Id);
        raw.Should().NotContain("CommentMorphology\"").And.NotContain("FollowUpMorphology\"");
    }

    private async Task<GroupDto> GroupDtoAsync(K1Scene scene, Guid group) =>
        (await scene.Clients[K1Role.Moderator].GetFromJsonAsync<GroupDto>($"/api/groups/{group}", K1Scene.JsonOptions, Ct))!;

    private async Task<HttpResponseMessage> PutGroupAsync(K1Scene scene, K1Role role, Guid group, object fields, int? version = null)
    {
        var current = version ?? (await StoredGroupAsync(group)).Version;
        var body = JsonSerializer.SerializeToNode(fields, K1Scene.JsonOptions)!.AsObject();
        body["version"] = current;
        return await scene.Clients[role].PutAsJsonAsync($"/api/groups/{group}/settings", body, Ct);
    }

    private async Task<HttpResponseMessage> PutCommunityAsync(K1Scene scene, K1Role role, Guid community, object fields, string? description = null)
    {
        var stored = await StoredCommunityAsync(community);
        var body = JsonSerializer.SerializeToNode(
            new
            {
                version = stored.Version,
                name = stored.Name,
                description = description ?? stored.Description,
                slug = stored.Slug,
                portalText = stored.PortalText,
                acceptsRegistrations = stored.AcceptsRegistrations,
                commentGraceMinutes = stored.CommentGraceMinutes,
                storageProfile = stored.StorageProfile,
            },
            K1Scene.JsonOptions)!.AsObject();
        foreach (var (name, value) in JsonSerializer.SerializeToNode(fields, K1Scene.JsonOptions)!.AsObject().ToList())
        {
            body.Remove(name);
            body[name] = value?.DeepClone();
        }

        return await scene.Clients[role].PutAsJsonAsync($"/api/communities/{community}", body, Ct);
    }

    private Task<Group> StoredGroupAsync(Guid id) => _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.Id == id, Ct));

    private Task<Community> StoredCommunityAsync(Guid id) => _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == id, Ct));

    private static (string Table, string Column, string IdColumn) Columns(Microsoft.EntityFrameworkCore.DbContext db, Type entity)
    {
        var type = db.Model.FindEntityType(entity)!;
        var store = StoreObjectIdentifier.Table(type.GetTableName()!, type.GetSchema());
        return (type.GetTableName()!, type.FindComplexProperty("Settings")!.ComplexType.GetContainerColumnName()!, type.FindProperty("Id")!.GetColumnName(store)!);
    }

    // The table and column names come from the model, never from a request; the values are parameters.
#pragma warning disable EF1002
    private Task WriteSettingsJsonAsync<T>(Guid id, string json) =>
        _factory.WithDbContextAsync(async db =>
        {
            var (table, column, idColumn) = Columns(db, typeof(T));
            var value = db.Database.IsNpgsql() ? "CAST({0} AS jsonb)" : "{0}";
            return await db.Database.ExecuteSqlRawAsync($"UPDATE \"{table}\" SET \"{column}\" = {value} WHERE \"{idColumn}\" = {{1}}", [json, id], Ct);
        });

    private Task<string> ReadSettingsJsonAsync<T>(Guid id) =>
        _factory.WithDbContextAsync(async db =>
        {
            var (table, column, idColumn) = Columns(db, typeof(T));
            return await db.Database.SqlQueryRaw<string>($"SELECT CAST(\"{column}\" AS text) AS \"Value\" FROM \"{table}\" WHERE \"{idColumn}\" = {{0}}", id).SingleAsync(Ct);
        });

#pragma warning restore EF1002

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteValueSetSettingsTests(SqliteApiFactory factory) : ValueSetSettingsTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresValueSetSettingsTests(PostgresApiFactory factory) : ValueSetSettingsTests(factory), IClassFixture<PostgresApiFactory>;
