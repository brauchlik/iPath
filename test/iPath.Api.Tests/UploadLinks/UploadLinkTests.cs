using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Cases;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Application.Devices;
using iPath.Application.UploadLinks;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.UploadLinks;
using iPath.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.UploadLinks;

// UPLINK1: the upload link of a case, for the slide converter. A ticket ("ipu_...") that acts as its creator, narrowed to one case and to slide uploads: what it takes to get in (the row, the creator's
// account and the creator's right to upload to the case, judged from the database on every request), what it can never do, what it records, and what ends it. Which routes a link may call is
// UploadLinkScopeTests (the committed list). The clock moves in UploadLinkTimeTests.
public abstract partial class UploadLinkTests(ApiFactory factory)
{
    private const string Title = "Confidential case title for the link tests";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly System.Text.Json.JsonSerializerOptions Json = CaseAccessTests.JsonOptions;

    // The happy path and everything a link must keep to itself: create (no-store, shown once), the list (never the ticket or its hash), a slide goes in (the creator's entry, via the link, with the
    // link's id), the sha256 of the answer is the ETag of the stored file, the identity and limits answers carry no case text, another case is refused, and nothing leaks into audit or logs.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_UploadsASlideToItsCaseOnly_TicketShownOnce_HashNeverReturned_AuditedAsTheCreator()
    {
        var s = await SceneAsync("link-flow");
        var other = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Published, Ct);
        var created = await CreateAsync(s.Owner, s.Case.Id);

        created.Ticket.Should().MatchRegex(TicketPattern());
        created.ToString().Should().NotContain(created.Ticket, "a logged or traced answer never prints the ticket");
        created.Url.Should().Be($"https://ipath.example.test/upload#{created.Ticket}");
        created.ExpiresOn.Should().BeCloseTo(_factory.Time.GetUtcNow().AddHours(UploadLinkSettings.DefaultLifetimeHours), TimeSpan.FromMinutes(1));
        var listed = await s.Owner.GetStringAsync($"/api/cases/{s.Case.Id}/upload-links", Ct);
        listed.Should().Contain(created.Ticket[..12]).And.Contain(created.Id.ToString()).And.NotContain(created.Ticket).And.NotContain(BearerTokens.Hash(created.Ticket)).And.NotContain("ticket");
        var row = await _factory.WithDbContextAsync(db => db.UploadLinks.AsNoTracking().SingleAsync(l => l.Id == created.Id, Ct));
        row.TokenHash.Should().Be(BearerTokens.Hash(created.Ticket));
        row.CreatedById.Should().Be(s.OwnerId);
        row.CaseId.Should().Be(s.Case.Id);

        using var link = _factory.CreateTokenClient(created.Ticket);
        var bytes = WsiContent.DziZip();
        var upload = await CaseEntryTests.UploadAsync(link, s.Case.Id, bytes, "slide.dzi.zip", "application/zip");
        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync(Ct));
        upload.Headers.Contains("Set-Cookie").Should().BeFalse("a link request never signs in");
        var slide = (await upload.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;
        slide.Kind.Should().Be(CaseDocumentKind.Wsi);
        slide.Sha256.Should().Be(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var download = await s.Owner.GetAsync($"/api/files/{slide.Id}", HttpCompletionOption.ResponseHeadersRead, Ct);
        download.Headers.ETag!.Tag.Should().Be($"\"{slide.Sha256}\"", "sha256 is the value the stored file's ETag carries (G4)");
        (await _factory.WithDbContextAsync(db => db.CaseImages.AsNoTracking().SingleAsync(i => i.Id == slide.Id, Ct))).CreatedBy.Should().Be(s.OwnerId.ToString(), "the slide is the creator's");

        var wrongCase = await CaseEntryTests.UploadAsync(link, other.Id, bytes, "slide.dzi.zip", "application/zip");
        await AccountTests.AssertProblemAsync(wrongCase, HttpStatusCode.Forbidden, "UploadLink.WrongCase");
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == other.Id, Ct))).Should().Be(0);

        var self = await link.GetAsync("/api/upload-link/self", Ct);
        var limits = await link.GetAsync("/api/upload-limits", Ct);
        self.StatusCode.Should().Be(HttpStatusCode.OK);
        limits.StatusCode.Should().Be(HttpStatusCode.OK);
        self.Headers.CacheControl!.NoStore.Should().BeTrue();
        var selfJson = (await self.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        selfJson["canUpload"]!.GetValue<bool>().Should().BeTrue();
        selfJson["caseId"]!.GetValue<Guid>().Should().Be(s.Case.Id, "the converter opens the case in the browser with this id (the link is bound to that one case; the id is no new secret)");
        selfJson["caseRef"]!.GetValue<string>().Should().Be(s.Case.Id.ToString("N")[^8..], "UPLOAD2: a short stable reference from the case id alone (the last 8 hex characters; the first 8 of a UUIDv7 are a timestamp)");
        selfJson["caseRef"]!.GetValue<string>().Should().MatchRegex("^[0-9a-f]{8}$");
        selfJson["caseCreatedOn"]!.GetValue<DateTimeOffset>().Should().BeCloseTo(s.Case.EnteredOn, TimeSpan.FromSeconds(1));
        selfJson["expiresOn"]!.GetValue<DateTimeOffset>().Should().BeCloseTo(created.ExpiresOn, TimeSpan.FromSeconds(1));
        var limitsJson = (await limits.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        limitsJson["maxFileBytes"]!.GetValue<long>().Should().BeGreaterThan(0);
        limitsJson["chunkBytes"]!.GetValue<long>().Should().Be(iPath.Application.UploadSessions.UploadSessionSettings.DefaultChunkBytes, "the limits tell the configured chunk size (UPRES1), 8 MiB by default");
        var groupName = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.Id == s.Group).Select(g => g.Name).SingleAsync(Ct));
        selfJson["caseTitle"]!.GetValue<string>().Should().Be(Title, "UPLOAD2 (decision of 4 Dec): the holder of the link sees the case's title and its group's name");
        selfJson["groupName"]!.GetValue<string>().Should().Be(groupName);
        (await self.Content.ReadAsStringAsync(Ct)).Should().NotContain("Confidential description").And.NotContain(s.Group.ToString()).And.NotContain(created.Ticket);
        foreach (var text in new[] { await limits.Content.ReadAsStringAsync(Ct), await wrongCase.Content.ReadAsStringAsync(Ct) })
        {
            text.Should().NotContain(Title).And.NotContain(s.Case.Id.ToString()).And.NotContain(s.Group.ToString()).And.NotContain(created.Ticket);
        }

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectType == "Case" && e.Action == "ImageAdded" && e.ObjectId == s.Case.Id.ToString()).ToListAsync(Ct));
        var added = entries.Should().ContainSingle().Subject;
        added.UserId.Should().Be(s.OwnerId.ToString());
        added.Payload.Should().Contain("upload link").And.Contain(created.Id.ToString());
        var linkEntries = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectType == "UploadLink" && e.ObjectId == created.Id.ToString()).ToListAsync(Ct));
        linkEntries.Should().ContainSingle(e => e.Action == "Created" && e.UserId == s.OwnerId.ToString());
        (await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Select(e => e.Payload).ToListAsync(Ct))).Should().NotContain(p => p.Contains(created.Ticket) || p.Contains(BearerTokens.Hash(created.Ticket)));
        _factory.Logs.Events.Should().NotContain(e => iPath.Api.Tests.Infrastructure.LogCapture.FullText(e).Contains(created.Ticket), "a ticket never reaches a log");
    }

    // Slides only: whatever else arrives (a picture, a PDF, a plain zip) is classified from its content, refused, and the stored file is removed again.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("png")]
    [InlineData("pdf")]
    [InlineData("zip")]
    public async Task Link_AnythingButASlide_IsRefusedAndNothingIsLeftBehind(string kind)
    {
        var s = await SceneAsync($"link-slides-{kind}");
        var created = await CreateAsync(s.Owner, s.Case.Id);
        using var link = _factory.CreateTokenClient(created.Ticket);
        var (bytes, name, type) = kind switch
        {
            "png" => (TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16), "photo.png", "image/png"),
            "pdf" => (WsiContent.Text("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n"), "report.pdf", "application/pdf"),
            _ => (WsiContent.PlainZip(), "data.zip", "application/zip"),
        };

        var response = await CaseEntryTests.UploadAsync(link, s.Case.Id, bytes, name, type);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "UploadLink.SlidesOnly");
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.CountAsync(d => d.CaseId == s.Case.Id, Ct))).Should().Be(0);
        BlobFiles(s.Case.Id).Should().BeEmpty("the stored file was removed again");

        // The same bytes through the creator's own session are stored: the refusal is the link's, not the file's.
        (await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, bytes, name, type)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // A link has no rights of its own. Every neighbour route is refused before it looks at the ticket, valid or not; a link cannot make links, read the case or its comments, reach another account's
    // data, delete, or use the case page's three endpoints. (UploadLinkScopeTests walks the whole endpoint table; these are the ones that matter.)
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_NeighbourRoutes_AreRefused_ValidOrNot()
    {
        var s = await SceneAsync("link-neighbours");
        var created = await CreateAsync(s.Owner, s.Case.Id);
        using var link = _factory.CreateTokenClient(created.Ticket);
        using var wrong = _factory.CreateTokenClient("ipu_wrong-ticket-for-the-neighbour-test");
        var id = s.Case.Id;

        foreach (var client in new[] { link, wrong })
        {
            foreach (var (method, path) in new[]
            {
                ("GET", $"/api/cases/{id}"),
                ("GET", $"/api/cases/{Guid.NewGuid()}"),
                ("DELETE", $"/api/cases/{id}"),
                ("POST", $"/api/cases/{id}/comments"),
                ("GET", $"/api/groups/{s.Group}"),
                ("GET", "/api/groups"),
                ("GET", "/api/account/me"),
                ("GET", "/api/admin/settings"),
                ("POST", $"/api/cases/{id}/upload-links"),
                ("GET", $"/api/cases/{id}/upload-links"),
                ("DELETE", $"/api/cases/{id}/upload-links/{created.Id}"),
                ("GET", $"/api/files/{Guid.NewGuid()}"),
                ("POST", "/api/account/logout"),
            })
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = method == "GET" || method == "DELETE" ? null : JsonContent.Create(new { }) };
                var response = await client.SendAsync(request, Ct);

                await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "UploadLink.NotAllowed");
            }
        }

        (await _factory.WithDbContextAsync(db => db.UploadLinks.CountAsync(l => l.CaseId == id, Ct))).Should().Be(1, "a link made no link");
        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => c.Id == id, Ct))).Should().Be(1);
    }

    // The schemes never mix: a link next to a cookie is not read (the cookie's account acts, as a cookie request), an API token reads the shared limits and nothing of the link's, a device is refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Schemes_CookieLinkTokenAndDeviceNeverMix()
    {
        var s = await SceneAsync("link-mix");
        var created = await CreateAsync(s.Owner, s.Case.Id);
        var (_, adminAccount) = await _factory.SignedInClientAsync("link-mix-admin", Ct, Roles.Admin);
        var token = await _factory.SeedApiTokenAsync(adminAccount.Id, [iPath.Application.ApiTokens.ApiScopes.CasesRead], Ct);
        var device = await _factory.PairAsync(s.Owner, "Link mix", Ct);

        using var cookieAndLink = new HttpRequestMessage(HttpMethod.Get, "/api/upload-link/self");
        cookieAndLink.Headers.Authorization = new AuthenticationHeaderValue("Bearer", created.Ticket);
        await AccountTests.AssertProblemAsync(await s.Owner.SendAsync(cookieAndLink, Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");

        using var uploadWithBoth = new HttpRequestMessage(HttpMethod.Post, $"/api/cases/{s.Case.Id}/images") { Content = Multipart(TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16), "photo.png", "image/png") };
        uploadWithBoth.Headers.Authorization = new AuthenticationHeaderValue("Bearer", created.Ticket);
        (await s.Owner.SendAsync(uploadWithBoth, Ct)).StatusCode.Should().Be(HttpStatusCode.Created, "a cookie request: the ticket is not looked at, so a picture is stored as the cookie's account may");

        (await token.Client.GetAsync("/api/upload-limits", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(await token.Client.GetAsync("/api/upload-link/self", Ct), HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await AccountTests.AssertProblemAsync(await device.Client.GetAsync("/api/upload-limits", Ct), HttpStatusCode.Forbidden, "Device.NotAllowed");
        await AccountTests.AssertProblemAsync(await device.Client.GetAsync("/api/upload-link/self", Ct), HttpStatusCode.Forbidden, "Device.NotAllowed");

        // A link is no device token, no API token: its own routes are the only ones, and its ticket reaches nothing of theirs.
        using var link = _factory.CreateTokenClient(created.Ticket);
        await AccountTests.AssertProblemAsync(await link.GetAsync("/api/devices/self", Ct), HttpStatusCode.Forbidden, "UploadLink.NotAllowed");
        await AccountTests.AssertProblemAsync(await link.GetAsync("/api/admin/questionnaires", Ct), HttpStatusCode.Forbidden, "UploadLink.NotAllowed");
    }

    // Each way a link ends. After it the link answers 401 UploadLink.Refused (one code for all of them), the refusal is audited with its reason, and a second link of another case of the same
    // creator, or another person's link, is not touched.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("revoked", "Revoked")]
    [InlineData("creator locked", "CreatorCannotAct")]
    [InlineData("creator banned", "CreatorCannotAct")]
    [InlineData("creator left the community", "CannotUploadToCase")]
    [InlineData("case removed", "CannotUploadToCase")]
    [InlineData("case discarded", "CannotUploadToCase")]
    [InlineData("reset by link", "Revoked")]
    [InlineData("break-glass reset", "Revoked")]
    [InlineData("account deleted", "CreatorGone")]
    public async Task Link_Dies_WhenItsCaseOrItsCreatorsRightsGoAway(string flow, string reason)
    {
        var s = await SceneAsync($"link-dies-{flow.Replace(' ', '-')}");
        var draft = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Draft, Ct);
        var survivor = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Published, Ct);
        // "account deleted": the creator is a moderator, who owns nothing (an owner's cases keep the account from being deleted); the link is on the owner's case, i.e. on another person's case.
        var creator = s.Owner;
        var creatorId = s.OwnerId;
        if (flow == "account deleted")
        {
            var (moderator, moderatorAccount) = await _factory.SignedInClientAsync("link-erased-mod", Ct);
            await _factory.AddMembershipAsync(s.Community, moderatorAccount.Id, CommunityRole.Member, Ct);
            await _factory.AssignModeratorAsync(s.Group, moderatorAccount.Id, Ct);
            (creator, creatorId) = (moderator, moderatorAccount.Id);
        }

        var created = await CreateAsync(creator, flow == "case discarded" ? draft.Id : s.Case.Id);
        var theOther = await CreateAsync(s.Owner, survivor.Id);
        using var link = _factory.CreateTokenClient(created.Ticket);
        using var untouched = _factory.CreateTokenClient(theOther.Ticket);
        (await link.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        switch (flow)
        {
            case "revoked":
                (await s.Owner.DeleteAsync($"/api/cases/{s.Case.Id}/upload-links/{created.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                (await s.Owner.DeleteAsync($"/api/cases/{s.Case.Id}/upload-links/{created.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "revoking twice changes nothing");
                break;
            case "creator locked":
                await _factory.MakeUnableToActAsync(s.OwnerId, UnableToAct.Locked);
                break;
            case "creator banned":
                await _factory.MakeUnableToActAsync(s.OwnerId, UnableToAct.Banned);
                break;
            case "creator left the community":
                await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == s.OwnerId)), Ct);
                break;
            case "case removed":
                await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == s.Case.Id).Remove("Test removal", _factory.Time.GetUtcNow()), Ct);
                break;
            case "case discarded":
                (await s.Owner.DeleteAsync($"/api/cases/{draft.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                (await _factory.WithDbContextAsync(db => db.UploadLinks.CountAsync(l => l.CaseId == draft.Id, Ct))).Should().Be(0, "a deleted case takes its links along");
                break;
            case "reset by link":
                string reset;
                await using (var scope = _factory.Services.CreateAsyncScope())
                {
                    var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
                    reset = await users.GeneratePasswordResetTokenAsync(await users.FindByIdAsync(s.OwnerId.ToString()) ?? throw new InvalidOperationException());
                }

                using (var anonymous = _factory.CreateBrowser())
                {
                    (await anonymous.PostAsJsonAsync("/api/account/password/reset", new { userId = s.OwnerId, token = reset, newPassword = TestAccounts.OtherPassword }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                }

                break;
            case "break-glass reset":
                await using (var scope = _factory.Services.CreateAsyncScope())
                {
                    var result = await scope.ServiceProvider.GetRequiredService<iPath.Infrastructure.Accounts.BreakGlass>().ResetPasswordAsync(s.OwnerEmail, TestAccounts.OtherPassword, "ops", Ct);
                    result.Outcome.Should().Be(iPath.Infrastructure.Accounts.BreakGlassOutcome.Done);
                }

                break;
            default:
                await _factory.WithDbContextAsync(async db =>
                {
                    db.Users.Remove(await db.Users.SingleAsync(u => u.Id == creatorId, Ct));
                    await db.SaveChangesAsync(Ct);
                    return 0;
                });
                break;
        }

        var answer = await link.GetAsync("/api/upload-link/self", Ct);
        await AccountTests.AssertProblemAsync(answer, HttpStatusCode.Unauthorized, "UploadLink.Refused");
        answer.Headers.WwwAuthenticate.Should().ContainSingle(h => h.Scheme == "Bearer");
        await AccountTests.AssertProblemAsync(await CaseEntryTests.UploadAsync(link, flow == "case discarded" ? draft.Id : s.Case.Id, WsiContent.DziZip(), "slide.dzi.zip", "application/zip"), HttpStatusCode.Unauthorized, "UploadLink.Refused");

        if (flow == "case discarded")
        {
            return;
        }

        var refused = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectType == "UploadLink" && e.ObjectId == created.Id.ToString() && e.Action == "Refused").ToListAsync(Ct));
        if (flow == "reset by link" || flow == "break-glass reset" || flow == "revoked")
        {
            var revoked = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectType == "UploadLink" && e.ObjectId == created.Id.ToString() && e.Action == "Revoked").ToListAsync(Ct));
            revoked.Should().ContainSingle().Which.Payload.Should().Contain(flow == "revoked" ? "User" : "Recovery", "the revocation is audited with its reason");
        }

        if (flow == "case removed")
        {
            // The case's removal deleted its links in the same save: the ticket is simply unknown now.
            (await _factory.WithDbContextAsync(db => db.UploadLinks.CountAsync(l => l.Id == created.Id, Ct))).Should().Be(0);
            return;
        }

        // The first refusal names the cause and revokes the row; the next one only finds it revoked (a refusal is written once per link and reason in five minutes).
        refused.Should().Contain(e => e.Payload.Contains(reason)).And.OnlyContain(e => !e.Payload.Contains(created.Ticket));
        refused.Should().HaveCountLessThanOrEqualTo(flow is "revoked" or "reset by link" or "break-glass reset" ? 1 : 2);
        if (flow is not ("revoked" or "reset by link" or "break-glass reset"))
        {
            (await _factory.WithDbContextAsync(db => db.UploadLinks.AsNoTracking().SingleAsync(l => l.Id == created.Id, Ct))).RevokeReason.Should().Be(reason);
        }
        if (flow is "creator locked" or "creator banned" or "creator left the community" or "reset by link" or "break-glass reset")
        {
            return; // The other link has the same creator: it is dead as well. The next line is for the flows that leave the creator able to upload to the other case.
        }

        (await untouched.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "another link is independent");
    }

    // A dead link stays dead: a use-time refusal ends the link for good, so undoing the cause (the member comes back, the case is restored) never revives it. A case that is removed takes its links
    // along in the same save (so a case an import re-run restores has none).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_StaysDead_WhenTheCauseIsUndone_AndARemovedCaseTakesItsLinksAlong()
    {
        var s = await SceneAsync("link-revival");
        var created = await CreateAsync(s.Owner, s.Case.Id);
        var removable = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Published, Ct);
        var onRemovable = await CreateAsync(s.Owner, removable.Id);
        using var link = _factory.CreateTokenClient(created.Ticket);
        using var onRemoved = _factory.CreateTokenClient(onRemovable.Ticket);

        // The creator leaves the community: refused, and revoked in the table; the creator comes back: still refused.
        var membership = (await _factory.MembershipAsync(s.Community, s.OwnerId, Ct))!;
        await _factory.SaveAsync(db => db.CommunityMemberships.Remove(db.CommunityMemberships.Single(m => m.Id == membership.Id)), Ct);
        await AccountTests.AssertProblemAsync(await link.GetAsync("/api/upload-link/self", Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");
        (await _factory.WithDbContextAsync(db => db.UploadLinks.AsNoTracking().SingleAsync(l => l.Id == created.Id, Ct))).RevokedOn.Should().NotBeNull();
        await _factory.AddMembershipAsync(s.Community, s.OwnerId, CommunityRole.Member, Ct);
        await AccountTests.AssertProblemAsync(await link.GetAsync("/api/upload-link/self", Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");

        // The case is removed (the same save deletes its links), then restored: the link of that case stays gone.
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == removable.Id).Remove("Test removal", _factory.Time.GetUtcNow()), Ct);
        (await _factory.WithDbContextAsync(db => db.UploadLinks.CountAsync(l => l.CaseId == removable.Id, Ct))).Should().Be(0);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == removable.Id)).Property(nameof(Case.State)).CurrentValue = CaseState.Published, Ct);
        await AccountTests.AssertProblemAsync(await onRemoved.GetAsync("/api/upload-link/self", Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");
    }

    // The holder of a link does not learn that the link is alive but its creator has terms to accept: the same 401 as for a dead link.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_CreatorMustAcceptTerms_AnswersLikeADeadLink()
    {
        var s = await SceneAsync("link-terms");
        var created = await CreateAsync(s.Owner, s.Case.Id);
        await _factory.SaveAsync(db =>
        {
            if (!db.TermsVersions.Any(t => t.ScopeKey == iPath.Domain.Communities.TermsVersion.GeneralScope))
            {
                db.TermsVersions.Add(iPath.Domain.Communities.TermsVersion.Create(Guid.CreateVersion7(), null, 1, "# General terms", _factory.Time.GetUtcNow()).Value);
            }

            db.Entry(db.Users.Single(u => u.Id == s.OwnerId)).Property(u => u.MustAcceptTerms).CurrentValue = true;
        }, Ct);
        using var link = _factory.CreateTokenClient(created.Ticket);

        await AccountTests.AssertProblemAsync(await link.GetAsync("/api/upload-link/self", Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");
        await AccountTests.AssertProblemAsync(await CaseEntryTests.UploadAsync(link, s.Case.Id, WsiContent.DziZip(), "slide.dzi.zip", "application/zip"), HttpStatusCode.Unauthorized, "UploadLink.Refused");
    }

    // Who may make, list and revoke links on the case page: an editor of the case. A plain member who is not the owner, and a person who does not see the case, may not; a moderator may list and revoke
    // the owner's link; at most ten active links per case; the case page's endpoints are cookie-only and read-only mode blocks making one but not revoking.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CasePage_WhoMayMakeListAndRevoke_TenLinksAtMost_NoStoreAnswers()
    {
        var s = await SceneAsync("link-page");
        var (moderator, moderatorAccount) = await _factory.SignedInClientAsync("link-moderator", Ct);
        await _factory.AddMembershipAsync(s.Community, moderatorAccount.Id, CommunityRole.Member, Ct);
        await _factory.AssignModeratorAsync(s.Group, moderatorAccount.Id, Ct);
        var (member, memberAccount) = await _factory.SignedInClientAsync("link-member", Ct);
        await _factory.AddMembershipAsync(s.Community, memberAccount.Id, CommunityRole.Member, Ct);
        var (stranger, _) = await _factory.SignedInClientAsync("link-stranger", Ct);
        var path = $"/api/cases/{s.Case.Id}/upload-links";

        var raw = await s.Owner.PostAsync(path, null, Ct);
        raw.StatusCode.Should().Be(HttpStatusCode.Created);
        raw.Headers.CacheControl!.NoStore.Should().BeTrue();
        var owners = (await raw.Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
        (await member.PostAsync(path, null, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a member who is no editor of the case");
        (await member.GetAsync(path, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await stranger.PostAsync(path, null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a case that is not theirs to see");
        (await stranger.GetAsync(path, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await stranger.DeleteAsync($"{path}/{owners.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await member.DeleteAsync($"{path}/{owners.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var seenByModerator = await moderator.GetStringAsync(path, Ct);
        seenByModerator.Should().Contain(owners.Id.ToString()).And.Contain("\"mine\":false");
        (await s.Owner.GetStringAsync(path, Ct)).Should().Contain("\"mine\":true");
        (await moderator.DeleteAsync($"{path}/{Guid.NewGuid()}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await moderator.DeleteAsync($"/api/cases/{Guid.NewGuid()}/upload-links/{owners.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var elsewhere = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Published, Ct);
        (await s.Owner.DeleteAsync($"/api/cases/{elsewhere.Id}/upload-links/{owners.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a link is revoked through its own case only");

        for (var i = 1; i < UploadLink.MaxActivePerCase; i++)
        {
            (await s.Owner.PostAsync(path, null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        await AccountTests.AssertProblemAsync(await s.Owner.PostAsync(path, null, Ct), HttpStatusCode.Conflict, "UploadLink.LimitReached");
        (await moderator.DeleteAsync($"{path}/{owners.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "an editor who is not the creator may revoke");
        (await s.Owner.PostAsync(path, null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created, "a revoked link frees its place");
        using var dead = _factory.CreateTokenClient(owners.Ticket);
        (await dead.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // CSRF: a page of another origin cannot make, list or revoke links with the session's cookie.
        foreach (var (method, url) in new[] { (HttpMethod.Post, path), (HttpMethod.Delete, $"{path}/{owners.Id}") })
        {
            using var forged = new HttpRequestMessage(method, url);
            forged.Headers.Add("Origin", "https://evil.example.org");
            await AccountTests.AssertProblemAsync(await s.Owner.SendAsync(forged, Ct), HttpStatusCode.Forbidden, "Request.CrossOrigin");
        }

        // Cookie only: the case page's endpoints are not for a device or an API token (the committed lists and the walk say so for all of them; here one of each).
        var device = await _factory.PairAsync(s.Owner, "Link page", Ct);
        await AccountTests.AssertProblemAsync(await device.Client.PostAsync(path, null, Ct), HttpStatusCode.Forbidden, "Device.NotAllowed");

        // Read-only mode: making a link is a write and is blocked, revoking ends access and stays open; a link's upload is blocked too (also for a system admin creator).
        var (adminCreator, adminAccount) = await _factory.SignedInClientAsync("link-page-admin2", Ct, Roles.Admin);
        await _factory.AddMembershipAsync(s.Community, adminAccount.Id, CommunityRole.Member, Ct);
        var adminCase = await _factory.CreateCaseAsync(s.Group, adminAccount.Id, CaseState.Published, Ct);
        var adminLink = await CreateAsync(adminCreator, adminCase.Id);
        await SetReadOnlyAsync(true);
        try
        {
            await AccountTests.AssertProblemAsync(await s.Owner.PostAsync(path, null, Ct), HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            using var viaLink = _factory.CreateTokenClient(adminLink.Ticket);
            await AccountTests.AssertProblemAsync(await CaseEntryTests.UploadAsync(viaLink, adminCase.Id, WsiContent.DziZip(), "slide.dzi.zip", "application/zip"), HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            (await viaLink.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await s.Owner.DeleteAsync($"{path}/{(await s.Owner.GetFromJsonAsync<List<UploadLinkDto>>(path, Ct))![0].Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
        finally
        {
            await SetReadOnlyAsync(false);
        }
    }

    // The two cleanups the import owner asked for (no foreign keys): the daily job deletes the links of a case that does not exist, was removed or is a trashed draft, and the links of an account that does not
    // exist (an erased user, also on someone else's case); a live link, a link of a live case of another creator and a recently dead one stay for now, a long-dead one goes. A case that
    // is deleted through the application takes its links along (the "case discarded" row above).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DailyCleanup_DeletesLinksOfMissingRemovedTrashedCasesAndErasedAccounts_KeepsTheRest()
    {
        var s = await SceneAsync("link-cleanup");
        var now = _factory.Time.GetUtcNow();
        var (erased, erasedAccount) = await _factory.SignedInClientAsync("link-erased", Ct);
        erased.Dispose();
        await _factory.AddMembershipAsync(s.Community, erasedAccount.Id, CommunityRole.Member, Ct);
        var removed = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Removed, Ct);
        var trashed = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == trashed.Id).MoveToTrash(0, now), Ct);
        var live = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Published, Ct);

        async Task<Guid> Seed(Guid caseId, Guid creatorId, TimeSpan expiresIn, TimeSpan? revokedAgo = null)
        {
            var link = UploadLink.Create(Guid.CreateVersion7(), caseId, creatorId, BearerTokens.Hash(Guid.NewGuid().ToString()), "ipu_seeded", now - TimeSpan.FromDays(30), now + expiresIn);
            if (revokedAgo is { } ago)
            {
                link.Revoke(now - ago, "test", "User");
            }

            await _factory.SaveAsync(db => db.UploadLinks.Add(link), Ct);
            return link.Id;
        }

        var keep = new List<Guid>
        {
            await Seed(live.Id, s.OwnerId, TimeSpan.FromHours(5)),
            await Seed(live.Id, s.OwnerId, TimeSpan.FromHours(-5)),
            await Seed(live.Id, s.OwnerId, TimeSpan.FromDays(1), TimeSpan.FromDays(1)),
        };
        var go = new List<Guid>
        {
            await Seed(Guid.NewGuid(), s.OwnerId, TimeSpan.FromHours(5)),
            await Seed(removed.Id, s.OwnerId, TimeSpan.FromHours(5)),
            await Seed(trashed.Id, s.OwnerId, TimeSpan.FromHours(5)),
            await Seed(live.Id, erasedAccount.Id, TimeSpan.FromHours(5)),
            await Seed(live.Id, s.OwnerId, TimeSpan.FromDays(-8)),
            await Seed(live.Id, s.OwnerId, TimeSpan.FromDays(3), TimeSpan.FromDays(8)),
        };
        await _factory.WithDbContextAsync(async db =>
        {
            db.Users.Remove(await db.Users.SingleAsync(u => u.Id == erasedAccount.Id, Ct));
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var job = scope.ServiceProvider.GetServices<IDailyCleanup>().Single(c => c.Name == "UploadLinks");
            await job.RunAsync(scope.ServiceProvider, Ct);
        }

        var left = await _factory.WithDbContextAsync(db => db.UploadLinks.AsNoTracking().Select(l => l.Id).ToListAsync(Ct));
        left.Should().Contain(keep).And.NotContain(go);
    }

    // UPLOAD2 (decision of 4 Dec): the title and the group name go to the link's holder. A dead link still gets nothing, and neither text reaches a log or an audit entry.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Self_ReturnsTitleAndGroupName_ADeadLinkGetsNothing_NeitherReachesLogsOrAudit()
    {
        var s = await SceneAsync("link-title");
        var created = await CreateAsync(s.Owner, s.Case.Id);
        using var link = _factory.CreateTokenClient(created.Ticket);

        var answer = await link.GetFromJsonAsync<JsonNode>("/api/upload-link/self", Ct);
        answer!["caseTitle"]!.GetValue<string>().Should().Be(Title);
        answer["groupName"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
        var groupName = answer["groupName"]!.GetValue<string>();
        var dto = new UploadLinkSelfDto(s.Case.Id, DateTimeOffset.UnixEpoch, null, DateTimeOffset.UnixEpoch, true, true, "abcd1234", Title, groupName);
        dto.ToString().Should().NotContain(Title).And.NotContain(groupName, "a logged or traced answer prints neither");

        (await s.Owner.DeleteAsync($"/api/cases/{s.Case.Id}/upload-links/{created.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var dead = await link.GetAsync("/api/upload-link/self", Ct);
        await AccountTests.AssertProblemAsync(dead, HttpStatusCode.Unauthorized, "UploadLink.Refused");
        (await dead.Content.ReadAsStringAsync(Ct)).Should().NotContain(Title).And.NotContain(groupName);

        (await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectType == "UploadLink").Select(e => e.Payload).ToListAsync(Ct))).Should().NotContain(p => p.Contains(Title) || p.Contains(groupName));
        _factory.Logs.Events.Should().NotContain(e => LogCapture.FullText(e).Contains(Title), "no title in a log");
    }

    // The title as the converter gets it: null when the case has none yet, trimmed, cut at 200 characters.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void TitleOf_NullWhenEmpty_TrimmedAndCutAt200()
    {
        UploadLinkSelfDto.TitleOf(null).Should().BeNull();
        UploadLinkSelfDto.TitleOf("   ").Should().BeNull();
        UploadLinkSelfDto.TitleOf("  A title ").Should().Be("A title");
        UploadLinkSelfDto.TitleOf(new string('t', 250)).Should().HaveLength(200);
    }

    private async Task<UploadLinkCreatedDto> CreateAsync(HttpClient creator, Guid caseId)
    {
        var response = await creator.PostAsync($"/api/cases/{caseId}/upload-links", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        response.Headers.CacheControl!.NoStore.Should().BeTrue("the answer that holds the ticket is never cached");
        return (await response.Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
    }

    private async Task<Scene> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, prefix);
        await _factory.SetSlideScanAsync(community.Id, true, Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, account) = await _factory.SignedInClientAsync(prefix, Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct, title: Title, description: "Confidential description of the case");
        return new Scene(community.Id, group.Id, owner, account.Id, account.Email, @case);
    }

    private sealed record Scene(Guid Community, Guid Group, HttpClient Owner, Guid OwnerId, string OwnerEmail, Case Case);

    private string[] BlobFiles(Guid caseId)
    {
        var folder = Path.Combine(_factory.FilesRoot, "blobs", "cases", caseId.ToString("N"));
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    private static MultipartFormDataContent Multipart(byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return form;
    }

    private Task SetReadOnlyAsync(bool on) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { ReadOnly = on }, _factory.Time.GetUtcNow());
        },
        Ct);

    [GeneratedRegex("^ipu_[A-Za-z0-9_-]{43}$")]
    private static partial Regex TicketPattern();

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteUploadLinkTests(SqliteApiFactory factory) : UploadLinkTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresUploadLinkTests(PostgresApiFactory factory) : UploadLinkTests(factory), IClassFixture<PostgresApiFactory>;
