using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Communities;

// Done-when items 4, 5 and 6: communities, members and community admins, slugs, the anonymous entry page, the default
// community, terms versions, and /me's memberships; with the community-scope attacker variations of item 2.
public abstract class CommunityAdminTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_SystemAdmin_AllFieldsStoredSlugLowerCaseAndAudited()
    {
        var (admin, account) = await AdminAsync();
        var slug = TestCommunities.NewSlug("Patho");
        var name = TestCommunities.NewName("Pathology");

        var response = await admin.PostAsJsonAsync(
            "/api/communities",
            new { name, description = "Cases", slug = $" {slug.ToUpperInvariant()} ", portalText = "# Welcome", acceptsRegistrations = true },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = (await response.Content.ReadFromJsonAsync<CommunityDto>(Ct))!;
        dto.Should().BeEquivalentTo(new { Name = name, Description = "Cases", Slug = slug.ToLowerInvariant(), PortalText = "# Welcome", AcceptsRegistrations = true });
        (await _factory.CommunityAuditAsync(dto.Id, Ct)).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Action = "Created",
            UserId = account.Id.ToString(),
            Payload = $"{{\"Name\":\"{name}\",\"Slug\":\"{slug.ToLowerInvariant()}\"}}",
        });
    }

    // Slugs are unique in every spelling: stored lower-case, compared lower-case, on create and on edit.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Slug_TakenInAnyCase_Returns409OnCreateAndOnEdit(bool upperCase)
    {
        var (admin, _) = await AdminAsync();
        var existing = await _factory.CreateCommunityAsync(Ct, "Taken");
        var other = await _factory.CreateCommunityAsync(Ct, "Other");
        var slug = upperCase ? existing.Slug.ToUpperInvariant() : existing.Slug;

        var created = await admin.PostAsJsonAsync("/api/communities", new { name = TestCommunities.NewName("Clash"), slug }, Ct);
        var edited = await admin.PutAsJsonAsync($"/api/communities/{other.Id}", new { version = 0, commentGraceMinutes = (int?)null, storageProfile = (string?)null, name = other.Name, description = (string?)null, slug, portalText = (string?)null, acceptsRegistrations = false }, Ct);

        await AccountTests.AssertProblemAsync(created, HttpStatusCode.Conflict, "Community.SlugTaken");
        await AccountTests.AssertProblemAsync(edited, HttpStatusCode.Conflict, "Community.SlugTaken");
        (await _factory.FindCommunityAsync(other.Id, Ct)).Slug.Should().Be(other.Slug);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("a/b-c")]
    [InlineData("ab")]
    [InlineData("pathologié")]
    [InlineData("")]
    public async Task Create_SlugNotUrlSafe_Returns400(string slug)
    {
        var (admin, _) = await AdminAsync();

        var response = await admin.PostAsJsonAsync("/api/communities", new { name = TestCommunities.NewName("Bad"), slug }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Community.InvalidSlug");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Edit_CommunityAdmin_ChangesItsCommunityAndTheAuditListsEachChange()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Editable");
        var (communityAdmin, account) = await CommunityAdminAsync(community.Id);
        var name = TestCommunities.NewName("Renamed");

        var response = await communityAdmin.PutAsJsonAsync(
            $"/api/communities/{community.Id}",
            new { version = 0, commentGraceMinutes = (int?)null, storageProfile = (string?)null, name, description = "New description", portalText = "Hello", acceptsRegistrations = true, slug = community.Slug.ToUpperInvariant() },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the same slug in another case is no change");
        (await _factory.FindCommunityAsync(community.Id, Ct)).Should().BeEquivalentTo(new
        {
            Name = name,
            Description = "New description",
            PortalText = "Hello",
            AcceptsRegistrations = true,
            community.Slug,
            ModifiedBy = account.Id.ToString(),
        });
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Should().ContainSingle(e => e.Action == "Edited").Which.Payload.Should().Be(
            $"{{\"Changes\":{{\"Name\":{{\"Old\":\"{community.Name}\",\"New\":\"{name}\"}},\"Description\":{{\"Changed\":true}},\"PortalText\":{{\"Changed\":true}},\"AcceptsRegistrations\":{{\"Old\":\"False\",\"New\":\"True\"}}}}}}");
    }

    // A community admin may not change the slug (21 §5); the whole edit is refused, nothing changes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Edit_CommunityAdminChangesTheSlug_Refused403AndNothingChanges()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Slugged");
        var (communityAdmin, _) = await CommunityAdminAsync(community.Id);

        var response = await communityAdmin.PutAsJsonAsync(
            $"/api/communities/{community.Id}",
            new { version = 0, commentGraceMinutes = (int?)null, storageProfile = (string?)null, name = TestCommunities.NewName("Sneaky"), description = (string?)null, slug = TestCommunities.NewSlug("moved"), portalText = (string?)null, acceptsRegistrations = false },
            Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Authorization.Forbidden");
        (await _factory.FindCommunityAsync(community.Id, Ct)).Should().BeEquivalentTo(new { community.Name, community.Slug });
    }

    // Attacker variation: ids from another community. A community admin acts on the other community directly, or names
    // the other community's member through their own community.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("edit")]
    [InlineData("list")]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("terms")]
    public async Task OtherCommunity_ByAnotherCommunitysAdmin_Refused403AndUntouched(string action)
    {
        var own = await _factory.CreateCommunityAsync(Ct, "Own");
        var other = await _factory.CreateCommunityAsync(Ct, "Foreign");
        var member = await _factory.CreateAccountAsync("foreignmember", Ct, password: null);
        await _factory.AddMembershipAsync(other.Id, member.Id, CommunityRole.Member, Ct);
        var (communityAdmin, _) = await CommunityAdminAsync(own.Id);
        var auditBefore = (await _factory.CommunityAuditAsync(other.Id, Ct)).Count;

        var response = action switch
        {
            "edit" => await communityAdmin.PutAsJsonAsync($"/api/communities/{other.Id}", new { version = 0, commentGraceMinutes = (int?)null, storageProfile = (string?)null, name = TestCommunities.NewName("Taken over"), description = (string?)null, slug = (string?)null, portalText = (string?)null, acceptsRegistrations = false }, Ct),
            "list" => await communityAdmin.GetAsync($"/api/communities/{other.Id}/members", Ct),
            "add" => await communityAdmin.PostAsJsonAsync($"/api/communities/{other.Id}/members", new { userId = (await _factory.CreateAccountAsync("x", Ct, password: null)).Id }, Ct),
            "remove" => await communityAdmin.DeleteAsync($"/api/communities/{other.Id}/members/{member.Id}", Ct),
            _ => await communityAdmin.PutAsJsonAsync($"/api/communities/{other.Id}/terms", new { text = "Mine now" }, Ct),
        };

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Authorization.Forbidden");
        (await _factory.CommunityAuditAsync(other.Id, Ct)).Should().HaveCount(auditBefore);
        (await _factory.MembershipAsync(other.Id, member.Id, Ct)).Should().NotBeNull();
        (await _factory.FindCommunityAsync(other.Id, Ct)).Name.Should().Be(other.Name);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RemoveMember_OtherCommunitysMemberThroughTheOwnCommunity_404AndTheMembershipStays()
    {
        var own = await _factory.CreateCommunityAsync(Ct, "Own");
        var other = await _factory.CreateCommunityAsync(Ct, "Foreign");
        var member = await _factory.CreateAccountAsync("foreignmember", Ct, password: null);
        await _factory.AddMembershipAsync(other.Id, member.Id, CommunityRole.Member, Ct);
        var (communityAdmin, _) = await CommunityAdminAsync(own.Id);

        var response = await communityAdmin.DeleteAsync($"/api/communities/{own.Id}/members/{member.Id}", Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.NotFound, "Community.MembershipNotFound");
        (await _factory.MembershipAsync(other.Id, member.Id, Ct)).Should().NotBeNull();
    }

    // Attacker variation: a community admin appointing an admin, directly or by asking for the role when adding.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AppointAdmin_ByCommunityAdmin_Refused403AndAddingWithARoleAddsAMember()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Appoint");
        var (communityAdmin, actor) = await CommunityAdminAsync(community.Id);
        var member = await _factory.CreateAccountAsync("wannabe", Ct, password: null);
        var joiner = await _factory.CreateAccountAsync("joiner", Ct, password: null);
        await _factory.AddMembershipAsync(community.Id, member.Id, CommunityRole.Member, Ct);

        var appoint = await communityAdmin.PutAsJsonAsync($"/api/communities/{community.Id}/members/{member.Id}/role", new { role = "Admin" }, Ct);
        var add = await communityAdmin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { joiner.Email, role = "Admin" }, Ct);
        var self = await communityAdmin.PutAsJsonAsync($"/api/communities/{(await _factory.CreateCommunityAsync(Ct, "Elsewhere")).Id}/members/{actor.Id}/role", new { role = "Admin" }, Ct);

        await AccountTests.AssertProblemAsync(appoint, HttpStatusCode.Forbidden, "Authorization.Forbidden");
        await AccountTests.AssertProblemAsync(self, HttpStatusCode.Forbidden, "Authorization.Forbidden");
        add.StatusCode.Should().Be(HttpStatusCode.Created);
        (await _factory.MembershipAsync(community.Id, member.Id, Ct))!.Role.Should().Be(CommunityRole.Member);
        (await _factory.MembershipAsync(community.Id, joiner.Id, Ct))!.Role.Should().Be(CommunityRole.Member);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Members_CommunityAdminAddsByEmailInAnyCaseListsAndRemoves_AllAudited()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Members");
        var (communityAdmin, actor) = await CommunityAdminAsync(community.Id);
        var joiner = await _factory.CreateAccountAsync("joiner", Ct, password: null);

        var added = await communityAdmin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { email = $" {joiner.Email.ToUpperInvariant()} " }, Ct);
        var again = await communityAdmin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { userId = joiner.Id }, Ct);
        var list = await communityAdmin.GetFromJsonAsync<List<MemberDto>>($"/api/communities/{community.Id}/members", AdminUserTests.JsonOptions, Ct);
        var removed = await communityAdmin.DeleteAsync($"/api/communities/{community.Id}/members/{joiner.Id}", Ct);

        added.StatusCode.Should().Be(HttpStatusCode.Created);
        await AccountTests.AssertProblemAsync(again, HttpStatusCode.Conflict, "Community.AlreadyMember");
        list.Should().ContainEquivalentOf(new { UserId = joiner.Id, joiner.UserName, Role = CommunityRole.Member })
            .And.ContainEquivalentOf(new { UserId = actor.Id, Role = CommunityRole.Admin });
        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.MembershipAsync(community.Id, joiner.Id, Ct)).Should().BeNull();
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Where(e => e.Payload.Contains(joiner.Id.ToString(), StringComparison.Ordinal))
            .Select(e => (e.UserId, e.Action, e.Payload))
            .Should().BeEquivalentTo([
                (actor.Id.ToString(), "MemberAdded", $"{{\"UserId\":\"{joiner.Id}\",\"Role\":\"Member\"}}"),
                (actor.Id.ToString(), "MemberRemoved", $"{{\"UserId\":\"{joiner.Id}\",\"Role\":\"Member\"}}")]);
    }

    // Fix 4 (decision Q1): adding by email tells a community admin whether an address has an account. An unknown address
    // answers 404 without echoing it, and the lookup is audited with the actor and a hash of the address, never the address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddMember_UnknownEmail_404NothingEchoedAndAuditedWithoutTheAddress()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Lookup");
        var (communityAdmin, actor) = await CommunityAdminAsync(community.Id);
        var email = Mailpit.Recipient("nobody");

        var response = await communityAdmin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { email = $" {email.ToUpperInvariant()} " }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.NotFound, "Account.NotFound");
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContainEquivalentOf(email);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(email.ToUpperInvariant())));
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Should().ContainSingle(e => e.Action == "MemberLookupFailed").Which.Should().BeEquivalentTo(new
        {
            UserId = actor.Id.ToString(),
            Payload = $"{{\"AddressHash\":\"{hash}\"}}",
        });
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.Payload.Contains(email), Ct))).Should().Be(0);
    }

    // Fix 9: an edit names every field; a missing one is a 400, never a silent clear.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("name")]
    [InlineData("description")]
    [InlineData("slug")]
    [InlineData("portalText")]
    [InlineData("acceptsRegistrations")]
    [InlineData("commentGraceMinutes")]
    [InlineData("storageProfile")]
    public async Task Edit_FieldMissing_Returns400AndNothingChanges(string missing)
    {
        var (admin, _) = await AdminAsync();
        var community = await CreateAsync(admin, new { name = TestCommunities.NewName("Complete"), slug = TestCommunities.NewSlug(), description = "Kept", portalText = "Kept", acceptsRegistrations = true });
        var body = new Dictionary<string, object?>
        {
            ["name"] = TestCommunities.NewName("Changed"),
            ["description"] = "Changed",
            ["slug"] = null,
            ["portalText"] = "Changed",
            ["acceptsRegistrations"] = false,
            ["version"] = 0,
            ["commentGraceMinutes"] = null,
            ["storageProfile"] = null,
        };
        body.Remove(missing);

        var response = await admin.PutAsJsonAsync($"/api/communities/{community.Id}", body, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _factory.FindCommunityAsync(community.Id, Ct)).Should().BeEquivalentTo(new { community.Name, Description = "Kept", PortalText = "Kept", AcceptsRegistrations = true });
    }

    // Fix 9: who created or changed a community is shown to those who may edit it only.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetCommunity_PlainUserSeesNoPeopleTheCommunityAdminDoes()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "People");
        var (communityAdmin, _) = await CommunityAdminAsync(community.Id);
        var (user, _) = await _factory.SignedInClientAsync("plain", Ct);

        var asUser = await user.GetFromJsonAsync<CommunityDto>($"/api/communities/{community.Id}", Ct);
        var asAdmin = await communityAdmin.GetFromJsonAsync<CommunityDto>($"/api/communities/{community.Id}", Ct);

        asUser.Should().BeEquivalentTo(new { community.Name, CreatedBy = (string?)null, ModifiedBy = (string?)null });
        asAdmin!.CreatedBy.Should().NotBeNull();
        asAdmin.ModifiedBy.Should().NotBeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddMember_NeitherOrBothOfIdAndEmail_Returns400(bool both)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Ambiguous");
        var (admin, _) = await AdminAsync();
        var joiner = await _factory.CreateAccountAsync("ambiguous", Ct, password: null);
        object body = both ? new { userId = joiner.Id, email = joiner.Email } : new { };

        var response = await admin.PostAsJsonAsync($"/api/communities/{community.Id}/members", body, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Community.MemberRequired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddMember_SameUserInParallel_OneMembershipOthersTold409()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Parallel");
        var (admin, _) = await AdminAsync();
        var joiner = await _factory.CreateAccountAsync("parallel", Ct, password: null);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            admin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { userId = joiner.Id }, Ct)));

        // Fix 3: the unique index would answer 409 too (Conflict.UniqueViolation); every refusal must be the handler's.
        responses.Select(r => r.StatusCode).Should().ContainSingle(s => s == HttpStatusCode.Created);
        foreach (var refused in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Conflict, "Community.AlreadyMember");
        }

        (await _factory.WithDbContextAsync(db => db.CommunityMemberships.CountAsync(m => m.CommunityId == community.Id, Ct))).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityAdmins_SystemAdminAppointsAndRemoves_CommunityAdminMayThenNotRemoveThem()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Admins");
        var (admin, adminAccount) = await AdminAsync();
        var (communityAdmin, _) = await CommunityAdminAsync(community.Id);
        var appointee = await _factory.CreateAccountAsync("appointee", Ct, password: null);

        var appointed = await admin.PutAsJsonAsync($"/api/communities/{community.Id}/members/{appointee.Id}/role", new { role = "admin" }, Ct);
        var removedByCommunityAdmin = await communityAdmin.DeleteAsync($"/api/communities/{community.Id}/members/{appointee.Id}", Ct);
        var demoted = await admin.PutAsJsonAsync($"/api/communities/{community.Id}/members/{appointee.Id}/role", new { role = "Member" }, Ct);

        appointed.StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(removedByCommunityAdmin, HttpStatusCode.Forbidden, "Authorization.Forbidden");
        demoted.StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.MembershipAsync(community.Id, appointee.Id, Ct))!.Role.Should().Be(CommunityRole.Member);
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Where(e => e.Payload.Contains(appointee.Id.ToString(), StringComparison.Ordinal))
            .Select(e => (e.UserId, e.Action))
            .Should().BeEquivalentTo([
                (adminAccount.Id.ToString(), "MemberAdded"),
                (adminAccount.Id.ToString(), "CommunityAdminAppointed"),
                (adminAccount.Id.ToString(), "CommunityAdminRemoved")]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Owner")]
    [InlineData("1")]
    [InlineData("")]
    public async Task SetMemberRole_UnknownRole_Returns400(string role)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Roles");
        var (admin, _) = await AdminAsync();
        var member = await _factory.CreateAccountAsync("roles", Ct, password: null);

        var response = await admin.PutAsJsonAsync($"/api/communities/{community.Id}/members/{member.Id}/role", new { role }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Community.UnknownRole");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EntryPage_Anonymous_ShowsThePublicFieldsAndTheCurrentTermsInAnySpellingOfTheSlug()
    {
        var (admin, _) = await AdminAsync();
        var community = await CreateAsync(admin, new { name = TestCommunities.NewName("Entry"), slug = TestCommunities.NewSlug("entry"), description = "Desc", portalText = "**Portal**", acceptsRegistrations = true });
        await admin.PutAsJsonAsync("/api/terms", new { text = "General v1" }, Ct).ShouldBeAsync(HttpStatusCode.Created);
        await admin.PutAsJsonAsync("/api/terms", new { text = "General v2" }, Ct).ShouldBeAsync(HttpStatusCode.Created);
        await admin.PutAsJsonAsync($"/api/communities/{community.Id}/terms", new { text = "Own v1" }, Ct).ShouldBeAsync(HttpStatusCode.Created);
        var generalVersion = (await admin.GetFromJsonAsync<List<TermsVersionDto>>("/api/terms", Ct))!.First().Version;
        using var anonymous = _factory.CreateBrowser();

        var response = await anonymous.GetAsync($"/api/c/{community.Slug.ToUpperInvariant()}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Ct);
        var page = System.Text.Json.JsonSerializer.Deserialize<EntryPageDto>(body, AdminUserTests.JsonOptions)!;
        page.Should().BeEquivalentTo(new EntryPageDto(
            community.Id,
            community.Name,
            "Desc",
            "**Portal**",
            true,
            new EntryPageTerms(generalVersion, "General v2"),
            new EntryPageTerms(1, "Own v1")));
        body.Should().NotContain("CreatedBy", "the entry page shows nothing about people");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("no-such-community")]
    [InlineData("NO-SUCH-COMMUNITY")]
    [InlineData("-bad-")]
    [InlineData("a b")]
    public async Task EntryPage_NotACommunity_Returns404(string slug)
    {
        using var anonymous = _factory.CreateBrowser();

        var response = await anonymous.GetAsync($"/api/c/{slug}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // Q26: every edit is a new version, old versions are kept, the newest is current.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityTerms_EditedTwice_BothVersionsKeptNewestCurrentAndAudited()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Terms");
        var (communityAdmin, actor) = await CommunityAdminAsync(community.Id);

        var first = await communityAdmin.PutAsJsonAsync($"/api/communities/{community.Id}/terms", new { text = "Version one" }, Ct);
        var second = await communityAdmin.PutAsJsonAsync($"/api/communities/{community.Id}/terms", new { text = "Version two" }, Ct);
        var versions = await communityAdmin.GetFromJsonAsync<List<TermsVersionDto>>($"/api/communities/{community.Id}/terms", Ct);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
        versions!.Select(v => (v.Version, v.Text, v.PublishedBy)).Should().Equal(
            (2, "Version two", actor.Id.ToString()),
            (1, "Version one", actor.Id.ToString()));
        using var anonymous = _factory.CreateBrowser();
        (await anonymous.GetFromJsonAsync<EntryPageDto>($"/api/c/{community.Slug}", Ct))!.CommunityTerms.Should().Be(new EntryPageTerms(2, "Version two"));
        (await _factory.CommunityAuditAsync(community.Id, Ct)).Where(e => e.Action == "TermsVersionCreated")
            .Select(e => e.Payload)
            .Should().HaveCount(2).And.AllSatisfy(p => p.Should().NotContain("Version one").And.NotContain("Version two", "the text is not copied into the audit"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Terms_EmptyText_Returns400AndNoVersion()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "EmptyTerms");
        var (admin, _) = await AdminAsync();

        var response = await admin.PutAsJsonAsync($"/api/communities/{community.Id}/terms", new { text = " " }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Terms.TextRequired");
        (await _factory.WithDbContextAsync(db => db.TermsVersions.CountAsync(t => t.CommunityId == community.Id, Ct))).Should().Be(0);
    }

    // The settings as the page loads them (version token included), saved with another default community.
    private async Task<HttpResponseMessage> PutSettingsAsync(HttpClient admin, Guid? defaultCommunity)
    {
        var current = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", Ct))!;
        return await admin.PutAsJsonAsync("/api/admin/settings", current with { DefaultCommunityId = defaultCommunity }, Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DefaultCommunity_SetChangedAndCleared_StoredAndAuditedWithOldAndNew()
    {
        var (admin, account) = await AdminAsync();
        var first = await _factory.CreateCommunityAsync(Ct, "DefaultOne");
        var second = await _factory.CreateCommunityAsync(Ct, "DefaultTwo");
        var before = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", Ct))!.DefaultCommunityId;

        await PutSettingsAsync(admin, first.Id).ShouldBeAsync(HttpStatusCode.OK);
        await PutSettingsAsync(admin, second.Id).ShouldBeAsync(HttpStatusCode.OK);
        var unknown = await PutSettingsAsync(admin, Guid.CreateVersion7());

        (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", Ct))!.DefaultCommunityId.Should().Be(second.Id);
        await AccountTests.AssertProblemAsync(unknown, HttpStatusCode.NotFound, "Community.NotFound");
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "DefaultCommunityChanged").OrderBy(e => e.Id).ToListAsync(Ct));
        audit.Where(e => e.Payload.Contains(first.Id.ToString(), StringComparison.Ordinal)).Select(e => (e.UserId, e.Payload)).Should().BeEquivalentTo([
            (account.Id.ToString(), $"{{\"Old\":{Json(before)},\"New\":\"{first.Id}\"}}"),
            (account.Id.ToString(), $"{{\"Old\":\"{first.Id}\",\"New\":\"{second.Id}\"}}")]);

        await PutSettingsAsync(admin, null).ShouldBeAsync(HttpStatusCode.OK);
        (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", Ct))!.DefaultCommunityId.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Me_MemberOfTwoCommunities_ShowsIdNameSlugAndRole()
    {
        var (browser, account) = await _factory.SignedInClientAsync("memberships", Ct);
        var member = await _factory.CreateCommunityAsync(Ct, "MeMember");
        var admin = await _factory.CreateCommunityAsync(Ct, "MeAdmin");
        await _factory.AddMembershipAsync(member.Id, account.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(admin.Id, account.Id, CommunityRole.Admin, Ct);

        var me = await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", AdminUserTests.JsonOptions, Ct);

        me!.Memberships.Should().BeEquivalentTo(
            new[]
            {
                new MembershipDto(member.Id, member.Name, member.Slug, CommunityRole.Member),
                new MembershipDto(admin.Id, admin.Name, admin.Slug, CommunityRole.Admin),
            }.OrderBy(m => m.Slug, StringComparer.Ordinal),
            o => o.WithStrictOrdering());
        me.PendingApplications.Should().BeEmpty();
    }

    private static string Json(Guid? id) => id is null ? "null" : $"\"{id}\"";

    private async Task<CommunityDto> CreateAsync(HttpClient admin, object body)
    {
        var response = await admin.PostAsJsonAsync("/api/communities", body, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CommunityDto>(Ct))!;
    }

    private Task<(HttpClient Client, TestAccount Account)> AdminAsync() => _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);

    private async Task<(HttpClient Client, TestAccount Account)> CommunityAdminAsync(Guid communityId)
    {
        var (client, account) = await _factory.SignedInClientAsync("communityadmin", Ct);
        await _factory.AddMembershipAsync(communityId, account.Id, CommunityRole.Admin, Ct);
        return (client, account);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommunityAdminTests(SqliteApiFactory factory) : CommunityAdminTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommunityAdminTests(PostgresApiFactory factory) : CommunityAdminTests(factory), IClassFixture<PostgresApiFactory>;
