using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using ImageMagick;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Cases;

// CE1, the write side through HTTP: who may create, edit, publish, unpublish and discard; drafts only for their sender;
// uploads (type by header, size cap, pixel limit), order and cover, removal, and the version check. Each test makes its
// own cases in one shared scene: an Inherit group of the home community, with every role around it.
public abstract class CaseEntryTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<Scene>> Scenes = new();

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = CaseAccessTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<ContentRole> Roles() => new(Enum.GetValues<ContentRole>());

    // The CE1 rule: a draft is its sender's alone; every other state as P1a decided.
    public static bool Visible(CaseState state, ContentRole role) =>
        state == CaseState.Draft ? role == ContentRole.Owner : CaseAccessTests.Visible(state, role);

    public static bool IsEditor(CaseState state, ContentRole role) =>
        state == CaseState.Draft
            ? role == ContentRole.Owner
            : role is ContentRole.Owner or ContentRole.Moderator or ContentRole.CommunityAdminHome or ContentRole.SystemAdmin;

    // Effective members of the scene's Inherit group: the community's members, its admin included.
    public static bool IsMember(ContentRole role) => role is ContentRole.Owner or ContentRole.Member or ContentRole.CommunityAdminHome or ContentRole.Moderator;

    // R34: an effective member, or the system admin (a community admin of the home community is a member of the scene's Inherit group).
    public static bool MayStart(ContentRole role) => IsMember(role) || role == ContentRole.SystemAdmin;

    private static HttpStatusCode Expected(CaseState state, ContentRole role, Func<bool> allowedInState, HttpStatusCode success) =>
        !Visible(state, role) ? HttpStatusCode.NotFound
        : !IsEditor(state, role) ? HttpStatusCode.Forbidden
        : allowedInState() ? success
        : HttpStatusCode.Conflict;

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Roles))]
    public async Task StartCase_ByRole_OnlyMembersAndTheSystemAdminCreateADraft(ContentRole role)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[role].PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "New", caseType = "biopsy" }, Ct);

        var expected = MayStart(role) ? HttpStatusCode.Created
            : CaseAccessTests.SeesGroup(role) ? HttpStatusCode.Forbidden
            : HttpStatusCode.NotFound;
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        if (expected == HttpStatusCode.Created)
        {
            var created = (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
            var stored = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id, Ct));
            stored.Should().BeEquivalentTo(new { State = CaseState.Draft, OwnerId = scene.Ids[role], GroupId = scene.Group, Title = "New", CaseType = "biopsy" });
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartCase_WithoutTitleOrContent_IsAnUntitledDraftThatCannotBePublished()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];

        var created = await StartAsync(owner, scene.Group, title: null);
        var publish = await owner.PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version = created.Version }, Ct);

        publish.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await publish.ProblemCodeAsync(Ct)).Should().Be("Case.ContentRequired");
        (await DetailsAsync(owner, created.Id)).Should().BeEquivalentTo(new { Title = string.Empty, State = CaseState.Draft });
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task EditCase_ByStateAndRole_OnlyEditorsAndNotRemoved(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var response = await scene.Clients[role].PutAsJsonAsync(
            $"/api/cases/{created.Id}",
            new { version = created.Version, title = "Edited", accessionNo = "A-9", caseType = "cytology", description = "Edited text" },
            Ct);

        var expected = Expected(state, role, () => state != CaseState.Removed, HttpStatusCode.OK);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var stored = await StoredAsync(created.Id);
        stored.Title.Should().Be(expected == HttpStatusCode.OK ? "Edited" : created.Title);
        if (expected == HttpStatusCode.OK)
        {
            stored.Should().BeEquivalentTo(new { AccessionNo = "A-9", CaseType = "cytology", Description = "Edited text", Version = created.Version + 1 });
            var audit = await CaseAuditAsync(created.Id);
            audit.Should().ContainSingle(e => e.Action == "Edited" && e.UserId == scene.Ids[role].ToString());
            audit.Single(e => e.Action == "Edited").Payload.Should().NotContain("Edited text", "the audit names fields, not case content");
        }
    }

    // SUB1: the subtitle is typed on start and edit and read in the case and the list item; null on an edit clears it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Subtitle_StartEditAndClear_IsInTheCaseAndTheListItem()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var started = await owner.PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "With subtitle", subtitle = "  Colon biopsy 2024  " }, Ct);
        started.StatusCode.Should().Be(HttpStatusCode.Created, await started.Content.ReadAsStringAsync(Ct));
        var created = (await started.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
        (await DetailsAsync(owner, created.Id)).Subtitle.Should().Be("Colon biopsy 2024");

        var edited = await owner.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "With subtitle", subtitle = "Rectum" }, Ct);
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync(Ct));
        var answer = (await edited.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
        (await owner.PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version = answer.Version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DetailsAsync(owner, created.Id)).Subtitle.Should().Be("Rectum");
        (await ListAsync(owner, scene.Group)).Items.Single(i => i.Id == created.Id).Subtitle.Should().Be("Rectum");

        var omitted = await owner.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = (await DetailsAsync(owner, created.Id)).Version, title = "Renamed" }, Ct);
        omitted.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DetailsAsync(owner, created.Id)).Subtitle.Should().Be("Rectum");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Subtitle_EditWithBlank_ClearsItInTheCaseAndTheListItem(string blank)
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct, subtitle: "Rectum");

        var cleared = await owner.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = created.Title, subtitle = blank }, Ct);

        cleared.StatusCode.Should().Be(HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync(Ct));
        (await DetailsAsync(owner, created.Id)).Subtitle.Should().BeNull();
        (await ListAsync(owner, scene.Group)).Items.Single(i => i.Id == created.Id).Subtitle.Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false, "two\nlines", "Case.SubtitleLineBreak")]
    [InlineData(false, null, "Case.SubtitleLength")]
    [InlineData(true, "two\nlines", "Case.SubtitleLineBreak")]
    [InlineData(true, null, "Case.SubtitleLength")]
    public async Task Subtitle_LineBreakOrTooLong_400WithTheTypedErrorOnPostAndPut(bool edit, string? subtitle, string code)
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var typed = subtitle ?? new string('x', Case.SubtitleMaxLength + 1);
        var existing = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct, subtitle: "Keep");

        var response = edit
            ? await owner.PutAsJsonAsync($"/api/cases/{existing.Id}", new { version = existing.Version, title = "Bad subtitle", subtitle = typed }, Ct)
            : await owner.PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "Bad subtitle", subtitle = typed }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        (await DetailsAsync(owner, existing.Id)).Subtitle.Should().Be("Keep");
    }

    // WIZFIX1: the wizard's path for a title-less case: start, upload, publish is refused for content, then the title is saved on the version GET shows.
    // The refusal changes nothing, so no 409 comes from it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TitlelessDraft_UploadPublishRefusedThenTitle_SavesOnTheVersionGetShows()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var started = await StartAsync(owner, scene.Group, null);
        await UploadOkAsync(owner, started.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "one.png");
        var shown = await DetailsAsync(owner, started.Id);

        var publish = await owner.PostAsJsonAsync($"/api/cases/{started.Id}/publish", new { version = shown.Version }, Ct);
        var after = await DetailsAsync(owner, started.Id);
        var edit = await owner.PutAsJsonAsync($"/api/cases/{started.Id}", new { version = after.Version, title = "Now with a title", subtitle = "" }, Ct);

        publish.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await publish.ProblemCodeAsync(Ct)).Should().Be("Case.ContentRequired");
        after.Version.Should().Be(shown.Version);
        edit.StatusCode.Should().Be(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync(Ct));
    }

    // Break: the version check removed from EditCaseHandler.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_StaleVersion_409AndNothingChanges()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var moderator = scene.Clients[ContentRole.Moderator];
        var first = await moderator.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "First editor" }, Ct);
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await scene.Clients[ContentRole.Owner].PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Second editor" }, Ct);

        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await second.ProblemCodeAsync(Ct)).Should().Be("Case.VersionConflict");
        (await StoredAsync(created.Id)).Title.Should().Be("First editor");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_VersionFromTheDetails_ChainsEdits()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "One");

        var details = await DetailsAsync(owner, created.Id);
        var edited = await owner.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = details.Version, title = "Two" }, Ct);
        var answer = (await edited.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
        var again = await owner.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = answer.Version, title = "Three" }, Ct);

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DetailsAsync(owner, created.Id)).Title.Should().Be("Three");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task PublishCase_ByStateAndRole_EditorsFromDraftOrUnpublished(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var response = await scene.Clients[role].PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version = created.Version }, Ct);

        var expected = Expected(state, role, () => state is CaseState.Draft or CaseState.Unpublished, HttpStatusCode.OK);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        (await StoredAsync(created.Id)).State.Should().Be(expected == HttpStatusCode.OK ? CaseState.Published : state);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task UnpublishCase_ByStateAndRole_EditorsFromPublished(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var response = await scene.Clients[role].PostAsync($"/api/cases/{created.Id}/unpublish", null, Ct);

        var expected = Expected(state, role, () => state == CaseState.Published, HttpStatusCode.OK);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        (await StoredAsync(created.Id)).State.Should().Be(expected == HttpStatusCode.OK ? CaseState.Unpublished : state);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PublishCase_StaleVersion_409AndStaysUnpublished()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Unpublished, Ct);
        var moderator = scene.Clients[ContentRole.Moderator];
        (await moderator.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Changed meanwhile" }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await scene.Clients[ContentRole.Owner].PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version = created.Version }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.VersionConflict");
        (await StoredAsync(created.Id)).State.Should().Be(CaseState.Unpublished);
    }

    // CE1 fix round, item 1. An owner who left the group keeps reading and discarding, nothing else. Break: the
    // membership check dropped from ContentAccess.RightsAsync.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CaseState.Draft)]
    [InlineData(CaseState.Unpublished)]
    public async Task ExMember_OwnCase_ReadAndDiscardOnly(CaseState state)
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("leaver", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var created = await _factory.CreateCaseAsync(scene.Group, account.Id, state, Ct);
        await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == account.Id)), Ct);

        var details = await DetailsAsync(client, created.Id);
        var edit = await client.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Edited after leaving" }, Ct);
        var upload = await UploadAsync(client, created.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "late.png");
        var publish = await client.PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version = created.Version }, Ct);
        var discard = await client.DeleteAsync($"/api/cases/{created.Id}", Ct);

        details.Can.Should().Be(new CaseRightsDto(false, false, false, false, state == CaseState.Draft, false));
        (edit.StatusCode, upload.StatusCode, publish.StatusCode).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
        discard.StatusCode.Should().Be(state == CaseState.Draft ? HttpStatusCode.NoContent : HttpStatusCode.Conflict);
    }

    // R34 review m-1: an owner who left the group keeps what an ex-member has, unless it is the system admin or an admin of the
    // GROUP's community; an admin of another community adds nothing. Break: the community clause of MayStartCaseAsync
    // widened to any community.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OwnDraft_OwnerLeftAndAdministersAnotherCommunity_ReadAndDiscardOnly()
    {
        var scene = await SceneAsync();
        var elsewhere = await _factory.CreateCommunityAsync(Ct, "Admin elsewhere");
        var (client, account) = await _factory.SignedInClientAsync("leaveradmin", Ct);
        var own = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Own, Ct);
        var created = await _factory.CreateCaseAsync(own.Id, account.Id, CaseState.Draft, Ct);
        await _factory.AddMembershipAsync(elsewhere.Id, account.Id, CommunityRole.Admin, Ct);

        var edit = await client.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Edited" }, Ct);
        var upload = await UploadAsync(client, created.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "late.png");
        var publish = await client.PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version = created.Version }, Ct);
        var discard = await client.DeleteAsync($"/api/cases/{created.Id}", Ct);

        (edit.StatusCode, upload.StatusCode, publish.StatusCode).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
        discard.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OwnDraft_OwnerAdministersTheGroupsCommunityWithoutBeingAMember_MayEdit()
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("ownadmin", Ct);
        var own = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Own, Ct);
        var created = await _factory.CreateCaseAsync(own.Id, account.Id, CaseState.Draft, Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Admin, Ct);

        var edit = await client.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Edited by its admin owner" }, Ct);

        edit.StatusCode.Should().Be(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync(Ct));
    }

    // CE1 fix round, item 6: two edits read the same version; the second save to arrive must fail in the database
    // (the code's check passed for both). Fails when Case.Version is no concurrency token.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_ConcurrentEditOnTheSameVersion_TheLaterSave409()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        HttpResponseMessage? first = null;
        _factory.Faults.BeforeCaseSave(created.Id, async () =>
            first = await scene.Clients[ContentRole.Moderator].PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "First editor" }, Ct));

        var second = await scene.Clients[ContentRole.Owner].PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Second editor" }, Ct);

        first!.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await second.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");
        (await StoredAsync(created.Id)).Title.Should().Be("First editor");
    }

    // CE1 fix round, item 2: a save that fails after the blob was written takes the blob with it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_SaveFails_BlobDeleted()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Failing save");
        _factory.Faults.BeforeCaseSave(created.Id, () => throw new InvalidOperationException("Simulated save failure"));

        var response = await UploadAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "lost.png");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == created.Id, Ct))).Should().Be(0);
        BlobFiles(created.Id).Should().BeEmpty();
    }

    // CE1 fix round, item 2: the draft is discarded between the upload's reads and its save. The upload fails loudly
    // (409), its blob is deleted, and the draft is gone.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_DraftDiscardedMeanwhile_409AndNoBlobLeft()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Race");
        HttpResponseMessage? discard = null;
        _factory.Faults.BeforeCaseSave(created.Id, async () => discard = await owner.DeleteAsync($"/api/cases/{created.Id}", Ct));

        var response = await UploadAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "race.png");

        discard!.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.Cases.AnyAsync(c => c.Id == created.Id, Ct))).Should().BeFalse();
        BlobFiles(created.Id).Should().BeEmpty();
    }

    // CE1 fix round, item 3.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("photo\u202Egnp.jpg", "photognp.jpg")]
    [InlineData("C:\\scans\\slide 1.png", "slide 1.png")]
    [InlineData("dir/sub/x.png", "x.png")]
    [InlineData("zero\u200Bwidth.png", "zerowidth.png")]
    [InlineData("cafe\u0301.png", "caf\u00E9.png")]
    public async Task UploadImage_FileName_Cleaned(string sent, string stored)
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Names");

        var image = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), sent);

        image.OriginalFileName.Should().Be(stored);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("a\u0000b.png")]
    [InlineData("\u200B\u202E")]
    [InlineData("folder\\")]
    public async Task UploadImage_FileNameNulOrNothingLeft_400(string sent)
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Bad names");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "file", FileNameStar = sent };
        form.Add(file);

        var response = await owner.PostAsync($"/api/cases/{created.Id}/images", form, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be("Image.FileNameInvalid");
        BlobFiles(created.Id).Should().BeEmpty();
    }

    // CE1 fix round, item 6: the cap is checked while the body streams. The body is eight times the cap and is
    // produced as it is read; the server stops reading soon after the cap, so far fewer bytes than the body are read.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_BodyFarOverTheCap_RefusedWithoutReadingItAll()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Streaming");
        var body = new GeneratedStream(TestContent.ImageBytes(MagickFormat.Png, 16, 16), ApiFactory.MaxUploadBytes * 8);
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(body);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "endless.png");

        HttpResponseMessage response;
        try
        {
            response = await owner.PostAsync($"/api/cases/{created.Id}/images", form, Ct);
        }
        catch (HttpRequestException)
        {
            response = new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge);
        }

        if (response.StatusCode != HttpStatusCode.RequestEntityTooLarge)
        {
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await response.ProblemCodeAsync(Ct)).Should().Be("Image.TooLarge");
        }

        body.BytesRead.Should().BeLessThan(ApiFactory.MaxUploadBytes * 4, "the server stops reading near the cap");
        BlobFiles(created.Id).Should().BeEmpty();
    }

    // CE1 fix round, item 2: the daily sweep removes blob files no image row names, once they are a day old.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OrphanBlobSweep_OldFileWithoutRow_DeletedOthersKept()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Sweep");
        var kept = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "kept.png");
        var folder = Path.Combine(_factory.FilesRoot, "blobs", "cases", created.Id.ToString("N"));
        var orphan = Path.Combine(folder, Guid.CreateVersion7().ToString("N"));
        var fresh = Path.Combine(folder, Guid.CreateVersion7().ToString("N"));
        await File.WriteAllBytesAsync(orphan, [1, 2, 3], Ct);
        await File.WriteAllBytesAsync(fresh, [1, 2, 3], Ct);
        var now = _factory.Time.GetUtcNow().UtcDateTime;
        File.SetLastWriteTimeUtc(orphan, now.AddDays(-2));
        File.SetLastWriteTimeUtc(fresh, now.AddHours(-1));
        File.SetLastWriteTimeUtc(BlobPath(created.Id, kept.Id), now.AddDays(-2));

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var sweep = scope.ServiceProvider.GetServices<global::iPath.Infrastructure.Jobs.IDailyCleanup>().Single(c => c.Name == "OrphanBlobs");
            await sweep.RunAsync(scope.ServiceProvider, Ct);
        }

        (File.Exists(orphan), File.Exists(fresh), File.Exists(BlobPath(created.Id, kept.Id))).Should().Be((false, true, true));
    }

    // Only the owner discards, and only a draft; editors of a published case get 403, the owner 409.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task DiscardCase_ByStateAndRole_OwnerOfADraftOnly(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var response = await scene.Clients[role].DeleteAsync($"/api/cases/{created.Id}", Ct);

        var expected = !Visible(state, role) ? HttpStatusCode.NotFound
            : role != ContentRole.Owner ? HttpStatusCode.Forbidden
            : state == CaseState.Draft ? HttpStatusCode.NoContent
            : HttpStatusCode.Conflict;
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var exists = await _factory.WithDbContextAsync(db => db.Cases.AnyAsync(c => c.Id == created.Id, Ct));
        exists.Should().Be(expected != HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DiscardCase_DraftWithImages_DeletesRowsAndFilesAndIsAudited()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "To discard");
        var image = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png), "a.png");
        (await owner.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await owner.DeleteAsync($"/api/cases/{created.Id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var rows = await _factory.WithDbContextAsync(async db => (
            await db.CaseDocuments.CountAsync(d => d.CaseId == created.Id, Ct),
            await db.CaseImages.CountAsync(i => i.CaseId == created.Id, Ct)));
        rows.Should().Be((0, 0));
        File.Exists(BlobPath(created.Id, image.Id)).Should().BeFalse();
        Directory.GetFiles(Path.Combine(_factory.FilesRoot, "thumbnails"), $"{image.Id:N}-*").Should().BeEmpty();
        (await CaseAuditAsync(created.Id)).Should().ContainSingle(e => e.Action == "Discarded" && e.Payload.Contains("\"ImageCount\":1"));
    }

    // Break: VisibleCases letting moderators (or admins) see drafts again.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Roles))]
    public async Task Draft_ByRole_InvisibleToEveryoneButItsSender(ContentRole role)
    {
        var scene = await SceneAsync();
        var group = await NewGroupAsync(scene);
        var owner = scene.Clients[ContentRole.Owner];
        var draft = await StartAsync(owner, group, "Private draft");
        var image = await UploadOkAsync(owner, draft.Id, TestContent.ImageBytes(MagickFormat.Png), "draft.png");
        var client = scene.Clients[role];
        var sees = role == ContentRole.Owner;

        var details = await client.GetAsync($"/api/cases/{draft.Id}", Ct);
        var original = await client.GetAsync($"/api/images/{image.Id}", Ct);
        var thumbnail = await client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct);
        var comment = await client.PostAsJsonAsync($"/api/cases/{draft.Id}/comments", new { text = "Hello" }, Ct);

        details.StatusCode.Should().Be(sees ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        original.StatusCode.Should().Be(sees ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        thumbnail.StatusCode.Should().Be(sees ? HttpStatusCode.OK : HttpStatusCode.NotFound);
        comment.StatusCode.Should().Be(sees ? HttpStatusCode.Conflict : HttpStatusCode.NotFound);
        var hidden = (await client.GetFromJsonAsync<IReadOnlyList<HiddenCaseDto>>("/api/cases/hidden", JsonOptions, Ct))!;
        hidden.Any(c => c.Id == draft.Id).Should().Be(sees);
        if (CaseAccessTests.SeesGroup(role))
        {
            (await ListAsync(client, group)).TotalCount.Should().Be(0, "a draft is never in the group list");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Moderator_OfAnotherGroupAndMemberOfTheCommunity_NeitherSeesNorEditsTheCaseOfAGroupTheyDoNotModerate()
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("modelsewhere", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var moderated = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Inherit, Ct);
        await _factory.AssignModeratorAsync(moderated.Id, account.Id, Ct);
        var ownGroup = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Own, Ct);
        var created = await _factory.CreateCaseAsync(ownGroup.Id, scene.Ids[ContentRole.Owner], CaseState.Unpublished, Ct);

        var details = await client.GetAsync($"/api/cases/{created.Id}", Ct);
        var edit = await client.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Hijacked" }, Ct);

        details.StatusCode.Should().Be(HttpStatusCode.NotFound);
        edit.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StoredAsync(created.Id)).Title.Should().Be(created.Title);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCases_OwnDraft_NotInTheGroupListButInTheOwnersHiddenList()
    {
        var scene = await SceneAsync();
        var group = await NewGroupAsync(scene);
        var owner = scene.Clients[ContentRole.Owner];
        var now = _factory.Time.GetUtcNow();
        var draft = await _factory.CreateCaseAsync(group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct, enteredOn: now.AddYears(-5));
        var published = await _factory.CreateCaseAsync(group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct, enteredOn: now.AddYears(1));

        var page = await ListAsync(owner, group);
        var hidden = (await owner.GetFromJsonAsync<IReadOnlyList<HiddenCaseDto>>("/api/cases/hidden", JsonOptions, Ct))!;

        page.Items.Select(c => c.Id).Should().Equal(published.Id);
        hidden.Select(c => c.Id).Should().Contain(draft.Id).And.NotContain(published.Id);
    }

    // The case details tell the UI what the caller may do; the server checks every call anyway.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CaseState.Draft, ContentRole.Owner, true, true, true, false, true)]
    [InlineData(CaseState.Published, ContentRole.Owner, true, true, false, true, false)]
    [InlineData(CaseState.Published, ContentRole.Moderator, true, true, false, true, false)]
    [InlineData(CaseState.Published, ContentRole.CommunityAdminHome, true, true, false, true, false)]
    [InlineData(CaseState.Published, ContentRole.SystemAdmin, true, true, false, true, false)]
    [InlineData(CaseState.Published, ContentRole.Member, false, false, false, false, false)]
    [InlineData(CaseState.Unpublished, ContentRole.Moderator, true, true, true, false, false)]
    [InlineData(CaseState.Removed, ContentRole.Moderator, false, false, false, false, false)]
    public async Task CaseDetails_Can_TellsWhatTheCallerMayDo(
        CaseState state,
        ContentRole role,
        bool edit,
        bool addImages,
        bool publish,
        bool unpublish,
        bool discard)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var details = await DetailsAsync(scene.Clients[role], created.Id);

        details.Can.Should().Be(new CaseRightsDto(edit, addImages, publish, unpublish, discard, edit, addImages));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task UploadImage_ByStateAndRole_EditorsOnly(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var response = await UploadAsync(scene.Clients[role], created.Id, TestContent.ImageBytes(MagickFormat.Png, 32, 32), "role.png");

        var expected = Expected(state, role, () => state != CaseState.Removed, HttpStatusCode.Created);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var images = await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == created.Id, Ct));
        images.Should().Be(expected == HttpStatusCode.Created ? 1 : 0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_Png_StoredWithSniffedTypeHashAndProfile()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Upload");
        var png = TestContent.ImageBytes(MagickFormat.Png);

        // The name and the client's type both say JPEG; the bytes are a PNG.
        var image = await UploadOkAsync(owner, created.Id, png, "photo.jpg", "image/jpeg");

        image.Should().BeEquivalentTo(new { OriginalFileName = "photo.jpg", ContentType = "image/png", Size = (long)png.Length, Position = 1 });
        var stored = await _factory.WithDbContextAsync(db => db.CaseImages.AsNoTracking().SingleAsync(i => i.Id == image.Id, Ct));
        stored.Should().BeEquivalentTo(new { ContentHash = Convert.ToHexStringLower(SHA256.HashData(png)), StorageProfileId = "local", ContentType = "image/png" });
        (await File.ReadAllBytesAsync(BlobPath(created.Id, image.Id), Ct)).Should().Equal(png);
        (await CaseAuditAsync(created.Id)).Should().ContainSingle(e => e.Action == "ImageAdded" && e.Payload.Contains(image.Id.ToString()));
        var original = await owner.GetAsync($"/api/images/{image.Id}", Ct);
        original.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
    }

    // Break: the content type taken from the file name (or the client's type) instead of the header.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_TextFileNamedJpg_StoredAsAFileNotAnImage()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Text");

        var file = await UploadOkAsync(owner, created.Id, Encoding.UTF8.GetBytes("Just some text, not an image at all."), "scan.jpg", "image/jpeg");

        file.Should().BeEquivalentTo(new { Kind = CaseDocumentKind.File, ContentType = "application/octet-stream", Position = 0 });
        (await DetailsAsync(owner, created.Id)).Images.Should().BeEmpty("a file is not an image");
    }

    // Break: the size cap not applied while streaming.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_OneByteOverTheCap_RefusedAndNothingStored()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Large");
        var bytes = new byte[ApiFactory.MaxUploadBytes + 1];
        TestContent.ImageBytes(MagickFormat.Png).CopyTo(bytes, 0);

        var response = await UploadAsync(owner, created.Id, bytes, "large.png");

        await ExpectRefusedAsync(response, created.Id, "Image.TooLarge");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_DeclaredPngThatIsNotOne_Refused()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Fake");
        byte[] fake = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Encoding.ASCII.GetBytes("this is not really a PNG file, only its signature")];

        var response = await UploadAsync(owner, created.Id, fake, "fake.png");

        await ExpectRefusedAsync(response, created.Id, "Image.Unreadable");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_MorePixelsThanTheLimit_Refused()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Bomb");

        var response = await UploadAsync(owner, created.Id, TestContent.ZeroPng(20_000, 5_001), "bomb.png");

        await ExpectRefusedAsync(response, created.Id, "Image.TooManyPixels");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_NoFilePart_400()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Empty");
        using var form = new MultipartFormDataContent { { new StringContent("value"), "field" } };

        var response = await owner.PostAsync($"/api/cases/{created.Id}/images", form, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Image.FileRequired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReorderImages_SecondFirst_BecomesTheCoverInDetailsAndList()
    {
        var scene = await SceneAsync();
        var group = await NewGroupAsync(scene);
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, group, "Order");
        var first = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 40, 30), "first.png");
        var second = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Jpeg, 30, 40), "second.jpg");
        (await DetailsAsync(owner, created.Id)).CoverImageId.Should().Be(first.Id);

        var response = await owner.PutAsJsonAsync($"/api/cases/{created.Id}/images/order", new { imageIds = new[] { second.Id, first.Id } }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var details = await DetailsAsync(owner, created.Id);
        details.CoverImageId.Should().Be(second.Id);
        details.Images.Select(i => i.Id).Should().Equal(second.Id, first.Id);
        (await CaseAuditAsync(created.Id)).Should().ContainSingle(e => e.Action == "ImagesReordered");
    }

    // C3 P3: the gallery sends every stored file of the root (images, slides, other files); the order used to accept images only,
    // so a case with a slide or a file refused every reorder with Case.ImagesChanged.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReorderImages_WithASlideAndAFileAtTheRoot_AllStoredFilesMoveAndTheCoverIsAnImage()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Mixed order");
        var first = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 20, 20), "a.png");
        var slide = await UploadOkAsync(owner, created.Id, WsiContent.DziZip(), "slide.dzi.zip", "application/octet-stream");
        var file = await UploadOkAsync(owner, created.Id, Encoding.UTF8.GetBytes("notes"), "notes.txt", "text/plain");
        var last = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 20, 20), "b.png");
        slide.Kind.Should().Be(CaseDocumentKind.Wsi);
        file.Kind.Should().Be(CaseDocumentKind.File);

        var response = await owner.PutAsJsonAsync($"/api/cases/{created.Id}/images/order", new { imageIds = new[] { slide.Id, last.Id, file.Id, first.Id } }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        var details = await DetailsAsync(owner, created.Id);
        details.Documents.Select(d => d.Id).Should().Equal(slide.Id, last.Id, file.Id, first.Id);
        details.CoverImageId.Should().Be(last.Id);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    public async Task ReorderImages_NotExactlyTheCurrentImages_409(string variant)
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Stale order");
        var first = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 20, 20), "a.png");
        var second = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 20, 20), "b.png");
        Guid[] ids = variant switch
        {
            "missing" => [second.Id],
            "duplicate" => [second.Id, second.Id],
            _ => [second.Id, Guid.CreateVersion7()],
        };

        var response = await owner.PutAsJsonAsync($"/api/cases/{created.Id}/images/order", new { imageIds = ids }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.ImagesChanged");
        (await DetailsAsync(owner, created.Id)).Images.Select(i => i.Id).Should().Equal(first.Id, second.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RemoveImage_ByModeratorOfAPublishedCase_RowAndFileGoneAndAudited()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await StartAsync(owner, scene.Group, "Remove");
        var kept = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 20, 20), "kept.png");
        var removed = await UploadOkAsync(owner, created.Id, TestContent.ImageBytes(MagickFormat.Png, 20, 20), "removed.png");
        var version = (await DetailsAsync(owner, created.Id)).Version;
        (await owner.PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var moderator = scene.Clients[ContentRole.Moderator];

        var response = await moderator.DeleteAsync($"/api/cases/{created.Id}/images/{removed.Id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await DetailsAsync(moderator, created.Id)).Images.Select(i => i.Id).Should().Equal(kept.Id);
        File.Exists(BlobPath(created.Id, removed.Id)).Should().BeFalse();
        File.Exists(BlobPath(created.Id, kept.Id)).Should().BeTrue();
        (await moderator.GetAsync($"/api/images/{removed.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CaseAuditAsync(created.Id)).Should().ContainSingle(e => e.Action == "ImageRemoved" && e.UserId == scene.Ids[ContentRole.Moderator].ToString());
    }

    // P1d: an external slide at the root keeps its place when the images are reordered; a comment on a removed image
    // stays on the case (Comment.DocumentId set to null).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReorderAndRemove_WithAnExternalSlideAndAnImageComment_SlideKeepsItsPlaceCommentStays()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var first = await _factory.AddImageAsync(created.Id, 0, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 20, 20), Ct);
        var slide = CaseDocument.ExternalSlide(Guid.CreateVersion7(), created.Id, null, 1, "Slide", "https://slides.example.com/s/1", null).Value;
        await _factory.SaveAsync(db => db.CaseDocuments.Add(slide), Ct);
        var second = await _factory.AddImageAsync(created.Id, 2, "b.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 20, 20), Ct);
        var comment = Comment.Post(Guid.CreateVersion7(), created.Id, first.Id, scene.Ids[ContentRole.Member], "On image a", _factory.Time.GetUtcNow(), TimeSpan.Zero).Value;
        await _factory.SaveAsync(db => db.Comments.Add(comment), Ct);

        var reorder = await owner.PutAsJsonAsync($"/api/cases/{created.Id}/images/order", new { imageIds = new[] { second.Id, first.Id } }, Ct);
        var remove = await owner.DeleteAsync($"/api/cases/{created.Id}/images/{first.Id}", Ct);

        reorder.StatusCode.Should().Be(HttpStatusCode.NoContent);
        remove.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var root = await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking()
            .Where(d => d.CaseId == created.Id && d.ParentId == null)
            .OrderBy(d => d.SortOrder)
            .Select(d => d.Id)
            .ToListAsync(Ct));
        root.Should().Equal(second.Id, slide.Id);
        var kept = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(m => m.Id == comment.Id, Ct));
        kept.DocumentId.Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(ContentRole.Member, HttpStatusCode.Forbidden)]
    [InlineData(ContentRole.NonMember, HttpStatusCode.NotFound)]
    public async Task RemoveImage_NotAnEditor_Refused(ContentRole role, HttpStatusCode expected)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var image = await _factory.AddImageAsync(created.Id, 0, "kept.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 20, 20), Ct);

        var response = await scene.Clients[role].DeleteAsync($"/api/cases/{created.Id}/images/{image.Id}", Ct);

        response.StatusCode.Should().Be(expected);
        (await _factory.WithDbContextAsync(db => db.CaseImages.AnyAsync(i => i.Id == image.Id, Ct))).Should().BeTrue();
    }

    private async Task ExpectRefusedAsync(HttpResponseMessage response, Guid caseId, string code)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == caseId, Ct))).Should().Be(0);
        var folder = Path.Combine(_factory.FilesRoot, "blobs", "cases", caseId.ToString("N"));
        (Directory.Exists(folder) ? Directory.GetFiles(folder) : []).Should().BeEmpty("a refused file is not kept");
    }

    private string[] BlobFiles(Guid caseId)
    {
        var folder = Path.Combine(_factory.FilesRoot, "blobs", "cases", caseId.ToString("N"));
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    private string BlobPath(Guid caseId, Guid imageId) =>
        Path.Combine(_factory.FilesRoot, "blobs", "cases", caseId.ToString("N"), imageId.ToString("N"));

    private static async Task<CaseVersionDto> StartAsync(HttpClient client, Guid groupId, string? title)
    {
        var response = await client.PostAsJsonAsync($"/api/groups/{groupId}/cases", new { title }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
    }

    internal static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid caseId, byte[] bytes, string fileName, string contentType = "image/png")
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return await client.PostAsync($"/api/cases/{caseId}/images", form, Ct);
    }

    private static async Task<CaseImageDto> UploadOkAsync(HttpClient client, Guid caseId, byte[] bytes, string fileName, string contentType = "image/png")
    {
        var response = await UploadAsync(client, caseId, bytes, fileName, contentType);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!;
    }

    private static async Task<CaseDto> DetailsAsync(HttpClient client, Guid caseId)
    {
        var response = await client.GetAsync($"/api/cases/{caseId}", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseDto>(JsonOptions, Ct))!;
    }

    private static async Task<CaseListPageDto> ListAsync(HttpClient client, Guid groupId)
    {
        var response = await client.GetAsync($"/api/groups/{groupId}/cases?pageSize=100", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseListPageDto>(JsonOptions, Ct))!;
    }

    private Task<Case> StoredAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId, Ct));

    private Task<List<Domain.Audit.AuditLogEntry>> CaseAuditAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == caseId.ToString())
            .ToListAsync(Ct));

    // Group: shared by the tests that do not list it; a test that reads the list makes its own (NewGroupAsync).
    private sealed record Scene(Dictionary<ContentRole, HttpClient> Clients, Dictionary<ContentRole, Guid> Ids, Guid Home, Guid Group);

    private async Task<Guid> NewGroupAsync(Scene scene)
    {
        var group = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Inherit, Ct);
        await _factory.AssignModeratorAsync(group.Id, scene.Ids[ContentRole.Moderator], Ct);
        return group.Id;
    }

    private Task<Scene> SceneAsync() => Scenes.GetOrAdd(_factory, f => CreateSceneAsync(f));

    private static async Task<Scene> CreateSceneAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "Entry");
        await factory.SetSlideScanAsync(home.Id, true, ct);
        var other = await factory.CreateCommunityAsync(ct, "Elsewhere");
        var group = await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, ct);
        var sibling = await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, ct);
        await factory.CreateGroupAsync(other.Id, GroupMembershipMode.Inherit, ct);
        var clients = new Dictionary<ContentRole, HttpClient>();
        var ids = new Dictionary<ContentRole, Guid>();
        foreach (var role in Enum.GetValues<ContentRole>())
        {
            var roles = role switch
            {
                ContentRole.SystemAdmin => [Application.Accounts.Roles.Admin],
                ContentRole.DeveloperOnly => [Application.Accounts.Roles.Developer],
                _ => Array.Empty<string>(),
            };
            var (client, account) = await factory.SignedInClientAsync($"entry{role}".ToLowerInvariant(), ct, roles);
            clients[role] = client;
            ids[role] = account.Id;
        }

        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Owner], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Member], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Moderator], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.CommunityAdminHome], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[ContentRole.CommunityAdminOther], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[ContentRole.MemberOtherCommunity], CommunityRole.Member, ct);
        await factory.AssignModeratorAsync(sibling.Id, ids[ContentRole.ModeratorOtherGroup], ct);
        await factory.AssignModeratorAsync(group.Id, ids[ContentRole.Moderator], ct);
        return new Scene(clients, ids, home.Id, group.Id);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseEntryTests(SqliteApiFactory factory) : CaseEntryTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseEntryTests(PostgresApiFactory factory) : CaseEntryTests(factory), IClassFixture<PostgresApiFactory>;

// A request body made as it is read: the header bytes, then zeros up to the length; counts what was read.
internal sealed class GeneratedStream(byte[] header, long length) : Stream
{
    private long _position;

    public long BytesRead => Interlocked.Read(ref _position);

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = (int)Math.Min(count, length - _position);
        for (var i = 0; i < n; i++)
        {
            var at = _position + i;
            buffer[offset + i] = at < header.Length ? header[at] : (byte)0;
        }

        Interlocked.Add(ref _position, n);
        return n;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
