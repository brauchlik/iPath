using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using ImageMagick;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// C4b: folders in the gallery's edit mode. Create a folder, upload into one, reorder inside one, delete one; every
// expectation comes from the rule table in the C4b report (project archive) (same rights as the image writes: not visible 404,
// not an editor 403, an editor of a Removed case 409, then the target), and the same rows run on Sqlite and Postgres.
public abstract class CaseFolderTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<Scene>> Scenes = new();

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = CaseAccessTests.JsonOptions;

    private static int _legacyIds = 1_700_000_000;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<UnableToAct, string> Refusals() => new()
    {
        { UnableToAct.Banned, "Account.Banned" },
        { UnableToAct.Locked, "Account.LockedByAdmin" },
        { UnableToAct.Unconfirmed, "Account.EmailNotConfirmed" },
    };

    // The rule table, steps 2 to 4: not visible 404, not an editor 403, an editor of a Removed case 409, else the success.
    private static HttpStatusCode Expected(CaseState state, ContentRole role, HttpStatusCode success) =>
        !CaseEntryTests.Visible(state, role) ? HttpStatusCode.NotFound
        : !CaseEntryTests.IsEditor(state, role) ? HttpStatusCode.Forbidden
        : state == CaseState.Removed ? HttpStatusCode.Conflict
        : success;

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task CreateFolder_ByStateAndRole_FollowsTheRuleTable(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var response = await CreateFolderAsync(scene.Clients[role], created.Id, "Slides");

        var expected = Expected(state, role, HttpStatusCode.Created);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var folders = (await RowsAsync(created.Id)).Where(r => r.Kind == CaseDocumentKind.Folder).ToList();
        if (expected == HttpStatusCode.Created)
        {
            var folder = (await response.Content.ReadFromJsonAsync<CaseFolderDto>(JsonOptions, Ct))!;
            folders.Should().ContainSingle().Which.Should().BeEquivalentTo(new { folder.Id, ParentId = (Guid?)null, SortOrder = 0, Title = "Slides", LegacyId = (int?)null });
            (await CaseAuditAsync(created.Id)).Should().ContainSingle(e => e.Action == "FolderAdded" && e.UserId == scene.Ids[role].ToString())
                .Which.Payload.Should().Be($"{{\"FolderId\":\"{folder.Id}\"}}", "the id only, never the title");
            (await StoredAsync(created.Id)).Version.Should().Be(created.Version + 1);
        }
        else
        {
            folders.Should().BeEmpty();
            (await StoredAsync(created.Id)).Version.Should().Be(created.Version);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateFolder_TrashedDraftOfTheOwner_404()
    {
        var scene = await SceneAsync();
        var draft = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == draft.Id).MoveToTrash(0, _factory.Time.GetUtcNow()), Ct);

        var response = await CreateFolderAsync(scene.Clients[ContentRole.Owner], draft.Id, "Slides");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RowsAsync(draft.Id)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Refusals))]
    public async Task FolderWrites_AccountThatCannotAct_403WithTheRefusalAndNothingWritten(UnableToAct state, string code)
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("stuckfolder", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var created = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Published, Ct);
        var folder = await _factory.AddFolderAsync(created.Id, 0, "Existing", Ct);
        var first = await _factory.AddImageAsync(created.Id, 0, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, folder);
        var second = await _factory.AddImageAsync(created.Id, 1, "b.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, folder);
        await _factory.MakeUnableToActAsync(account.Id, state);
        var before = await RowsAsync(created.Id);

        var responses = new[]
        {
            await CreateFolderAsync(client, created.Id, "Slides"),
            await UploadAsync(client, created.Id, folder.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "c.png"),
            await ReorderAsync(client, created.Id, folder.Id, [second.Id, first.Id]),
            await client.DeleteAsync($"/api/cases/{created.Id}/folders/{folder.Id}", Ct),
        };

        foreach (var response in responses)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        }

        (await RowsAsync(created.Id)).Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FolderWrites_OwnerWhoLeftTheGroup_403()
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("leaverfolder", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var created = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Unpublished, Ct);
        var folder = await _factory.AddFolderAsync(created.Id, 0, "Existing", Ct);
        await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == account.Id)), Ct);

        var responses = new[]
        {
            await CreateFolderAsync(client, created.Id, "Slides"),
            await UploadAsync(client, created.Id, folder.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "late.png"),
            await ReorderAsync(client, created.Id, folder.Id, []),
            await client.DeleteAsync($"/api/cases/{created.Id}/folders/{folder.Id}", Ct),
        };

        responses.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Forbidden);
        (await RowsAsync(created.Id)).Should().ContainSingle().Which.Id.Should().Be(folder.Id);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("", false)]
    [InlineData("    ", false)]
    [InlineData("\u0000", false)]
    [InlineData("Slides", true)]
    [InlineData("  Slides  ", true)]
    [InlineData("Sli‮des", true)]
    public async Task CreateFolder_Title_TrimmedCleanedAndRequired(string title, bool accepted)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);

        var response = await CreateFolderAsync(scene.Clients[ContentRole.Owner], created.Id, title);

        response.StatusCode.Should().Be(accepted ? HttpStatusCode.Created : HttpStatusCode.BadRequest);
        if (accepted)
        {
            (await response.Content.ReadFromJsonAsync<CaseFolderDto>(JsonOptions, Ct))!.Title.Should().Be("Slides");
        }
        else
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be("Document.FolderTitleInvalid");
            (await RowsAsync(created.Id)).Should().BeEmpty();
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateFolder_TitleOver200Characters_400()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);

        var response = await CreateFolderAsync(scene.Clients[ContentRole.Owner], created.Id, new string('x', CaseDocument.TitleMaxLength + 1));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Document.FolderTitleInvalid");
    }

    // Condition B: new things go to max+1 of their parent; no sibling is renumbered, and a tie left by a re-import is not "repaired".
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAndUpload_AppendAtMaxPlusOne_NoSiblingSortOrderChanges()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        await _factory.AddImageAsync(created.Id, 3, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct);
        var imported = await AddImportedFolderAsync(created.Id, 7, "Imported");
        await _factory.AddFolderAsync(created.Id, 7, "Tie", Ct);
        await _factory.AddImageAsync(created.Id, 4, "in.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, imported);
        var before = await RowsAsync(created.Id);

        var folder = (await (await CreateFolderAsync(owner, created.Id, "New")).Content.ReadFromJsonAsync<CaseFolderDto>(JsonOptions, Ct))!;
        var rootUpload = await UploadAsync(owner, created.Id, null, TestContent.ImageBytes(MagickFormat.Png, 17, 17), "root.png");
        var folderUpload = await UploadAsync(owner, created.Id, imported.Id, TestContent.ImageBytes(MagickFormat.Png, 18, 18), "folder.png");
        var newFolderUpload = await UploadAsync(owner, created.Id, folder.Id, TestContent.ImageBytes(MagickFormat.Png, 19, 19), "first.png");

        new[] { rootUpload, folderUpload, newFolderUpload }.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created);
        var rootImage = (await rootUpload.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!;
        var folderImage = (await folderUpload.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!;
        var after = await RowsAsync(created.Id);
        after.Where(r => before.Any(b => b.Id == r.Id)).Should().BeEquivalentTo(before, "no existing row is renumbered, moved or changed");
        after.Single(r => r.Id == folder.Id).Should().BeEquivalentTo(new { ParentId = (Guid?)null, SortOrder = 8, LegacyId = (int?)null });
        after.Single(r => r.Id == rootImage.Id).Should().BeEquivalentTo(new { ParentId = (Guid?)null, SortOrder = 9 });
        after.Single(r => r.Id == folderImage.Id).Should().BeEquivalentTo(new { ParentId = (Guid?)imported.Id, SortOrder = 5 });
        after.Single(r => r.ParentId == folder.Id).SortOrder.Should().Be(0);
    }

    // Condition A: the index is not unique, and equal SortOrders list in id order without anything throwing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Siblings_WithTheSameSortOrder_ListInIdOrderAndNothingThrows()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var first = await _factory.AddFolderAsync(created.Id, 2, "One", Ct);
        var second = await _factory.AddFolderAsync(created.Id, 2, "Two", Ct);
        var third = await _factory.AddFolderAsync(created.Id, 2, "Three", Ct);
        var inFirst = await _factory.AddImageAsync(created.Id, 0, "x.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, first);
        var alsoInFirst = await _factory.AddImageAsync(created.Id, 0, "y.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, first);

        var details = await DetailsAsync(owner, created.Id);

        details.Documents.Select(d => d.Id).Should().Equal(new[] { first.Id, second.Id, third.Id }.Order());
        details.Documents.Single(d => d.Id == first.Id).Children.Select(c => c.Id).Should().Equal(new[] { inFirst.Id, alsoInFirst.Id }.Order());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SortOrderIndex_OfTheDocumentTree_IsNotUnique()
    {
        var index = await _factory.WithDbContextAsync(db => Task.FromResult(db.Model.FindEntityType(typeof(CaseDocument))!
            .GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name).SequenceEqual([nameof(CaseDocument.CaseId), nameof(CaseDocument.ParentId), nameof(CaseDocument.SortOrder)]))));

        index.IsUnique.Should().BeFalse("a re-import can give a legacy document the number an iPath append already has");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task UploadIntoAFolder_ByStateAndRole_FollowsTheRuleTable(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);
        var folder = await _factory.AddFolderAsync(created.Id, 0, "Slides", Ct);

        var response = await UploadAsync(scene.Clients[role], created.Id, folder.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "in.png");

        var expected = Expected(state, role, HttpStatusCode.Created);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var children = (await RowsAsync(created.Id)).Where(r => r.ParentId == folder.Id).ToList();
        if (expected == HttpStatusCode.Created)
        {
            var image = (await response.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!;
            children.Should().ContainSingle().Which.Should().BeEquivalentTo(new { image.Id, SortOrder = 0, LegacyId = (int?)null });
        }
        else
        {
            children.Should().BeEmpty();
            BlobFiles(created.Id).Should().BeEmpty();
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("otherCase")]
    [InlineData("imageOfThisCase")]
    [InlineData("unknown")]
    public async Task UploadIntoAFolder_ParentIsNotAFolderOfThisCase_400AndNoFileKept(string parent)
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var other = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var foreignFolder = await _factory.AddFolderAsync(other.Id, 0, "Foreign", Ct);
        var image = await _factory.AddImageAsync(created.Id, 0, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct);
        var parentId = parent switch { "otherCase" => foreignFolder.Id, "imageOfThisCase" => image.Id, _ => Guid.CreateVersion7() };

        var response = await UploadAsync(owner, created.Id, parentId, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "in.png");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Document.ParentNotAFolderOfTheCase");
        (await RowsAsync(created.Id)).Should().ContainSingle().Which.Id.Should().Be(image.Id);
        (await RowsAsync(other.Id)).Should().ContainSingle().Which.Id.Should().Be(foreignFolder.Id);
        BlobFiles(created.Id).Should().HaveCount(1, "only the image that was there; the refused file is not kept");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task ReorderInAFolder_ByStateAndRole_FollowsTheRuleTable(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);
        var (folder, first, second) = await FolderWithTwoImagesAsync(created.Id);

        var response = await ReorderAsync(scene.Clients[role], created.Id, folder.Id, [second.Id, first.Id]);

        var expected = Expected(state, role, HttpStatusCode.NoContent);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var order = (await RowsAsync(created.Id)).Where(r => r.ParentId == folder.Id).OrderBy(r => r.SortOrder).Select(r => r.Id);
        order.Should().Equal(expected == HttpStatusCode.NoContent ? [second.Id, first.Id] : [first.Id, second.Id]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    [InlineData("rootFile")]
    public async Task ReorderInAFolder_NotExactlyTheFoldersFiles_409(string variant)
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var (folder, first, second) = await FolderWithTwoImagesAsync(created.Id);
        var atRoot = await _factory.AddImageAsync(created.Id, 5, "root.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct);
        var before = await RowsAsync(created.Id);
        Guid[] ids = variant switch
        {
            "missing" => [second.Id],
            "duplicate" => [second.Id, second.Id],
            "foreign" => [second.Id, Guid.CreateVersion7()],
            _ => [second.Id, first.Id, atRoot.Id],
        };

        var response = await ReorderAsync(owner, created.Id, folder.Id, ids);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.ImagesChanged");
        (await RowsAsync(created.Id)).Should().Equal(before);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("otherCase")]
    [InlineData("imageOfThisCase")]
    [InlineData("unknown")]
    public async Task FolderEndpoints_FolderIsNotAFolderOfThisCase_404(string target)
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var other = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var foreignFolder = await _factory.AddFolderAsync(other.Id, 0, "Foreign", Ct);
        var image = await _factory.AddImageAsync(created.Id, 0, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct);
        var id = target switch { "otherCase" => foreignFolder.Id, "imageOfThisCase" => image.Id, _ => Guid.CreateVersion7() };
        var before = (await RowsAsync(created.Id)).Concat(await RowsAsync(other.Id)).ToList();

        var reorder = await ReorderAsync(owner, created.Id, id, []);
        var delete = await owner.DeleteAsync($"/api/cases/{created.Id}/folders/{id}", Ct);

        (reorder.StatusCode, delete.StatusCode).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        (await reorder.ProblemCodeAsync(Ct)).Should().Be("Folder.NotFound");
        (await RowsAsync(created.Id)).Concat(await RowsAsync(other.Id)).Should().Equal(before);
    }

    // Condition B: a reorder inside a folder writes that folder's children only, whatever else holds the same numbers.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReorderInAFolder_ChangesNoRowOutsideThatFolder()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var (folder, first, second) = await FolderWithTwoImagesAsync(created.Id);
        var otherFolder = await _factory.AddFolderAsync(created.Id, 0, "Other", Ct);
        await _factory.AddImageAsync(created.Id, 0, "o1.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, otherFolder);
        await _factory.AddImageAsync(created.Id, 1, "o2.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, otherFolder);
        await _factory.AddImageAsync(created.Id, 0, "r.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct);
        var before = await RowsAsync(created.Id);

        var response = await ReorderAsync(owner, created.Id, folder.Id, [second.Id, first.Id]);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var after = await RowsAsync(created.Id);
        after.Where(r => r.ParentId != folder.Id).Should().Equal(before.Where(r => r.ParentId != folder.Id));
        after.Where(r => r.ParentId == folder.Id).OrderBy(r => r.SortOrder).Select(r => r.Id).Should().Equal(second.Id, first.Id);
        (await CaseAuditAsync(created.Id)).Should().ContainSingle(e => e.Action == "ImagesReordered");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReorderInAFolder_WithAnExternalSlideAndAFile_TheSlideKeepsItsPlace()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var folder = await _factory.AddFolderAsync(created.Id, 0, "Mixed", Ct);
        var image = await _factory.AddImageAsync(created.Id, 0, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, folder);
        var slide = CaseDocument.ExternalSlide(Guid.CreateVersion7(), created.Id, folder, 1, "Slide", "https://slides.example.com/s/1", null).Value;
        await _factory.SaveAsync(db => db.CaseDocuments.Add(slide), Ct);
        var file = await _factory.AddImageAsync(created.Id, 2, "b.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, folder);

        var response = await ReorderAsync(owner, created.Id, folder.Id, [file.Id, image.Id]);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowsAsync(created.Id)).Where(r => r.ParentId == folder.Id).OrderBy(r => r.SortOrder).Select(r => r.Id).Should().Equal(file.Id, slide.Id, image.Id);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task DeleteFolder_ByStateAndRole_FollowsTheRuleTable(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);
        var folder = await _factory.AddFolderAsync(created.Id, 0, "Empty", Ct);

        var response = await scene.Clients[role].DeleteAsync($"/api/cases/{created.Id}/folders/{folder.Id}", Ct);

        var expected = Expected(state, role, HttpStatusCode.NoContent);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        (await RowsAsync(created.Id)).Any(r => r.Id == folder.Id).Should().Be(expected != HttpStatusCode.NoContent);
        (await CaseAuditAsync(created.Id)).Any(e => e.Action == "FolderRemoved").Should().Be(expected == HttpStatusCode.NoContent);
        (await StoredAsync(created.Id)).Version.Should().Be(expected == HttpStatusCode.NoContent ? created.Version + 1 : created.Version);
        if (expected == HttpStatusCode.NoContent)
        {
            (await CaseAuditAsync(created.Id)).Single(e => e.Action == "FolderRemoved").Payload.Should().Be($"{{\"FolderId\":\"{folder.Id}\"}}");
        }
    }

    // The order of the checks (rule table): not an editor is 403 whatever the folder id says; the target is looked at after that.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(ContentRole.Member)]
    public async Task FolderWrites_NotAnEditorWithAnUnknownFolderId_403BeforeTheTargetIsLooked(ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var unknown = Guid.CreateVersion7();

        var reorder = await ReorderAsync(scene.Clients[role], created.Id, unknown, []);
        var delete = await scene.Clients[role].DeleteAsync($"/api/cases/{created.Id}/folders/{unknown}", Ct);
        var upload = await UploadAsync(scene.Clients[role], created.Id, unknown, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "x.png");

        (reorder.StatusCode, delete.StatusCode, upload.StatusCode).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
    }

    // A trashed draft is nobody's: every folder write answers 404 like every other case write.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FolderWrites_TrashedDraftOfTheOwner_AllFourAnswer404()
    {
        var scene = await SceneAsync();
        var draft = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        var folder = await _factory.AddFolderAsync(draft.Id, 0, "Existing", Ct);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == draft.Id).MoveToTrash(0, _factory.Time.GetUtcNow()), Ct);
        var owner = scene.Clients[ContentRole.Owner];

        var responses = new[]
        {
            await CreateFolderAsync(owner, draft.Id, "Slides"),
            await UploadAsync(owner, draft.Id, folder.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "in.png"),
            await ReorderAsync(owner, draft.Id, folder.Id, []),
            await owner.DeleteAsync($"/api/cases/{draft.Id}/folders/{folder.Id}", Ct),
        };

        responses.Select(r => r.StatusCode).Should().OnlyContain(c => c == HttpStatusCode.NotFound);
        (await RowsAsync(draft.Id)).Should().ContainSingle().Which.Id.Should().Be(folder.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteFolder_WithFiles_409AndNothingGoes()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var (folder, _, _) = await FolderWithTwoImagesAsync(created.Id);
        var before = await RowsAsync(created.Id);

        var response = await scene.Clients[ContentRole.Owner].DeleteAsync($"/api/cases/{created.Id}/folders/{folder.Id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Folder.NotEmpty");
        (await RowsAsync(created.Id)).Should().Equal(before);
    }

    // Condition C: the delete of an imported folder or image leaves a LegacyRemoval (AppDbContext), an iPath one leaves none.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_ImportedFolderAndImage_WriteALegacyRemovalOfKindDocument()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var folder = await AddImportedFolderAsync(created.Id, 0, "Imported");
        var image = await AddImportedImageAsync(created.Id, 1);

        var deletedFolder = await owner.DeleteAsync($"/api/cases/{created.Id}/folders/{folder.Id}", Ct);
        var deletedImage = await owner.DeleteAsync($"/api/cases/{created.Id}/images/{image.Id}", Ct);

        (deletedFolder.StatusCode, deletedImage.StatusCode).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NoContent));
        var removals = await _factory.WithDbContextAsync(db => db.LegacyRemovals.AsNoTracking()
            .Where(r => r.LegacyId == folder.LegacyId || r.LegacyId == image.LegacyId)
            .Select(r => new { r.Kind, r.LegacyId })
            .ToListAsync(Ct));
        removals.Should().BeEquivalentTo(new[]
        {
            new { Kind = LegacyRemovalKind.Document, LegacyId = folder.LegacyId!.Value },
            new { Kind = LegacyRemovalKind.Document, LegacyId = image.LegacyId!.Value },
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_FolderAndImageMadeInIPath_WriteNoLegacyRemoval()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var made = (await (await CreateFolderAsync(owner, created.Id, "Mine")).Content.ReadFromJsonAsync<CaseFolderDto>(JsonOptions, Ct))!;
        var image = await _factory.AddImageAsync(created.Id, 1, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct);
        var removalsBefore = await _factory.WithDbContextAsync(db => db.LegacyRemovals.CountAsync(Ct));

        var deletedFolder = await owner.DeleteAsync($"/api/cases/{created.Id}/folders/{made.Id}", Ct);
        var deletedImage = await owner.DeleteAsync($"/api/cases/{created.Id}/images/{image.Id}", Ct);

        (deletedFolder.StatusCode, deletedImage.StatusCode).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NoContent));
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.CountAsync(Ct))).Should().Be(removalsBefore);
    }

    private record Row(Guid Id, Guid? ParentId, int SortOrder, CaseDocumentKind Kind, string? Title, int? LegacyId);

    private Task<List<Row>> RowsAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking()
            .Where(d => d.CaseId == caseId)
            .OrderBy(d => d.Id)
            .Select(d => new Row(d.Id, d.ParentId, d.SortOrder, d.Kind, d.Title, d.LegacyId))
            .ToListAsync(Ct));

    private async Task<(CaseDocument Folder, CaseImage First, CaseImage Second)> FolderWithTwoImagesAsync(Guid caseId)
    {
        var folder = await _factory.AddFolderAsync(caseId, 0, "Slides", Ct);
        var first = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, folder);
        var second = await _factory.AddImageAsync(caseId, 1, "b.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16), Ct, folder);
        return (folder, first, second);
    }

    private async Task<CaseDocument> AddImportedFolderAsync(Guid caseId, int sortOrder, string title)
    {
        var folder = CaseDocument.Folder(Guid.CreateVersion7(), caseId, null, sortOrder, title, null, Interlocked.Increment(ref _legacyIds)).Value;
        await _factory.SaveAsync(db => db.CaseDocuments.Add(folder), Ct);
        return folder;
    }

    private async Task<CaseDocument> AddImportedImageAsync(Guid caseId, int sortOrder)
    {
        var document = CaseDocument.Image(Guid.CreateVersion7(), caseId, null, sortOrder, Interlocked.Increment(ref _legacyIds)).Value;
        var image = CaseImage.Create(document.Id, caseId, "imported.png", "image/png", 0, "default", CaseImage.BlobKeyFor(caseId, document.Id), new string('0', 64)).Value;
        await _factory.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(image);
            },
            Ct);
        return document;
    }

    private static Task<HttpResponseMessage> CreateFolderAsync(HttpClient client, Guid caseId, string? title) =>
        client.PostAsJsonAsync($"/api/cases/{caseId}/folders", new { title }, Ct);

    private static Task<HttpResponseMessage> ReorderAsync(HttpClient client, Guid caseId, Guid folderId, Guid[] ids) =>
        client.PutAsJsonAsync($"/api/cases/{caseId}/folders/{folderId}/order", new { imageIds = ids }, Ct);

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid caseId, Guid? parentId, byte[] bytes, string fileName)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        var query = parentId is { } id ? $"?parentId={id}" : string.Empty;
        return await client.PostAsync($"/api/cases/{caseId}/images{query}", form, Ct);
    }

    private static async Task<CaseDto> DetailsAsync(HttpClient client, Guid caseId)
    {
        var response = await client.GetAsync($"/api/cases/{caseId}", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseDto>(JsonOptions, Ct))!;
    }

    private Task<Case> StoredAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId, Ct));

    private Task<List<Domain.Audit.AuditLogEntry>> CaseAuditAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == caseId.ToString())
            .ToListAsync(Ct));

    private string[] BlobFiles(Guid caseId)
    {
        var folder = Path.Combine(_factory.FilesRoot, "blobs", "cases", caseId.ToString("N"));
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    private sealed record Scene(Dictionary<ContentRole, HttpClient> Clients, Dictionary<ContentRole, Guid> Ids, Guid Home, Guid Group);

    private Task<Scene> SceneAsync() => Scenes.GetOrAdd(_factory, f => CreateSceneAsync(f));

    private static async Task<Scene> CreateSceneAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "Folders");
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
            var (client, account) = await factory.SignedInClientAsync($"folder{role}".ToLowerInvariant(), ct, roles);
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

public sealed class SqliteCaseFolderTests(SqliteApiFactory factory) : CaseFolderTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseFolderTests(PostgresApiFactory factory) : CaseFolderTests(factory), IClassFixture<PostgresApiFactory>;
