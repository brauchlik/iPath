using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Questionnaires;

// Q1: the questionnaire API, through the host on both databases. System admins only (the matrix covers every endpoint x actor;
// the role tests here add the moderator and a plain outsider and check that a refusal changes nothing).
// Break checks: (1) make SaveQuestionnaireSettingsHandler add a version and the settings tests turn red; (2) skip the
// FhirIdMismatch check in Questionnaire.AddVersion and the mismatch tests turn red; (3) drop the permission check in
// CreateQuestionnaireHandler and the role tests turn red.
public abstract class QuestionnaireTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<Clients>> ClientsByHost = new();

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Clients(HttpClient Admin, Guid AdminId, HttpClient CommunityAdmin, HttpClient Moderator, HttpClient Member, HttpClient Outsider);

    private sealed record Created(Guid Id, string FhirId);

    // ---- create ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_ValidFile_StoresQuestionnaireAndVersionOne()
    {
        var clients = await ClientsAsync();
        var fhirId = TestQuestionnaires.NewId();
        var bytes = TestQuestionnaires.Fhir(fhirId, "Lymph node form", items: 3);

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(bytes, "lymph.json"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        var id = created["id"]!.GetValue<Guid>();
        response.Headers.Location!.ToString().Should().EndWith($"/api/admin/questionnaires/{id}");
        var detail = (await clients.Admin.GetFromJsonAsync<JsonObject>($"/api/admin/questionnaires/{id}", Ct))!;
        detail["fhirId"]!.GetValue<string>().Should().Be(fhirId);
        detail["name"]!.GetValue<string>().Should().Be("Lymph node form");
        detail["usage"]!.GetValue<string>().Should().Be("CaseDescription");
        detail["active"]!.GetValue<bool>().Should().BeTrue("a valid upload starts active");
        detail["bodySites"]!.AsArray().Should().BeEmpty();
        detail["textMode"]!.GetValue<string>().Should().Be("Summary");
        var current = detail["currentVersion"]!;
        current["number"]!.GetValue<int>().Should().Be(1);
        current["status"]!.GetValue<string>().Should().Be("Active");
        current["itemCount"]!.GetValue<int>().Should().Be(6, "three groups with one question each");
        current["fileName"]!.GetValue<string>().Should().Be("lymph.json");
        current["uploadedBy"]!.GetValue<Guid>().Should().Be(clients.AdminId);
        current["uploadedOn"]!.GetValue<DateTimeOffset>().Should().Be(_factory.Time.GetUtcNow());
        (await StoredJsonAsync(id, 1)).Should().Be(System.Text.Encoding.UTF8.GetString(bytes), "the file is stored as uploaded");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_FileWithoutTitle_NameFallsBackToTheFhirId()
    {
        var clients = await ClientsAsync();
        var fhirId = TestQuestionnaires.NewId();

        var created = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(fhirId, title: null));

        (await DetailAsync(clients.Admin, created.Id))["name"]!.GetValue<string>().Should().Be(fhirId);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_NameAndUsageGiven_TakesThemInsteadOfTheFilesTitle()
    {
        var clients = await ClientsAsync();
        var fhirId = TestQuestionnaires.NewId();

        var response = await clients.Admin.PostAsync(
            "/api/admin/questionnaires?name=Chosen%20name&usage=followup",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(fhirId, "File title")),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var detail = await DetailAsync(clients.Admin, (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["id"]!.GetValue<Guid>());
        detail["name"]!.GetValue<string>().Should().Be("Chosen name");
        detail["usage"]!.GetValue<string>().Should().Be("FollowUp");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_FhirIdEditedBeforeFirstSave_RewritesTheIdInTheStoredJson()
    {
        var clients = await ClientsAsync();
        var edited = TestQuestionnaires.NewId("edited");

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires?fhirId={edited}",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId("fromfile"))),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["id"]!.GetValue<Guid>();
        (await DetailAsync(clients.Admin, id))["fhirId"]!.GetValue<string>().Should().Be(edited);
        JsonNode.Parse(await StoredJsonAsync(id, 1))!["id"]!.GetValue<string>().Should().Be(edited);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("has space")]
    [InlineData("a/b")]
    [InlineData("a?b")]
    [InlineData("this-id-is-much-too-long-this-id-is-much-too-long-this-id-is-much-too-long")]
    [InlineData("has_underscore")]
    public async Task Create_InvalidFhirIdOverride_Is400(string fhirId)
    {
        var clients = await ClientsAsync();
        var before = await CountAsync();

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires?fhirId={Uri.EscapeDataString(fhirId)}",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())),
            Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.FhirIdInvalid");
        (await CountAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_FhirIdAlreadyKnown_Is409AndStoresNothing()
    {
        var clients = await ClientsAsync();
        var existing = await CreateAsync(clients.Admin);
        var before = await CountAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Fhir(existing.FhirId)), Ct);

        await ExpectAsync(response, HttpStatusCode.Conflict, "Questionnaire.FhirIdTaken");
        (await CountAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_UnknownUsage_Is400()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync(
            "/api/admin/questionnaires?usage=Everything",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())),
            Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.UnknownUsage");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("not json at all", "Questionnaire.NotJson")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"id\":\"x\",\"item\":[", "Questionnaire.NotJson")]
    [InlineData("[]", "Questionnaire.NotAQuestionnaire")]
    [InlineData("\"Questionnaire\"", "Questionnaire.NotAQuestionnaire")]
    [InlineData("{\"resourceType\":\"Patient\",\"id\":\"x\",\"item\":[]}", "Questionnaire.NotAQuestionnaire")]
    [InlineData("{\"id\":\"x\",\"item\":[]}", "Questionnaire.NotAQuestionnaire")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"item\":[]}", "Questionnaire.IdMissing")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"id\":7,\"item\":[]}", "Questionnaire.IdMissing")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"id\":\"  \",\"item\":[]}", "Questionnaire.IdMissing")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"id\":\"bad id\",\"item\":[]}", "Questionnaire.FhirIdInvalid")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"id\":\"with_underscore\",\"item\":[]}", "Questionnaire.FhirIdInvalid")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"id\":\"ok\"}", "Questionnaire.ItemMissing")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"id\":\"ok\",\"item\":{}}", "Questionnaire.ItemMissing")]
    public async Task Create_MalformedOrNotAQuestionnaire_Is400WithItsCodeAndStoresNothing(string content, string code)
    {
        var clients = await ClientsAsync();
        var before = await CountAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Text(content)), Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, code);
        (await CountAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_EmptyFile_Is400FileRequired()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload([]), Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.FileRequired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_NoFilePart_Is400FileRequired()
    {
        var clients = await ClientsAsync();
        using var form = new MultipartFormDataContent { { new StringContent("x"), "note" } };

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", form, Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.FileRequired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_NestedBeyondTheDepthLimit_Is400NotJson()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Nested(200)), Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.NotJson");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_OneByteOverTheSizeCap_Is413AndStoresNothing()
    {
        var clients = await ClientsAsync();
        var before = await CountAsync();
        const long cap = 2 * 1024 * 1024;

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Padded(cap + 1)), Ct);

        await ExpectAsync(response, HttpStatusCode.RequestEntityTooLarge, "Questionnaire.TooLarge");
        (await CountAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_ExactlyTheSizeCap_IsAccepted()
    {
        var clients = await ClientsAsync();
        const long cap = 2 * 1024 * 1024;

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Padded(cap)), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_Audit_RecordsTheCreationWithoutTheFileContent()
    {
        var clients = await ClientsAsync();

        var created = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId(), "Audit form"));

        var entries = await AuditAsync(created.Id);
        var entry = entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("Created");
        entry.UserId.Should().Be(clients.AdminId.ToString());
        entry.OccurredOn.Should().Be(_factory.Time.GetUtcNow());
        entry.Payload.Should().Contain(created.FhirId).And.NotContain("linkId");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("UPPER-Case-ID")]
    [InlineData("Mixed.Case")]
    public async Task Create_UpperOrMixedCaseFileId_IsStoredLowerCaseAlsoInTheJson(string fileId)
    {
        var clients = await ClientsAsync();
        var id = $"{fileId}-{Guid.NewGuid():N}";

        var created = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(id));

        created.FhirId.Should().Be(id.ToLowerInvariant());
        JsonNode.Parse(await StoredJsonAsync(created.Id, 1))!["id"]!.GetValue<string>().Should().Be(id.ToLowerInvariant());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_UpperCaseFhirIdOverride_IsLowerCasedAlsoInTheJson()
    {
        var clients = await ClientsAsync();
        var edited = $"Edited-{Guid.NewGuid():N}";

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires?fhirId={edited}",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId("fromfile"))),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        json["fhirId"]!.GetValue<string>().Should().Be(edited.ToLowerInvariant());
        JsonNode.Parse(await StoredJsonAsync(json["id"]!.GetValue<Guid>(), 1))!["id"]!.GetValue<string>().Should().Be(edited.ToLowerInvariant());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_TwoFilesDifferingOnlyInCase_AreTheSameQuestionnaire()
    {
        var clients = await ClientsAsync();
        var id = TestQuestionnaires.NewId("case");
        await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(id));
        var before = await CountAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Fhir(id.ToUpperInvariant())), Ct);

        await ExpectAsync(response, HttpStatusCode.Conflict, "Questionnaire.FhirIdTaken");
        (await CountAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_UnderscoreInTheFileId_IsRefusedWithAClearError()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Fhir("lymph_node")), Ct);

        var problem = await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.FhirIdInvalid");
        problem["detail"]!.GetValue<string>().Should().Contain("no underscore");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_UnderscoreInTheFileId_IsRefusedEvenWithImportAnyway()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir("lymph_node"), importAnyway: true);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.FhirIdInvalid");
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_FileIdDiffersOnlyInCase_IsNoMismatchAndTheStoredIdIsLowerCase()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId.ToUpperInvariant()));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        JsonNode.Parse(await StoredJsonAsync(created.Id, 2))!["id"]!.GetValue<string>().Should().Be(created.FhirId);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_OtherIdInUpperCaseWithImportAnyway_StoresTheLowerCaseQuestionnaireId()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir("OTHER-ID"), importAnyway: true);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        JsonNode.Parse(await StoredJsonAsync(created.Id, 2))!["id"]!.GetValue<string>().Should().Be(created.FhirId);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Detail_PersonWithoutProfileName_ShowsTheUserName()
    {
        var clients = await ClientsAsync();
        var (client, account) = await _factory.SignedInClientAsync("qnoname", Ct, [Roles.Admin]);
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == account.Id).Update(new ProfileValues(null, null, null, null, null, null, null, null, null, null)), Ct);
        var created = await CreateAsync(client);

        var current = (await DetailAsync(clients.Admin, created.Id))["currentVersion"]!;

        current["uploadedByName"]!.GetValue<string>().Should().Be(account.UserName);
        (await VersionsAsync(clients.Admin, created.Id))[0]["uploadedByName"]!.GetValue<string>().Should().Be(account.UserName);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Detail_PersonWithProfileName_ShowsTheProfileName()
    {
        var clients = await ClientsAsync();
        var (client, account) = await _factory.SignedInClientAsync("qnamed", Ct, [Roles.Admin]);
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == account.Id).Update(new ProfileValues("Gina", "Form", null, null, null, null, null, null, null, null)), Ct);
        var created = await CreateAsync(client);

        var current = (await DetailAsync(clients.Admin, created.Id))["currentVersion"]!;

        current["uploadedByName"]!.GetValue<string>().Should().Be("Gina Form");
    }

    // ---- versions ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_SameFhirId_MakesVersionTwoActiveAndRetiresVersionOne()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId, "Second", items: 4));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var added = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        added["number"]!.GetValue<int>().Should().Be(2);
        added["itemCount"]!.GetValue<int>().Should().Be(8);
        added["idRewritten"]!.GetValue<bool>().Should().BeFalse();
        var versions = await VersionsAsync(clients.Admin, created.Id);
        versions.Select(v => (v["number"]!.GetValue<int>(), v["status"]!.GetValue<string>())).Should().Equal((2, "Active"), (1, "Retired"));
        (await DetailAsync(clients.Admin, created.Id))["currentVersion"]!["number"]!.GetValue<int>().Should().Be(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_RepeatedUploads_NumbersRunOnAndExactlyOneIsActive()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        for (var i = 0; i < 3; i++)
        {
            (await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId))).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var versions = await VersionsAsync(clients.Admin, created.Id);

        versions.Select(v => v["number"]!.GetValue<int>()).Should().Equal(4, 3, 2, 1);
        versions.Count(v => v["status"]!.GetValue<string>() == "Active").Should().Be(1);
        versions[0]["status"]!.GetValue<string>().Should().Be("Active");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_OtherFhirId_Is409NamingBothIdsAndStoresNothing()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var other = TestQuestionnaires.NewId("other");

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(other));

        var problem = await ExpectAsync(response, HttpStatusCode.Conflict, "Questionnaire.FhirIdMismatch");
        problem["fileId"]!.GetValue<string>().Should().Be(other);
        problem["fhirId"]!.GetValue<string>().Should().Be(created.FhirId);
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle().Which["status"]!.GetValue<string>().Should().Be("Active");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_OtherFhirIdWithImportAnyway_StoresItWithTheQuestionnairesId()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var other = TestQuestionnaires.NewId("other");

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(other, "Imported", items: 5), importAnyway: true);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["idRewritten"]!.GetValue<bool>().Should().BeTrue();
        var stored = JsonNode.Parse(await StoredJsonAsync(created.Id, 2))!;
        stored["id"]!.GetValue<string>().Should().Be(created.FhirId);
        stored["title"]!.GetValue<string>().Should().Be("Imported", "only the id is rewritten");
        stored["item"]!.AsArray().Should().HaveCount(5);
        (await DetailAsync(clients.Admin, created.Id))["fhirId"]!.GetValue<string>().Should().Be(created.FhirId);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_SameFhirIdWithImportAnyway_ChangesNothingInTheFile()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var bytes = TestQuestionnaires.Fhir(created.FhirId, "Same id");

        (await UploadVersionAsync(clients.Admin, created, bytes, importAnyway: true)).StatusCode.Should().Be(HttpStatusCode.Created);

        (await StoredJsonAsync(created.Id, 2)).Should().Be(System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("not json", "Questionnaire.NotJson")]
    [InlineData("{\"resourceType\":\"Observation\",\"id\":\"x\",\"item\":[]}", "Questionnaire.NotAQuestionnaire")]
    [InlineData("{\"resourceType\":\"Questionnaire\",\"item\":[]}", "Questionnaire.IdMissing")]
    public async Task AddVersion_InvalidFile_Is400AndTheActiveVersionStays(string content, string code)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Text(content), importAnyway: true);

        await ExpectAsync(response, HttpStatusCode.BadRequest, code);
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle().Which["status"]!.GetValue<string>().Should().Be("Active");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_OverTheSizeCap_Is413AndTheActiveVersionStays()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Padded((2 * 1024 * 1024) + 1), importAnyway: true);

        await ExpectAsync(response, HttpStatusCode.RequestEntityTooLarge, "Questionnaire.TooLarge");
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_UnknownQuestionnaire_Is404()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires/{Guid.CreateVersion7()}/versions",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir("x")),
            Ct);

        await ExpectAsync(response, HttpStatusCode.NotFound, "Questionnaire.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_DoesNotChangeTheActiveFlagOrTheSettings()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name = "Kept name", usage = "Annotation", bodySites = new[] { "C77" }, textMode = "Template" });
        (await clients.Admin.PutAsJsonAsync($"/api/admin/questionnaires/{created.Id}/active", new { active = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId, "A different title"))).StatusCode.Should().Be(HttpStatusCode.Created);

        var detail = await DetailAsync(clients.Admin, created.Id);
        detail["active"]!.GetValue<bool>().Should().BeFalse();
        detail["name"]!.GetValue<string>().Should().Be("Kept name");
        detail["usage"]!.GetValue<string>().Should().Be("Annotation");
        detail["bodySites"]!.AsArray().Select(s => s!.GetValue<string>()).Should().Equal("C77");
        detail["textMode"]!.GetValue<string>().Should().Be("Template");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_TwoUploadsAtOnce_NeverLeaveTwoActiveVersionsOrAGap()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId))));

        var unexpected = new List<string>();
        foreach (var r in responses.Where(r => r.StatusCode != HttpStatusCode.Created && r.StatusCode != HttpStatusCode.Conflict))
        {
            unexpected.Add($"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        }

        unexpected.Should().BeEmpty("a lost race answers 409, never another status (the problem body is shown)");
        var versions = await VersionsAsync(clients.Admin, created.Id);
        versions.Should().HaveCount(1 + responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        versions.Select(v => v["number"]!.GetValue<int>()).Should().Equal(Enumerable.Range(1, versions.Count).Reverse());
        versions.Count(v => v["status"]!.GetValue<string>() == "Active").Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Database_SecondActiveVersionOfOneQuestionnaire_IsRejectedByTheIndex()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        (await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId))).StatusCode.Should().Be(HttpStatusCode.Created);

        var act = () => _factory.SaveAsync(
            db =>
            {
                var retired = db.QuestionnaireVersions.Single(v => v.QuestionnaireId == created.Id && v.Number == 1);
                db.Entry(retired).Property(v => v.Status).CurrentValue = QuestionnaireVersionStatus.Active;
            },
            Ct);

        var thrown = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
        DbExceptions.IsUniqueViolation(thrown).Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_Audit_RecordsTheNumberAndWhetherTheIdWasRewritten()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("other")), importAnyway: true);

        var entry = (await AuditAsync(created.Id)).Single(e => e.Action == "VersionAdded");
        JsonNode.Parse(entry.Payload)!["Number"]!.GetValue<int>().Should().Be(2);
        JsonNode.Parse(entry.Payload)!["IdRewritten"]!.GetValue<bool>().Should().BeTrue();
    }

    // ---- settings ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_AllFields_AreSavedAndCreateNoVersion()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await SaveSettingsAsync(
            clients.Admin,
            created.Id,
            0,
            new { name = "  Renamed  ", usage = "finalassessment", bodySites = new[] { "c77", "C42.2", "C77" }, textMode = "Template" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var saved = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        saved["revision"]!.GetValue<int>().Should().Be(1);
        saved["name"]!.GetValue<string>().Should().Be("Renamed");
        var detail = await DetailAsync(clients.Admin, created.Id);
        detail["usage"]!.GetValue<string>().Should().Be("FinalAssessment");
        detail["bodySites"]!.AsArray().Select(s => s!.GetValue<string>()).Should().Equal("C77", "C42.2");
        detail["textMode"]!.GetValue<string>().Should().Be("Template");
        detail["revision"]!.GetValue<int>().Should().Be(1);
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle("a settings save never creates a version");
        detail["currentVersion"]!["number"]!.GetValue<int>().Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_SeveralSaves_NeverCreateAVersion()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        for (var revision = 0; revision < 3; revision++)
        {
            (await SaveSettingsAsync(clients.Admin, created.Id, revision, new { name = $"Name {revision}", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" }))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var versions = await VersionsAsync(clients.Admin, created.Id);
        versions.Should().ContainSingle();
        (await StoredJsonAsync(created.Id, 1)).Should().Contain(created.FhirId);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_NothingChanged_KeepsTheRevisionAndWritesNoAudit()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var current = await DetailAsync(clients.Admin, created.Id);

        var response = await SaveSettingsAsync(
            clients.Admin,
            created.Id,
            0,
            new { name = current["name"]!.GetValue<string>(), usage = "CaseDescription", bodySites = Array.Empty<string>(), textMode = "Summary" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["revision"]!.GetValue<int>().Should().Be(0);
        (await AuditAsync(created.Id)).Should().NotContain(e => e.Action == "SettingsChanged");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_Audit_NamesTheChangedFieldsOnly()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name = "Audit name", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "Summary" });

        var entry = (await AuditAsync(created.Id)).Single(e => e.Action == "SettingsChanged");
        JsonNode.Parse(entry.Payload)!["Fields"]!.AsArray().Select(f => f!.GetValue<string>()).Should().BeEquivalentTo("Name", "Usage");
        entry.Payload.Should().NotContain("Audit name");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("", "Annotation", "AnswerList", "C77", "Questionnaire.NameRequired")]
    [InlineData(null, "Annotation", "AnswerList", "C77", "Questionnaire.NameRequired")]
    [InlineData("NAME_TOO_LONG", "Annotation", "AnswerList", "C77", "Questionnaire.NameLength")]
    [InlineData("Ok", "Other", "AnswerList", "C77", "Questionnaire.UnknownUsage")]
    [InlineData("Ok", "1", "AnswerList", "C77", "Questionnaire.UnknownUsage")]
    [InlineData("Ok", null, "AnswerList", "C77", "Questionnaire.UnknownUsage")]
    [InlineData("Ok", "Annotation", "Fancy", "C77", "Questionnaire.UnknownTextMode")]
    [InlineData("Ok", "Annotation", "AnswerList", "X77", "Questionnaire.BodySiteInvalid")]
    [InlineData("Ok", "Annotation", "AnswerList", "C7", "Questionnaire.BodySiteInvalid")]
    [InlineData("Ok", "Annotation", "AnswerList", "C77.12", "Questionnaire.BodySiteInvalid")]
    [InlineData("Ok", "Annotation", "AnswerList", "", "Questionnaire.BodySiteInvalid")]
    public async Task SaveSettings_InvalidValue_Is400WithItsCodeAndChangesNothing(string? name, string? usage, string textMode, string bodySite, string code)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var before = (await DetailAsync(clients.Admin, created.Id))["revision"]!.GetValue<int>();
        var body = new { name = name == "NAME_TOO_LONG" ? new string('n', 201) : name, usage, bodySites = new[] { bodySite }, textMode };

        var response = await SaveSettingsAsync(clients.Admin, created.Id, before, body);

        await ExpectAsync(response, HttpStatusCode.BadRequest, code);
        (await DetailAsync(clients.Admin, created.Id))["revision"]!.GetValue<int>().Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_MoreThanFiftyBodySites_Is400()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var sites = Enumerable.Range(10, 51).Select(i => $"C{i}").ToArray();

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name = "Ok", usage = "Annotation", bodySites = sites, textMode = "AnswerList" });

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.TooManyBodySites");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_StaleRevision_Is409AndChangesNothing()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        (await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name = "First", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name = "Stale", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" });

        await ExpectAsync(response, HttpStatusCode.Conflict, "Questionnaire.RevisionConflict");
        (await DetailAsync(clients.Admin, created.Id))["name"]!.GetValue<string>().Should().Be("First");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_RevisionMissing_Is409()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await clients.Admin.PutAsJsonAsync(
            $"/api/admin/questionnaires/{created.Id}/settings",
            new { name = "No revision", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" },
            Ct);

        await ExpectAsync(response, HttpStatusCode.Conflict, "Questionnaire.RevisionConflict");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_AfterAnUpload_NeedsTheNewRevision()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var loaded = (await DetailAsync(clients.Admin, created.Id))["revision"]!.GetValue<int>();
        (await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId))).StatusCode.Should().Be(HttpStatusCode.Created);

        var response = await SaveSettingsAsync(clients.Admin, created.Id, loaded, new { name = "Late", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" });

        await ExpectAsync(response, HttpStatusCode.Conflict, "Questionnaire.RevisionConflict");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_TwoSavesOnTheSameRevision_OneWinsAndOneConflicts()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var responses = await Task.WhenAll(new[] { "One", "Two" }.Select(name =>
            SaveSettingsAsync(clients.Admin, created.Id, 0, new { name, usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" })));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1);
        (await DetailAsync(clients.Admin, created.Id))["revision"]!.GetValue<int>().Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_BodyNamesAFhirId_TheFhirIdStaysReadOnly()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await SaveSettingsAsync(
            clients.Admin,
            created.Id,
            0,
            new { fhirId = "renamed_id", name = "Renamed", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DetailAsync(clients.Admin, created.Id))["fhirId"]!.GetValue<string>().Should().Be(created.FhirId);
        JsonNode.Parse(await StoredJsonAsync(created.Id, 1))!["id"]!.GetValue<string>().Should().Be(created.FhirId);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_UnknownQuestionnaire_Is404()
    {
        var clients = await ClientsAsync();

        var response = await SaveSettingsAsync(clients.Admin, Guid.CreateVersion7(), 0, new { name = "Ok", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" });

        await ExpectAsync(response, HttpStatusCode.NotFound, "Questionnaire.NotFound");
    }

    // ---- active ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetActive_OnAndOff_SwitchesTheFlagWithoutAVersion()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var off = await clients.Admin.PutAsJsonAsync($"/api/admin/questionnaires/{created.Id}/active", new { active = false }, Ct);
        var on = await clients.Admin.PutAsJsonAsync($"/api/admin/questionnaires/{created.Id}/active", new { active = true }, Ct);
        var onState = (await on.Content.ReadFromJsonAsync<JsonObject>(Ct))!;

        on.StatusCode.Should().Be(HttpStatusCode.OK);
        onState["active"]!.GetValue<bool>().Should().BeTrue();
        off.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DetailAsync(clients.Admin, created.Id))["active"]!.GetValue<bool>().Should().BeTrue();
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle();
        (await AuditAsync(created.Id)).Count(e => e.Action == "ActiveChanged").Should().Be(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetActive_AlreadyInThatState_ChangesNothing()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await clients.Admin.PutAsJsonAsync($"/api/admin/questionnaires/{created.Id}/active", new { active = true }, Ct);

        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["revision"]!.GetValue<int>().Should().Be(0);
        (await AuditAsync(created.Id)).Should().NotContain(e => e.Action == "ActiveChanged");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetActive_NoValue_Is400()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await clients.Admin.PutAsJsonAsync($"/api/admin/questionnaires/{created.Id}/active", new { }, Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.ActiveRequired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetActive_UnknownQuestionnaire_Is404()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PutAsJsonAsync($"/api/admin/questionnaires/{Guid.CreateVersion7()}/active", new { active = true }, Ct);

        await ExpectAsync(response, HttpStatusCode.NotFound, "Questionnaire.NotFound");
    }

    // ---- download ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_Current_IsTheStoredJsonAsAnAttachmentWithTheDownloadHeaders()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var second = TestQuestionnaires.Fhir(created.FhirId, "Second");
        await UploadVersionAsync(clients.Admin, created, second);

        var response = await clients.Admin.GetAsync($"/api/admin/questionnaires/{created.Id}/download", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/fhir+json");
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        response.Content.Headers.ContentDisposition.FileName!.Trim('"').Should().Be($"{created.FhirId}-v2.json");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("Content-Security-Policy").Should().Equal("sandbox; default-src 'none'");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(second);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_GivenVersion_IsThatVersionsJson()
    {
        var clients = await ClientsAsync();
        var first = TestQuestionnaires.Fhir(TestQuestionnaires.NewId(), "First");
        var created = await CreateAsync(clients.Admin, first);
        await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId, "Second"));

        var response = await clients.Admin.GetAsync($"/api/admin/questionnaires/{created.Id}/download?version=1", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentDisposition!.FileName!.Trim('"').Should().Be($"{created.FhirId}-v1.json");
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(first);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(-1)]
    public async Task Download_UnknownVersion_Is404(int version)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId));

        var response = await clients.Admin.GetAsync($"/api/admin/questionnaires/{created.Id}/download?version={version}", Ct);

        await ExpectAsync(response, HttpStatusCode.NotFound, "Questionnaire.VersionNotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_UnknownQuestionnaire_Is404()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.GetAsync($"/api/admin/questionnaires/{Guid.CreateVersion7()}/download", Ct);

        await ExpectAsync(response, HttpStatusCode.NotFound, "Questionnaire.NotFound");
    }

    // ---- list and detail ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_Search_FindsByNameOrFhirIdInAnyCase()
    {
        var clients = await ClientsAsync();
        var token = Token();
        var byName = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("a"), $"Form {token}"));
        var byId = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir($"id-{token}-x", "Unrelated"));
        await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("c"), "Nothing"));

        var upper = await IdsAsync(clients.Admin, $"search={token.ToUpperInvariant()}");
        var lower = await IdsAsync(clients.Admin, $"search={token.ToLowerInvariant()}");

        upper.Should().BeEquivalentTo([byName.Id, byId.Id]);
        lower.Should().BeEquivalentTo([byName.Id, byId.Id]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("active", 1)]
    [InlineData("inactive", 2)]
    [InlineData("all", 3)]
    [InlineData("ACTIVE", 1)]
    public async Task List_Filter_ReturnsTheMatchingQuestionnaires(string filter, int expected)
    {
        var clients = await ClientsAsync();
        var token = Token();
        var active = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("a"), $"{token} one"));
        var two = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("b"), $"{token} two"));
        var three = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("c"), $"{token} three"));
        await clients.Admin.PutAsJsonAsync($"/api/admin/questionnaires/{two.Id}/active", new { active = false }, Ct);
        await clients.Admin.PutAsJsonAsync($"/api/admin/questionnaires/{three.Id}/active", new { active = false }, Ct);

        var ids = await IdsAsync(clients.Admin, $"search={token}&filter={filter}");

        ids.Should().HaveCount(expected);
        if (expected == 1)
        {
            ids.Should().Equal(active.Id);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_NoFilter_IsAll()
    {
        var clients = await ClientsAsync();
        var token = Token();
        await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("a"), $"{token} one"));

        (await IdsAsync(clients.Admin, $"search={token}")).Should().ContainSingle();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("name", false)]
    [InlineData("name", true)]
    [InlineData("fhirId", false)]
    [InlineData("fhirId", true)]
    public async Task List_SortByNameOrFhirId_OrdersTheRows(string sort, bool desc)
    {
        var clients = await ClientsAsync();
        var token = Token();
        var b = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir($"{token}-b", $"{token} b form"));
        var c = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir($"{token}-c", $"{token} C form"));
        var a = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir($"{token}-a", $"{token} a form"));

        var ids = await IdsAsync(clients.Admin, $"search={token}&sort={sort}&desc={desc.ToString().ToLowerInvariant()}");

        ids.Should().Equal(desc ? [c.Id, b.Id, a.Id] : [a.Id, b.Id, c.Id]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("usage")]
    [InlineData("active")]
    [InlineData("version")]
    [InlineData("updated")]
    public async Task List_OtherSortKeys_Work(string sort)
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.GetAsync($"/api/admin/questionnaires?sort={sort}&desc=true", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("sort=password")]
    [InlineData("sort=name;drop")]
    [InlineData("filter=bogus")]
    [InlineData("pageSize=101")]
    [InlineData("pageSize=0")]
    [InlineData("page=0")]
    public async Task List_UnknownSortOrFilterOrBadPaging_Is400(string query)
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.GetAsync($"/api/admin/questionnaires?{query}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_Paging_PagesDoNotOverlapAndCoverEveryRow()
    {
        var clients = await ClientsAsync();
        var token = Token();
        for (var i = 0; i < 5; i++)
        {
            await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("p"), $"{token} same name"));
        }

        var all = await IdsAsync(clients.Admin, $"search={token}&pageSize=100");
        var paged = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            paged.AddRange(await IdsAsync(clients.Admin, $"search={token}&pageSize=2&page={page}"));
        }

        paged.Should().Equal(all);
        paged.Should().OnlyHaveUniqueItems().And.HaveCount(5);
        var first = (await clients.Admin.GetFromJsonAsync<JsonObject>($"/api/admin/questionnaires?search={token}&pageSize=2", Ct))!;
        first["totalCount"]!.GetValue<int>().Should().Be(5);
        first["pageSize"]!.GetValue<int>().Should().Be(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_Row_CarriesTheFieldsOfTheListPage()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId));

        var row = (await clients.Admin.GetFromJsonAsync<JsonObject>($"/api/admin/questionnaires?search={created.FhirId}", Ct))!["items"]!.AsArray().Single()!;

        row["fhirId"]!.GetValue<string>().Should().Be(created.FhirId);
        row["versionNumber"]!.GetValue<int>().Should().Be(2);
        row["active"]!.GetValue<bool>().Should().BeTrue();
        row["usage"]!.GetValue<string>().Should().Be("CaseDescription");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Detail_UnknownId_Is404()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.GetAsync($"/api/admin/questionnaires/{Guid.CreateVersion7()}", Ct);

        await ExpectAsync(response, HttpStatusCode.NotFound, "Questionnaire.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Detail_AfterASave_NamesWhoUpdatedItAndWhen()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        _factory.Time.Advance(TimeSpan.FromMinutes(5));
        await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name = "Later", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" });

        var detail = await DetailAsync(clients.Admin, created.Id);

        detail["modifiedBy"]!.GetValue<Guid>().Should().Be(clients.AdminId);
        detail["modifiedOn"]!.GetValue<DateTimeOffset>().Should().Be(_factory.Time.GetUtcNow());
        detail["createdOn"]!.GetValue<DateTimeOffset>().Should().BeBefore(_factory.Time.GetUtcNow());
    }

    // ---- roles ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_SystemAdmin_IsAllowed()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("communityAdmin")]
    [InlineData("moderator")]
    [InlineData("member")]
    [InlineData("outsider")]
    public async Task Upload_NonAdmin_IsRefusedAndNothingIsStored(string role)
    {
        var clients = await ClientsAsync();
        var fhirId = TestQuestionnaires.NewId();
        var before = await CountAsync();

        var created = await ClientFor(clients, role).PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Fhir(fhirId)), Ct);

        created.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CountAsync()).Should().Be(before);
        (await _factory.WithDbContextAsync(db => db.Questionnaires.AnyAsync(q => q.FhirId == fhirId, Ct))).Should().BeFalse();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("communityAdmin")]
    [InlineData("moderator")]
    [InlineData("member")]
    [InlineData("outsider")]
    public async Task NewVersion_NonAdmin_IsRefusedAndTheVersionsStay(string role)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await UploadVersionAsync(ClientFor(clients, role), created, TestQuestionnaires.Fhir(created.FhirId), importAnyway: true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("communityAdmin")]
    [InlineData("moderator")]
    [InlineData("member")]
    [InlineData("outsider")]
    public async Task OtherEndpoints_NonAdmin_AreRefusedAndChangeNothing(string role)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var client = ClientFor(clients, role);
        var url = $"/api/admin/questionnaires/{created.Id}";

        var responses = new[]
        {
            await client.GetAsync("/api/admin/questionnaires", Ct),
            await client.GetAsync(url, Ct),
            await client.GetAsync($"{url}/versions", Ct),
            await client.GetAsync($"{url}/download", Ct),
            await client.PutAsJsonAsync($"{url}/active", new { active = true }, Ct),
            await SaveSettingsAsync(client, created.Id, 0, new { name = "Hacked", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "Template", templates = new[] { new { language = "en", text = "Hacked {a}" } } }),
        };

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Forbidden);
        var detail = await DetailAsync(clients.Admin, created.Id);
        detail["name"]!.GetValue<string>().Should().NotBe("Hacked");
        detail["active"]!.GetValue<bool>().Should().BeTrue();
        detail["revision"]!.GetValue<int>().Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NonAdmin_UnknownQuestionnaire_Is403WhileTheAdminGets404()
    {
        var clients = await ClientsAsync();
        var url = $"/api/admin/questionnaires/{Guid.CreateVersion7()}";

        (await clients.Member.GetAsync(url, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await clients.Admin.GetAsync(url, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Anonymous_IsRefusedWith401()
    {
        using var anonymous = _factory.CreateBrowser();

        (await anonymous.GetAsync("/api/admin/questionnaires", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- Q1 fix round ----

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("""{"resourceType":"Questionnaire","id":"dup-root","id":"other","item":[]}""")]
    [InlineData("""{"resourceType":"Questionnaire","id":"dup-item","item":[{"linkId":"1","linkId":"2"}]}""")]
    [InlineData("""{"resourceType":"Questionnaire","id":"dup-deep","item":[{"linkId":"1","extension":[{"url":"a","valueString":"x","valueString":"y"}]}]}""")]
    [InlineData("""{"resourceType":"Questionnaire","id":"dup-option","item":[{"linkId":"1","answerOption":[{"valueCoding":{"code":"1","code":"2"}}]}]}""")]
    public async Task Create_RepeatedPropertyName_Is400NotJsonAndStoresNothing(string content)
    {
        var clients = await ClientsAsync();
        var before = await CountAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Text(content)), Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.NotJson");
        (await CountAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_DeepRepeatedPropertyNameWithImportAnyway_Is400NotJsonAndTheVersionsStay()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var content = $$"""{"resourceType":"Questionnaire","id":"{{TestQuestionnaires.NewId("other")}}","item":[{"linkId":"1","extension":[{"url":"a","url":"b"}]}]}""";

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Text(content), importAnyway: true);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.NotJson");
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("a‮gnp.exe", "agnp.exe")]
    [InlineData("zero​width", "zerowidth")]
    public async Task Create_ControlOrFormCharactersInTheTitle_AreNotStoredInTheName(string title, string expected)
    {
        var clients = await ClientsAsync();

        var created = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId(), title));

        (await DetailAsync(clients.Admin, created.Id))["name"]!.GetValue<string>().Should().Be(expected);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_NulInTheTitle_Is400NameInvalidNotA500()
    {
        var clients = await ClientsAsync();
        var before = await CountAsync();

        var response = await clients.Admin.PostAsync(
            "/api/admin/questionnaires",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId(), "a\0b")),
            Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.NameInvalid");
        (await CountAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_NulInTheNameQuery_Is400NameInvalidNotA500()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync(
            "/api/admin/questionnaires?name=a%00b",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())),
            Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.NameInvalid");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("%E2%80%AEgnp", "gnp")]
    [InlineData("zero%E2%80%8Bwidth", "zerowidth")]
    public async Task Create_ControlOrFormCharactersInTheNameQuery_AreNotStored(string name, string expected)
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires?name={name}",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["id"]!.GetValue<Guid>();
        (await DetailAsync(clients.Admin, id))["name"]!.GetValue<string>().Should().Be(expected);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_LongTitleEndingInAnEmojiAtTheCut_IsStoredWholeCharactersOnly()
    {
        var clients = await ClientsAsync();
        var title = new string('a', Questionnaire.NameMaxLength - 1) + "\U0001F600";

        var created = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId(), title));

        (await DetailAsync(clients.Admin, created.Id))["name"]!.GetValue<string>().Should().Be(new string('a', Questionnaire.NameMaxLength - 1));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("a‮gnp", "agnp")]
    [InlineData("a​b", "ab")]
    public async Task SaveSettings_ControlOrFormCharactersInTheName_AreNotStored(string name, string expected)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name, usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DetailAsync(clients.Admin, created.Id))["name"]!.GetValue<string>().Should().Be(expected);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_NulInTheName_Is400NameInvalidAndChangesNothing()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var before = (await DetailAsync(clients.Admin, created.Id))["name"]!.GetValue<string>();

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name = "a\0b", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" });

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.NameInvalid");
        (await DetailAsync(clients.Admin, created.Id))["name"]!.GetValue<string>().Should().Be(before);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("UTF-8''%E2%80%AEgnp.json", "gnp.json", true)]
    [InlineData("UTF-8''zero%E2%80%8Bwidth.json", "zerowidth.json", true)]
    [InlineData("UTF-8''a%00b.json", null, true)]
    [InlineData("a\u0001b.json", "ab.json", false)]
    public async Task Create_ControlOrFormCharactersInTheMultipartFileName_AreNotStored(string value, string? expected, bool star)
    {
        var clients = await ClientsAsync();
        var bytes = TestQuestionnaires.Fhir(TestQuestionnaires.NewId());

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", UploadWithDisposition(bytes, star ? $"filename*={value}" : $"filename=\"{value}\""), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var id = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["id"]!.GetValue<Guid>();
        var stored = (await DetailAsync(clients.Admin, id))["currentVersion"]!["fileName"];
        if (expected is null)
        {
            stored.Should().BeNull();
        }
        else
        {
            stored.Should().NotBeNull();
            stored!.GetValue<string>().Should().Be(expected);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_LongFileNameEndingInAnEmojiAtTheCut_IsStoredWholeCharactersOnly()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var fileName = new string('a', QuestionnaireVersion.FileNameMaxLength - 1) + "\U0001F600";

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires/{created.Id}/versions",
            UploadWithDisposition(TestQuestionnaires.Fhir(created.FhirId), $"filename*=UTF-8''{Uri.EscapeDataString(fileName)}"),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await DetailAsync(clients.Admin, created.Id))["currentVersion"]!["fileName"]!.GetValue<string>()
            .Should().Be(new string('a', QuestionnaireVersion.FileNameMaxLength - 1));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_NonAsciiDigitsInABodySite_Is400()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name = "N", usage = "Annotation", bodySites = new[] { "C٧٧" }, textMode = "AnswerList" });

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.BodySiteInvalid");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("K-form")]
    [InlineData("form-K")]
    public async Task Create_KelvinSignInTheFileId_Is400FhirIdInvalid(string id)
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Fhir(id)), Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.FhirIdInvalid");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_KelvinSignInTheFhirIdOverride_Is400FhirIdInvalid()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires?fhirId={Uri.EscapeDataString("K-form")}",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())),
            Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.FhirIdInvalid");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddVersion_FileIdDiffersOnlyInCase_ReportsAndAuditsTheRewrite()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await UploadVersionAsync(clients.Admin, created, TestQuestionnaires.Fhir(created.FhirId.ToUpperInvariant()));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["idRewritten"]!.GetValue<bool>().Should().BeTrue();
        var entry = (await AuditAsync(created.Id)).Single(e => e.Action == "VersionAdded");
        JsonNode.Parse(entry.Payload)!["IdRewritten"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_UnderscoreInTheFileIdWithValidFhirIdOverride_IsStoredUnderTheOverride()
    {
        var clients = await ClientsAsync();
        var edited = TestQuestionnaires.NewId("lymphnode-cd");

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires?fhirId={edited}",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir("case_lymphnodes")),
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var id = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["id"]!.GetValue<Guid>();
        (await DetailAsync(clients.Admin, id))["fhirId"]!.GetValue<string>().Should().Be(edited);
        JsonNode.Parse(await StoredJsonAsync(id, 1))!["id"]!.GetValue<string>().Should().Be(edited);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("also_bad")]
    [InlineData("has space")]
    public async Task Create_UnderscoreInTheFileIdWithInvalidFhirIdOverride_Is400FhirIdInvalid(string fhirId)
    {
        var clients = await ClientsAsync();
        var before = await CountAsync();

        var response = await clients.Admin.PostAsync(
            $"/api/admin/questionnaires?fhirId={Uri.EscapeDataString(fhirId)}",
            TestQuestionnaires.Upload(TestQuestionnaires.Fhir("case_lymphnodes")),
            Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.FhirIdInvalid");
        (await CountAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_TwoRacingCreatesOfTheSameFhirId_OneWinsAndTheRestAnswerFhirIdTaken()
    {
        var clients = await ClientsAsync();
        var fhirId = TestQuestionnaires.NewId("race");
        var before = await CountAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            clients.Admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Fhir(fhirId)), Ct)));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1);
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            await ExpectAsync(loser, HttpStatusCode.Conflict, "Questionnaire.FhirIdTaken");
        }

        (await CountAsync()).Should().Be(before + 1);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Banned)]
    public async Task EveryEndpoint_SystemAdminWhoCannotAct_Is403AndChangesNothing(UnableToAct state)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var before = await CountAsync();
        var (blocked, account) = await _factory.SignedInClientAsync("qblocked", Ct, [Application.Accounts.Roles.Admin]);
        await _factory.MakeUnableToActAsync(account.Id, state);
        var url = $"/api/admin/questionnaires/{created.Id}";

        var responses = new[]
        {
            await blocked.GetAsync("/api/admin/questionnaires", Ct),
            await blocked.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())), Ct),
            await blocked.GetAsync(url, Ct),
            await SaveSettingsAsync(blocked, created.Id, 0, new { name = "Hacked", usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "Template", templates = new[] { new { language = "en", text = "Hacked {a}" } } }),
            await blocked.PutAsJsonAsync($"{url}/active", new { active = false }, Ct),
            await blocked.GetAsync($"{url}/versions", Ct),
            await UploadVersionAsync(blocked, created, TestQuestionnaires.Fhir(created.FhirId)),
            await blocked.GetAsync($"{url}/download", Ct),
        };

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Forbidden);
        (await CountAsync()).Should().Be(before);
        var detail = await DetailAsync(clients.Admin, created.Id);
        detail["name"]!.GetValue<string>().Should().NotBe("Hacked");
        detail["active"]!.GetValue<bool>().Should().BeTrue();
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AppDbContext_UserNameView_ExposesOnlyIdAndUserName()
    {
        var abstraction = typeof(Application.Abstractions.IAppDbContext);

        abstraction.GetProperties().Should().NotContain(p => p.PropertyType == typeof(IQueryable<User>), "no account entity is reachable");
        var view = abstraction.GetProperty(nameof(Application.Abstractions.IAppDbContext.UserNames))!.PropertyType.GetGenericArguments()[0];
        view.GetProperties().Select(p => p.Name).Should().BeEquivalentTo(nameof(Application.Abstractions.UserNameRow.Id), nameof(Application.Abstractions.UserNameRow.UserName));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AppDbContext_UserNameView_ResolvesNamesOfExistingAccountsOnly()
    {
        var account = await _factory.CreateAccountAsync("qnames", Ct);
        var missing = Guid.CreateVersion7();

        var rows = await _factory.WithDbContextAsync<List<Application.Abstractions.UserNameRow>>(async db =>
            await ((Application.Abstractions.IAppDbContext)db).UserNames.Where(u => u.Id == account.Id || u.Id == missing).ToListAsync(Ct));

        rows.Should().ContainSingle().Which.Should().Be(new Application.Abstractions.UserNameRow { Id = account.Id, UserName = account.UserName });
    }

    private static MultipartFormDataContent UploadWithDisposition(byte[] bytes, string fileNameParameter)
    {
        var part = new ByteArrayContent(bytes);
        part.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"file\"; {fileNameParameter}");
        return new MultipartFormDataContent { part };
    }

    // ---- Q2: text mode and templates ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_TemplatesPerLanguage_AreStoredAndReadBackInTheDetail()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var templates = new[] { new { language = "de", text = "Material: {mat}\nSymptome: {sym}" }, new { language = "en", text = "Material: {mat}" } };

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, Settings("Template", templates));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var saved = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        TemplatesOf(saved).Should().Equal(("de", "Material: {mat}\nSymptome: {sym}"), ("en", "Material: {mat}"));
        var detail = await DetailAsync(clients.Admin, created.Id);
        detail["textMode"]!.GetValue<string>().Should().Be("Template");
        TemplatesOf(detail).Should().Equal(("de", "Material: {mat}\nSymptome: {sym}"), ("en", "Material: {mat}"));
        (await VersionsAsync(clients.Admin, created.Id)).Should().ContainSingle("a template is a setting, not a version");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_NewQuestionnaire_IsSummaryWithoutTemplates()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var detail = await DetailAsync(clients.Admin, created.Id);

        detail["textMode"]!.GetValue<string>().Should().Be("Summary");
        detail["templates"]!.AsArray().Should().BeEmpty();
    }

    // Plain text, stored as written: markup is not stripped or escaped here, because it is only ever rendered as text.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<b>{mat}</b><script>alert(1)</script>", "<b>{mat}</b><script>alert(1)</script>")]
    [InlineData("  Line one  \r\nLine two\r\n\r\n", "Line one\nLine two")]
    [InlineData("A‮evil​\nB\u0007", "Aevil\nB")]
    [InlineData("\n\nMiddle\n\n\nEnd\n", "Middle\n\n\nEnd")]
    public async Task SaveSettings_TemplateText_IsCleanedLineByLineAndKeptAsPlainText(string text, string expected)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, Settings("Template", [new { language = "en", text }]));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        TemplatesOf(await DetailAsync(clients.Admin, created.Id)).Should().Equal(("en", expected));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_TemplateAtTheCap_IsStoredOneOverIs400()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var atCap = await SaveSettingsAsync(clients.Admin, created.Id, 0, Settings("Template", [new { language = "en", text = new string('x', 4000) }]));
        var over = await SaveSettingsAsync(clients.Admin, created.Id, 1, Settings("Template", [new { language = "en", text = new string('y', 4001) }]));

        atCap.StatusCode.Should().Be(HttpStatusCode.OK);
        await ExpectAsync(over, HttpStatusCode.BadRequest, "Questionnaire.TemplateLength");
        TemplatesOf(await DetailAsync(clients.Admin, created.Id)).Single().Text.Should().HaveLength(4000);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("it", "x", "Questionnaire.TemplateLanguageInvalid")]
    [InlineData("EN", "x", "Questionnaire.TemplateLanguageInvalid")]
    [InlineData("en-GB", "x", "Questionnaire.TemplateLanguageInvalid")]
    [InlineData("", "x", "Questionnaire.TemplateLanguageInvalid")]
    [InlineData(null, "x", "Questionnaire.TemplateLanguageInvalid")]
    [InlineData("en", "a\0b", "Questionnaire.TemplateInvalid")]
    public async Task SaveSettings_InvalidTemplate_Is400WithItsCodeAndChangesNothing(string? language, string text, string code)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, Settings("Template", [new { language, text }]));

        await ExpectAsync(response, HttpStatusCode.BadRequest, code);
        var detail = await DetailAsync(clients.Admin, created.Id);
        detail["revision"]!.GetValue<int>().Should().Be(0);
        detail["templates"]!.AsArray().Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_TwoTemplatesForOneLanguage_Is400()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 0, Settings("Template", [new { language = "de", text = "a" }, new { language = "de", text = "b" }]));

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.TemplateLanguageTwice");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_EmptyTemplateText_DropsThatLanguage()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        await SaveSettingsAsync(clients.Admin, created.Id, 0, Settings("Template", [new { language = "en", text = "{a}" }, new { language = "fr", text = "{b}" }]));

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 1, Settings("Template", [new { language = "en", text = "{a}" }, new { language = "fr", text = "  \n " }]));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        TemplatesOf(await DetailAsync(clients.Admin, created.Id)).Should().Equal(("en", "{a}"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_TemplateChanged_IsAuditedByFieldNameWithoutTheText()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var name = (await DetailAsync(clients.Admin, created.Id))["name"]!.GetValue<string>();

        await SaveSettingsAsync(clients.Admin, created.Id, 0, new { name, usage = "CaseDescription", bodySites = Array.Empty<string>(), textMode = "Summary", templates = new[] { new { language = "en", text = "Secret {x}" } } });

        var entry = (await AuditAsync(created.Id)).Single(e => e.Action == "SettingsChanged");
        JsonNode.Parse(entry.Payload)!["Fields"]!.AsArray().Select(f => f!.GetValue<string>()).Should().BeEquivalentTo("Templates");
        entry.Payload.Should().NotContain("Secret");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_SameTemplatesAgain_KeepsTheRevision()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        var settings = Settings("Template", [new { language = "en", text = "{a}" }]);
        await SaveSettingsAsync(clients.Admin, created.Id, 0, settings);

        var response = await SaveSettingsAsync(clients.Admin, created.Id, 1, settings);

        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["revision"]!.GetValue<int>().Should().Be(1);
    }

    // QPREV1: the new mode is stored as a string, so it round-trips through the settings API without a migration.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveSettings_AllThreeTextModes_RoundTrip()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var revision = 0;
        foreach (var mode in new[] { "AnswerList", "Template", "Summary" })
        {
            (await SaveSettingsAsync(clients.Admin, created.Id, revision, Settings(mode, [])))
                .StatusCode.Should().Be(HttpStatusCode.OK, mode);
            revision++;
            (await DetailAsync(clients.Admin, created.Id))["textMode"]!.GetValue<string>().Should().Be(mode);
        }

        (await SaveSettingsAsync(clients.Admin, created.Id, revision, Settings("Compact", [])))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "an unknown mode is still refused");
    }

    // QPREV1: a row whose stored settings JSON has no TextMode key (and no Templates) still reads, and reads as before: EF gives a missing
    // JSON property the CLR default of its type, i.e. AnswerList, not the property's initial value Summary (that default is only for new rows).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Detail_StoredSettingsWithoutTextModeKey_StillReads()
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);
        await _factory.WithDbContextAsync(async db =>
        {
            var postgres = db.Database.ProviderName!.Contains("Npgsql", StringComparison.OrdinalIgnoreCase);
            var sql = postgres
                ? $"UPDATE questionnaires SET settings = '{{{{\"BodySites\":[\"C77\"]}}}}' WHERE id = '{created.Id}'"
                : $"UPDATE \"Questionnaires\" SET \"Settings\" = '{{{{\"BodySites\":[\"C77\"]}}}}' WHERE \"Id\" = '{created.Id.ToString().ToUpperInvariant()}'";
            (await db.Database.ExecuteSqlRawAsync(sql, Ct)).Should().Be(1);
            return 0;
        });

        var detail = await DetailAsync(clients.Admin, created.Id);

        detail["textMode"]!.GetValue<string>().Should().Be("AnswerList");
        detail["bodySites"]!.AsArray().Select(x => x!.GetValue<string>()).Should().Equal("C77");
        // Templates were not stored either: the API sends null for them (the Q2 migration wrote [] into every real row, so the UI never meets this).
        (detail["templates"] is null || detail["templates"]!.AsArray().Count == 0).Should().BeTrue();
    }

    // The break "a non-admin writes a template": every other role is refused and nothing is stored.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("communityAdmin")]
    [InlineData("moderator")]
    [InlineData("member")]
    [InlineData("outsider")]
    public async Task SaveSettings_NonAdminWritesATemplate_Is403AndNothingIsStored(string role)
    {
        var clients = await ClientsAsync();
        var created = await CreateAsync(clients.Admin);

        var response = await SaveSettingsAsync(ClientFor(clients, role), created.Id, 0, Settings("Template", [new { language = "en", text = "Hacked {a}" }]));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var detail = await DetailAsync(clients.Admin, created.Id);
        detail["textMode"]!.GetValue<string>().Should().Be("Summary");
        detail["templates"]!.AsArray().Should().BeEmpty();
        detail["revision"]!.GetValue<int>().Should().Be(0);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Annotation")]
    [InlineData("annotation")]
    public async Task List_UsageFilter_ReturnsOnlyThatUsage(string usage)
    {
        var clients = await ClientsAsync();
        var token = Token();
        var annotation = await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("a"), $"{token} one"));
        await CreateAsync(clients.Admin, TestQuestionnaires.Fhir(TestQuestionnaires.NewId("b"), $"{token} two"));
        var name = (await DetailAsync(clients.Admin, annotation.Id))["name"]!.GetValue<string>();
        await SaveSettingsAsync(clients.Admin, annotation.Id, 0, new { name, usage = "Annotation", bodySites = Array.Empty<string>(), textMode = "AnswerList" });

        var ids = await IdsAsync(clients.Admin, $"search={token}&usage={usage}");

        ids.Should().Equal(annotation.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_UnknownUsage_Is400()
    {
        var clients = await ClientsAsync();

        var response = await clients.Admin.GetAsync("/api/admin/questionnaires?usage=Other", Ct);

        await ExpectAsync(response, HttpStatusCode.BadRequest, "Questionnaire.UnknownUsage");
    }

    private static object Settings(string textMode, object[] templates) =>
        new { name = "Templated", usage = "CaseDescription", bodySites = Array.Empty<string>(), textMode, templates };

    private static List<(string Language, string Text)> TemplatesOf(JsonObject json) =>
        json["templates"]!.AsArray().Select(t => (t!["language"]!.GetValue<string>(), t["text"]!.GetValue<string>())).ToList();

    // ---- helpers ----

    private static HttpClient ClientFor(Clients clients, string role) => role switch
    {
        "communityAdmin" => clients.CommunityAdmin,
        "moderator" => clients.Moderator,
        "member" => clients.Member,
        _ => clients.Outsider,
    };

    private static string Token() => $"t{Guid.NewGuid().ToString("N")[..10]}";

    private Task<Clients> ClientsAsync() => ClientsByHost.GetOrAdd(_factory, CreateClientsAsync);

    private static async Task<Clients> CreateClientsAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var (admin, adminAccount) = await factory.SignedInClientAsync("qadmin", ct, [Application.Accounts.Roles.Admin]);
        var community = await factory.CreateCommunityAsync(ct, "Questionnaire roles");
        var group = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, ct);
        var (communityAdmin, communityAdminAccount) = await factory.SignedInClientAsync("qcadm", ct);
        await factory.AddMembershipAsync(community.Id, communityAdminAccount.Id, CommunityRole.Admin, ct);
        var (moderator, moderatorAccount) = await factory.SignedInClientAsync("qmod", ct);
        await factory.AssignModeratorAsync(group.Id, moderatorAccount.Id, ct);
        var (member, memberAccount) = await factory.SignedInClientAsync("qmember", ct);
        await factory.AddMembershipAsync(community.Id, memberAccount.Id, CommunityRole.Member, ct);
        var (outsider, _) = await factory.SignedInClientAsync("qoutsider", ct);
        return new Clients(admin, adminAccount.Id, communityAdmin, moderator, member, outsider);
    }

    private async Task<Created> CreateAsync(HttpClient admin, byte[]? file = null)
    {
        var bytes = file ?? TestQuestionnaires.Fhir(TestQuestionnaires.NewId());
        var response = await admin.PostAsync("/api/admin/questionnaires", TestQuestionnaires.Upload(bytes), Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        return new Created(json["id"]!.GetValue<Guid>(), json["fhirId"]!.GetValue<string>());
    }

    private Task<HttpResponseMessage> UploadVersionAsync(HttpClient client, Created questionnaire, byte[] file, bool importAnyway = false) =>
        client.PostAsync(
            $"/api/admin/questionnaires/{questionnaire.Id}/versions{(importAnyway ? "?importAnyway=true" : string.Empty)}",
            TestQuestionnaires.Upload(file),
            Ct);

    private Task<HttpResponseMessage> SaveSettingsAsync(HttpClient client, Guid id, int revision, object settings)
    {
        var body = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(settings))!.AsObject();
        body["revision"] = revision;
        return client.PutAsJsonAsync($"/api/admin/questionnaires/{id}/settings", body, Ct);
    }

    private async Task<JsonObject> DetailAsync(HttpClient admin, Guid id) =>
        (await admin.GetFromJsonAsync<JsonObject>($"/api/admin/questionnaires/{id}", Ct))!;

    private async Task<List<JsonNode>> VersionsAsync(HttpClient admin, Guid id) =>
        (await admin.GetFromJsonAsync<JsonArray>($"/api/admin/questionnaires/{id}/versions", Ct))!.Select(v => v!).ToList();

    private async Task<List<Guid>> IdsAsync(HttpClient admin, string query)
    {
        var json = await admin.GetFromJsonAsync<JsonObject>($"/api/admin/questionnaires?{query}", Ct);
        return json!["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();
    }

    private static async Task<JsonObject> ExpectAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(status, text);
        var problem = JsonNode.Parse(text)!.AsObject();
        problem["code"]!.GetValue<string>().Should().Be(code, text);
        return problem;
    }

    private Task<int> CountAsync() => _factory.WithDbContextAsync(db => db.Questionnaires.CountAsync(Ct));

    private Task<string> StoredJsonAsync(Guid id, int number) =>
        _factory.WithDbContextAsync(db => db.QuestionnaireVersions.Where(v => v.QuestionnaireId == id && v.Number == number).Select(v => v.Json).SingleAsync(Ct));

    private Task<List<iPath.Domain.Audit.AuditLogEntry>> AuditAsync(Guid id) =>
        _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == "Questionnaire" && e.ObjectId == id.ToString()).OrderBy(e => e.Id).ToListAsync(Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteQuestionnaireTests(SqliteApiFactory factory) : QuestionnaireTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresQuestionnaireTests(PostgresApiFactory factory) : QuestionnaireTests(factory), IClassFixture<PostgresApiFactory>;
