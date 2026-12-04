using System.Net;
using System.Net.Http.Headers;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Security;

// X7 (H1 rule U): an upload endpoint answers who may before it reads the multipart body. A caller without the right gets 403 (or the
// 404 of a case it does not see) for a body without a file, never 400 or 413. (A body that is not multipart at all is refused by
// the route's Accepts metadata with 415 before any handler runs; that says nothing about the caller's rights.)
public abstract class UploadAccessFirstTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("questionnaire")]
    [InlineData("questionnaire-version")]
    [InlineData("case-image-reader")]
    [InlineData("case-image-outsider")]
    public async Task Upload_CallerWithoutTheRight_RefusedBeforeTheBodyIsRead(string upload)
    {
        var (owner, ownerAccount) = await _factory.SignedInClientAsync("upload-owner", Ct);
        var (caller, callerAccount) = await _factory.SignedInClientAsync("upload-caller", Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "Upload first");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        await _factory.AddMembershipAsync(community.Id, ownerAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddGroupMemberAsync(group.Id, ownerAccount.Id, Ct);
        if (upload == "case-image-reader")
        {
            await _factory.AddMembershipAsync(community.Id, callerAccount.Id, CommunityRole.Member, Ct);
            await _factory.AddGroupMemberAsync(group.Id, callerAccount.Id, Ct);
        }

        var @case = await _factory.CreateCaseAsync(group.Id, ownerAccount.Id, CaseState.Published, Ct);
        var url = upload switch
        {
            "questionnaire" => "/api/admin/questionnaires",
            "questionnaire-version" => $"/api/admin/questionnaires/{Guid.CreateVersion7()}/versions",
            _ => $"/api/cases/{@case.Id}/images",
        };

        var withoutFile = await caller.PostAsync(url, FieldsOnly(), Ct);

        var expected = upload == "case-image-outsider" ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden;
        withoutFile.StatusCode.Should().Be(expected, await withoutFile.Content.ReadAsStringAsync(Ct));
        (await owner.PostAsync($"/api/cases/{@case.Id}/images", FieldsOnly(), Ct)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "an allowed caller still learns that the file is missing");
    }

    // Fix round N4 (rule U): a system admin naming a missing questionnaire gets its 404 before the body is read (no 400 for the missing file).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task QuestionnaireVersion_SystemAdminMissingQuestionnaire_404BeforeTheBodyIsRead()
    {
        var (admin, _) = await _factory.SignedInClientAsync("upload-admin", Ct, Application.Accounts.Roles.Admin);

        var response = await admin.PostAsync($"/api/admin/questionnaires/{Guid.CreateVersion7()}/versions", FieldsOnly(), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync(Ct));
    }

    private static MultipartFormDataContent FieldsOnly()
    {
        var form = new MultipartFormDataContent();
        var field = new StringContent("value");
        field.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "note" };
        form.Add(field);
        return form;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteUploadAccessFirstTests(SqliteApiFactory factory) : UploadAccessFirstTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresUploadAccessFirstTests(PostgresApiFactory factory) : UploadAccessFirstTests(factory), IClassFixture<PostgresApiFactory>;
