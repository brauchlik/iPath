using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using iPath.Api.Cases;
using iPath.Application.Abstractions;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Development;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// seed-dev's sample content after the base seed.
public sealed partial class SeedServiceTests
{

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_EmptyDatabase_CreatesBothGroupsTwelveCasesInEveryStateAMemberOfTheOwnGroupOnlyRealThumbnailsAndBlobHashes()
    {
        var report = await SeedWithContentAsync();

        report.Succeeded.Should().BeTrue(report.Failure);
        var groups = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().ToListAsync(Ct));
        groups.Select(g => (g.Name, g.MembershipMode)).Should().BeEquivalentTo(
            [(DevelopmentContentSeed.InheritGroupName, GroupMembershipMode.Inherit), (DevelopmentContentSeed.OwnGroupName, GroupMembershipMode.Own)]);
        var cases = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().ToListAsync(Ct));
        cases.Should().HaveCount(DevelopmentContentSeed.CaseCount);
        cases.Should().ContainSingle(c => c.CommentsHiddenUntilOwnComment).Which.Title.Should().Be(DevelopmentContentSeed.BlindCaseTitle);
        cases.Select(c => c.State).Distinct().Should().BeEquivalentTo(Enum.GetValues<CaseState>());
        cases.Should().Contain(c => c.DescriptionFormat == DescriptionFormat.LegacyHtml);
        var types = await _factory.WithDbContextAsync(db => db.CaseImages.Select(i => i.ContentType).ToListAsync(Ct));
        types.Should().Contain(["image/jpeg", "image/png"]);
        types.Count(t => t == "image/tiff").Should().Be(1);
        types.Count(t => t == "image/bmp").Should().Be(1);
        (await _factory.WithDbContextAsync(db => db.Comments.CountAsync(Ct))).Should().BeGreaterThan(0);
        var documents = await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().ToListAsync(Ct));
        documents.Count(d => d.Kind == CaseDocumentKind.Image).Should().Be(types.Count);
        var folder = documents.Single(d => d.Title == DevelopmentContentSeed.FolderTitle);
        var subfolder = documents.Single(d => d.Title == DevelopmentContentSeed.SubfolderTitle);
        subfolder.ParentId.Should().Be(folder.Id);
        documents.Should().ContainSingle(d => d.ParentId == folder.Id && d.Kind == CaseDocumentKind.Image)
            .And.ContainSingle(d => d.ParentId == subfolder.Id && d.Kind == CaseDocumentKind.Image);

        var member = await _factory.SignInAsync(new TestAccount(Guid.Empty, MemberEmail(), DevelopmentContentSeed.MemberUserName, TestAccounts.Password), Ct);
        var memberGroups = (await member.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!;
        memberGroups.Select(g => g.Name).Should().Equal(DevelopmentContentSeed.OwnGroupName);

        // Every generated image (jpg, png, tif, bmp) makes a real thumbnail, not the placeholder.
        var admin = await _factory.SignInAsync(new TestAccount(Guid.Empty, _request.Email!, _request.UserName!, TestAccounts.Password), Ct);
        var groupIds = await _factory.WithDbContextAsync(db => db.Groups.Select(g => g.Id).ToListAsync(Ct));
        groupIds.Should().HaveCount(2, "the seed makes both groups; the admin manages them without being a member of the Own one");
        (await admin.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!.Should().ContainSingle("My groups lists memberships only");

        var visibleIds = new HashSet<Guid>();
        foreach (var group in groupIds)
        {
            var page = (await admin.GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group}/cases?pageSize=100", JsonOptions, Ct))!;
            visibleIds.UnionWith(page.Items.Select(c => c.Id));
        }

        visibleIds.UnionWith((await admin.GetFromJsonAsync<IReadOnlyList<HiddenCaseDto>>("/api/cases/hidden", JsonOptions, Ct))!.Select(c => c.Id));
        visibleIds.UnionWith(await _factory.WithDbContextAsync(db => db.Cases.Where(c => c.State == CaseState.Removed).Select(c => c.Id).ToListAsync(Ct)));
        var thumbnailAnswers = new List<HttpResponseMessage>();
        foreach (var id in visibleIds)
        {
            var details = (await admin.GetFromJsonAsync<CaseDto>($"/api/cases/{id}", JsonOptions, Ct))!;
            foreach (var image in details.Images)
            {
                thumbnailAnswers.Add(await admin.GetAsync(new Uri(image.Thumbnails!.Small).PathAndQuery, Ct));
            }
        }

        thumbnailAnswers.Should().HaveCount(await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => visibleIds.Contains(i.CaseId), Ct)));
        thumbnailAnswers.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK
            && r.Content.Headers.ContentType!.MediaType == "image/jpeg"
            && !r.Headers.Contains(CaseEndpoints.PlaceholderHeader));

        // Every image stores the SHA-256 and the size of its blob.
        var storedImages = await _factory.WithDbContextAsync(db => db.CaseImages.AsNoTracking().ToListAsync(Ct));
        var blobs = _factory.Services.GetRequiredService<IBlobStorage>();

        storedImages.Should().NotBeEmpty();
        foreach (var image in storedImages)
        {
            image.StorageProfileId.Should().Be(blobs.DefaultProfileId);
            await using var stored = await blobs.OpenReadAsync(image.StorageProfileId, image.BlobKey, Ct);
            stored.Should().NotBeNull();
            using var bytes = new MemoryStream();
            await stored!.CopyToAsync(bytes, Ct);
            image.ContentHash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray())));
            image.Size.Should().Be(bytes.Length);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Twice_SecondRunChangesNothing()
    {
        await SeedWithContentAsync();
        var before = await ContentCountsAsync();

        var second = await SeedWithContentAsync();

        second.Succeeded.Should().BeTrue(second.Failure);
        second.Created.Should().BeEmpty();
        second.Skipped.Should().Contain(line => line.Contains("sample content left alone", StringComparison.Ordinal));
        (await ContentCountsAsync()).Should().Be(before);
    }

    // A failed final save leaves no sample member behind, so the next run creates everything. X14 (H1): nor a generated image (the
    // seed registers its blobs as pending, as DemoSeed does, and the failed save deletes them).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_FinalSaveFailed_NothingLeftAndTheNextRunSucceeds()
    {
        _factory.Faults.FailSaveAddingGroup = DevelopmentContentSeed.OwnGroupName;

        var failed = await SeedWithContentAsync();

        failed.Succeeded.Should().BeFalse();
        (await ContentCountsAsync()).Should().Be((0, 0, 0, 0));
        (await _factory.WithDbContextAsync(db => db.Users.AnyAsync(u => u.UserName == DevelopmentContentSeed.MemberUserName, Ct))).Should().BeFalse();
        Directory.EnumerateFiles(_factory.FilesRoot, "*", SearchOption.AllDirectories).Should().BeEmpty("no image of the failed run stays behind");

        var report = await SeedWithContentAsync();

        report.Succeeded.Should().BeTrue(report.Failure);
        (await ContentCountsAsync()).Cases.Should().Be(DevelopmentContentSeed.CaseCount);
    }

    // The base seed's report comes through unchanged when it failed; nothing of the content is written.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_BaseSeedFailed_ReturnsItsFailureAndWritesNothing()
    {
        var report = await SeedWithContentAsync(_request with { Password = "short" });

        report.Succeeded.Should().BeFalse();
        (await ContentCountsAsync()).Should().Be((0, 0, 0, 0));
    }

    private string MemberEmail() => $"{DevelopmentContentSeed.MemberUserName}@{_request.Email![(_request.Email!.IndexOf('@') + 1)..]}";

    private Task<(int Groups, int Cases, int Images, int Comments)> ContentCountsAsync() =>
        _factory.WithDbContextAsync(async db => (
            await db.Groups.CountAsync(Ct),
            await db.Cases.CountAsync(Ct),
            await db.CaseImages.CountAsync(Ct),
            await db.Comments.CountAsync(Ct)));

    // As the command runs them: the base seed, then the content seed with its report.
    private async Task<DevelopmentSeedReport> SeedWithContentAsync(DevelopmentSeedRequest? request = null)
    {
        _factory.SkipIfUnavailable();
        request ??= _request;
        await using var scope = _factory.Services.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<DevelopmentSeed>().RunAsync(request, Ct);
        return await scope.ServiceProvider.GetRequiredService<DevelopmentContentSeed>().RunAsync(request, report, Ct);
    }
}
