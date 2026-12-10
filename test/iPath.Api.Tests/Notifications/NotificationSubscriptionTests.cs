using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Application.Notifications;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Notifications;

// NOTIF1, driven from the rule table in the NOTIF1 report (project archive): S (settings and defaults), F (which event reaches whom), P (the profile's
// default filter), G (the group subscription). The N1a tests (NotificationTests) keep passing untouched: that is the proof of rule S1.
// Each test makes its own accounts and group. Break checks: ignore the filter for a case without a body site (F-site row); match a parent
// code below a child (F-site "parent"); skip the sources (F-sources rows); write one row per source for the owner (F4); answer a left group (F8).
public abstract class NotificationSubscriptionTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, Guid Id);

    // ---- S, F: sources ----

    // F1: a new case. S1 row (defaults): on. The others: only the switch decides.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task NewCase_Source_OnlyASwitchedOnSourceGetsTheEvent(bool? newCase, bool expected)
    {
        var (group, sender, members) = await GroupAsync("src-new", 1);
        var member = members[0];
        if (newCase is { } on)
        {
            await SubscribeAsync(member, group, newCase: on, anyComment: true, myComment: true);
        }

        var caseId = await PublishAsync(sender, group, null);

        (await RowsOfAsync(member, caseId)).Should().HaveCount(expected ? 1 : 0);
    }

    // F2, F3, F4: comments. Owner, a commenter who is a member (never told), a subscriber to any case, a plain member.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 1)]
    public async Task Comment_OwnerSources_MyOrAny_ButOneRowAtMost(bool my, bool any, int expectedRows)
    {
        var (group, owner, members) = await GroupAsync("src-own", 1);
        var commenter = members[0];
        await SubscribeAsync(owner, group, newCase: true, anyComment: any, myComment: my);
        var caseId = await PublishAsync(owner, group, "C34.1");

        await CommentAsync(commenter, caseId);

        (await RowsOfAsync(owner, caseId, NotificationKind.CaseComment)).Should().HaveCount(expectedRows);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_AnyCaseSubscriber_GetsItNextToTheOwner_NotTheAuthorNorAPlainMember()
    {
        var (group, owner, members) = await GroupAsync("src-any", 3);
        var (subscriber, author, plain) = (members[0], members[1], members[2]);
        await SubscribeAsync(subscriber, group, newCase: false, anyComment: true, myComment: false);
        await SubscribeAsync(author, group, newCase: false, anyComment: true, myComment: false);
        var caseId = await PublishAsync(owner, group, null);

        await CommentAsync(author, caseId);

        (await RowsOfAsync(owner, caseId, NotificationKind.CaseComment)).Should().ContainSingle();
        (await RowsOfAsync(subscriber, caseId, NotificationKind.CaseComment)).Should().ContainSingle();
        (await RowsOfAsync(author, caseId, NotificationKind.CaseComment)).Should().BeEmpty("never the actor, even with the source on");
        (await RowsOfAsync(plain, caseId, NotificationKind.CaseComment)).Should().BeEmpty("the default sources do not include comments on any case");
        var row = (await RowsOfAsync(subscriber, caseId)).Single();
        row.Should().BeEquivalentTo(new { Kind = NotificationKind.CaseComment, Subject = Notification.CaseCommentSubject, ActorId = author.Id, CaseId = caseId });
    }

    // The bell reads right for a comment on somebody else's case: the commenter and the case title, the unread count, and nothing but ids in the row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_ToASubscriberWhoIsNotTheOwner_ListsTheCommenterAndTheTitle_AndCountsAsACaseEvent()
    {
        var (group, owner, members) = await GroupAsync("src-bell", 2);
        await SubscribeAsync(members[0], group, newCase: false, anyComment: true, myComment: false);
        var caseId = await PublishAsync(owner, group, null, title: "Shared title");

        await CommentAsync(members[1], caseId);

        var item = (await ListAsync(members[0])).Single(n => n.Kind == NotificationKind.CaseComment);
        item.Should().BeEquivalentTo(new { CaseId = caseId, CaseTitle = "Shared title", GroupId = group, Read = false, Text = (string?)null });
        item.Actor!.UserId.Should().Be(members[1].Id);
        (await members[0].Client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count", JsonOptions, Ct)).Should().Be(new UnreadCountDto(1, 0, 1));
    }

    // ---- F: the filter ----

    // S3: equal, below, outside, a parent of the filter, no body site, a code that is not one. The default filter is C34 (lung).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("C34", true)]
    [InlineData("C34.1", true)]
    [InlineData("c34.3", true)]
    [InlineData("C18.0", false)]
    [InlineData("C18", false)]
    [InlineData(null, false)]
    public async Task NewCase_Filter_EqualOrBelowPasses_OutsideAndNoBodySiteDoNot(string? site, bool expected)
    {
        var (group, sender, members) = await GroupAsync("flt-site", 1);
        await SetDefaultFilterAsync(members[0], "C34");

        var caseId = await PublishAsync(sender, group, site);

        (await RowsOfAsync(members[0], caseId)).Should().HaveCount(expected ? 1 : 0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_FilterOnASubsite_DoesNotTakeItsParent()
    {
        var (group, sender, members) = await GroupAsync("flt-parent", 1);
        await SetDefaultFilterAsync(members[0], "C34.1");

        var below = await PublishAsync(sender, group, "C34.1");
        var parent = await PublishAsync(sender, group, "C34");

        (await RowsOfAsync(members[0], below)).Should().ContainSingle();
        (await RowsOfAsync(members[0], parent)).Should().BeEmpty("a filter on C34.1 is narrower than the case's C34");
    }

    // S2: the default list or an own list per group; an empty default is no filter; an empty own list is no filter.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_OwnFilterReplacesTheDefault_EmptyDefaultAndEmptyOwnAreNoFilter()
    {
        var (group, sender, members) = await GroupAsync("flt-own", 4);
        var (usesDefault, ownColon, ownEmpty, noFilter) = (members[0], members[1], members[2], members[3]);
        await SetDefaultFilterAsync(usesDefault, "C34");
        await SetDefaultFilterAsync(ownColon, "C34");
        await SetDefaultFilterAsync(ownEmpty, "C34");
        await SubscribeAsync(ownColon, group, newCase: true, anyComment: false, myComment: true, useProfileFilter: false, codes: ["C18"]);
        await SubscribeAsync(ownEmpty, group, newCase: true, anyComment: false, myComment: true, useProfileFilter: false, codes: []);

        var colon = await PublishAsync(sender, group, "C18.2");
        var lung = await PublishAsync(sender, group, "C34.9");
        var none = await PublishAsync(sender, group, null);

        Owners(await RowsOfAsync(colon)).Should().BeEquivalentTo([ownColon.Id, ownEmpty.Id, noFilter.Id]);
        Owners(await RowsOfAsync(lung)).Should().BeEquivalentTo([usesDefault.Id, ownEmpty.Id, noFilter.Id]);
        Owners(await RowsOfAsync(none)).Should().BeEquivalentTo([ownEmpty.Id, noFilter.Id], "a case without a body site is not announced while a filter is set");
        _ = usesDefault;
    }

    // F3: the filter also narrows comments on any case; the owner's own source is not filtered (deviation 1).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_Filter_NarrowsAnyCaseButNotTheOwnersOwnCase()
    {
        var (group, owner, members) = await GroupAsync("flt-comment", 2);
        var (watcher, author) = (members[0], members[1]);
        await SetDefaultFilterAsync(watcher, "C34");
        await SubscribeAsync(watcher, group, newCase: false, anyComment: true, myComment: false);
        await SetDefaultFilterAsync(owner, "C18");
        var lung = await PublishAsync(owner, group, "C34.2");
        var colon = await PublishAsync(owner, group, "C18.1");

        await CommentAsync(author, lung);
        await CommentAsync(author, colon);

        (await RowsOfAsync(watcher, lung, NotificationKind.CaseComment)).Should().ContainSingle();
        (await RowsOfAsync(watcher, colon, NotificationKind.CaseComment)).Should().BeEmpty();
        (await RowsOfAsync(owner, lung, NotificationKind.CaseComment)).Should().ContainSingle("a comment on the owner's own case is told whatever the filter says");
    }

    // F5: a body site set or changed after publication raises nothing new and withdraws nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BodySite_ChangedAfterPublication_SendsNothingNew_AndTakesNothingBack()
    {
        var (group, sender, members) = await GroupAsync("flt-late", 1);
        await SetDefaultFilterAsync(members[0], "C34");
        var withoutSite = await PublishAsync(sender, group, null);
        var lung = await PublishAsync(sender, group, "C34.1");

        await SetBodySiteAsync(sender, withoutSite, "C34.1");
        await SetBodySiteAsync(sender, lung, "C18.1");

        (await RowsOfAsync(members[0], withoutSite)).Should().BeEmpty();
        (await RowsOfAsync(members[0], lung)).Should().ContainSingle();
    }

    // ---- F: the rules of N1a still win ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EveryoneWantsEverything_BannedLockedAndTheActorStillGetNothing()
    {
        var (group, bystander, members) = await GroupAsync("win", 4);
        var (sender, banned, locked, plain) = (members[0], members[1], members[2], members[3]);
        foreach (var person in new[] { sender, banned, locked, plain })
        {
            await SubscribeAsync(person, group, newCase: true, anyComment: true, myComment: true);
        }

        await _factory.BanGroupMemberAsync(group, banned.Id, "Test ban", Ct);
        await _factory.MakeUnableToActAsync(locked.Id, UnableToAct.Locked);

        var caseId = await PublishAsync(sender, group, "C34");
        await CommentAsync(plain, caseId);

        var rows = await RowsOfAsync(caseId);
        Owners(rows.Where(n => n.Kind == NotificationKind.CaseNew)).Should().BeEquivalentTo([plain.Id, bystander.Id], "not the publisher, the banned or the locked");
        Owners(rows.Where(n => n.Kind == NotificationKind.CaseComment)).Should().BeEquivalentTo([sender.Id], "the publisher hears the comment; not the commenter, the banned or the locked");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_BlindCase_NotifiesNobody_NotEvenASubscriberToAnyCase()
    {
        var (group, owner, members) = await GroupAsync("win-blind", 2);
        await SubscribeAsync(members[0], group, newCase: false, anyComment: true, myComment: false);
        var caseId = await PublishAsync(owner, group, null);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);

        await CommentAsync(members[1], caseId);

        (await RowsOfAsync(caseId)).Should().OnlyContain(n => n.Kind == NotificationKind.CaseNew, "the new case was announced, the comment of a blind case is told to nobody");
    }

    // ---- F8: a person who left the group ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LeftTheGroup_RowIsIgnored_NoEvent_NotListed_PutIs404_AndComingBackBringsTheSettingsBack()
    {
        var (group, sender, members) = await GroupAsync("left", 1);
        var member = members[0];
        await SubscribeAsync(member, group, newCase: false, anyComment: false, myComment: true, summary: true);

        await _factory.SaveAsync(db => db.GroupMembers.Remove(db.GroupMembers.Single(m => m.GroupId == group && m.UserId == member.Id)), Ct);
        var whileAway = await PublishAsync(sender, group, null);

        (await RowsOfAsync(member, whileAway)).Should().BeEmpty();
        (await SubscriptionsAsync(member)).Should().NotContain(s => s.GroupId == group);
        (await member.Client.PutAsJsonAsync($"/api/groups/{group}/subscription", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RowCountAsync(member.Id, group)).Should().Be(1, "the row stays and is ignored when read");

        await _factory.AddGroupMemberAsync(group, member.Id, Ct);
        var back = (await SubscriptionsAsync(member)).Single(s => s.GroupId == group);
        back.Should().BeEquivalentTo(new { IsDefault = false, DailySummary = true, Sources = new NotificationSourcesDto(false, false, true, CommentOnAnyCaseMail: false, CommentOnMyCaseMail: false) });
        var again = await PublishAsync(sender, group, null);
        (await RowsOfAsync(member, again)).Should().BeEmpty("New case is still off");
    }

    // F9: a deleted group takes the rows along.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeletedUserAndDeletedGroup_TakeTheirSubscriptionRowsAlong()
    {
        var (group, _, members) = await GroupAsync("cascade", 2);
        await SubscribeAsync(members[0], group, newCase: false, anyComment: false, myComment: false);
        await SubscribeAsync(members[1], group, newCase: false, anyComment: false, myComment: false);

        await _factory.SaveAsync(db => db.Remove(db.Users.Single(u => u.Id == members[0].Id)), Ct);
        (await RowCountAsync(members[0].Id, group)).Should().Be(0);
        (await RowCountAsync(members[1].Id, group)).Should().Be(1);

        await _factory.SaveAsync(db => db.Remove(db.Groups.Single(g => g.Id == group)), Ct);
        (await RowCountAsync(members[1].Id, group)).Should().Be(0);
    }

    // ---- G: the group subscription calls ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Subscriptions_List_OneItemPerEffectiveMemberGroup_WithDefaults()
    {
        var (group, _, members) = await GroupAsync("list", 1);
        var (otherGroup, _, _) = await GroupAsync("list-other", 0);
        await SetDefaultFilterAsync(members[0], "C34");

        var items = await SubscriptionsAsync(members[0]);

        items.Should().ContainSingle(s => s.GroupId == group).Which.Should().BeEquivalentTo(new
        {
            IsDefault = true,
            Sources = new NotificationSourcesDto(true, false, true, CommentOnAnyCaseMail: false, CommentOnMyCaseMail: false),
            UseProfileFilter = true,
            FilterCodes = Array.Empty<string>(),
            EffectiveFilterCodes = new[] { "C34" },
            DailySummary = false,
        });
        items.Should().NotContain(s => s.GroupId == otherGroup);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_StoresTheValues_ReturnsThemCleaned_AndValuesEqualToTheDefaultsStoreNoRow()
    {
        var (group, _, members) = await GroupAsync("put", 1);
        var member = members[0];

        var saved = await PutAsync(member, group, new { sources = new { newCase = true, commentOnAnyCase = true, commentOnMyCase = false }, useProfileFilter = false, filterCodes = new[] { "c34.1", " C34.1 ", "", "C18" }, dailySummary = true });

        saved.Should().BeEquivalentTo(new
        {
            GroupId = group,
            Sources = new NotificationSourcesDto(true, true, false, CommentOnAnyCaseMail: false, CommentOnMyCaseMail: false),
            UseProfileFilter = false,
            FilterCodes = new[] { "C34.1", "C18" },
            EffectiveFilterCodes = new[] { "C34.1", "C18" },
            DailySummary = true,
            IsDefault = false,
        });
        (await SubscriptionsAsync(member)).Single(s => s.GroupId == group).Should().BeEquivalentTo(saved);
        (await RowCountAsync(member.Id, group)).Should().Be(1);

        var back = await PutAsync(member, group, new { sources = new { newCase = true, commentOnAnyCase = false, commentOnMyCase = true }, useProfileFilter = true, filterCodes = Array.Empty<string>(), dailySummary = false });
        back.IsDefault.Should().BeTrue();
        (await RowCountAsync(member.Id, group)).Should().Be(0, "the defaults need no row");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_ResetsToTheDefaults_AndIsQuietWhenThereIsNoRow()
    {
        var (group, _, members) = await GroupAsync("delete", 1);
        await SubscribeAsync(members[0], group, newCase: false, anyComment: true, myComment: true);

        (await members[0].Client.DeleteAsync($"/api/groups/{group}/subscription", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await members[0].Client.DeleteAsync($"/api/groups/{group}/subscription", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await SubscriptionsAsync(members[0])).Single(s => s.GroupId == group).IsDefault.Should().BeTrue();
        (await RowCountAsync(members[0].Id, group)).Should().Be(0);
    }

    // S4: the codes are checked like a case's body site; at most 50; nothing is stored on a 400.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("group", "Notification.FilterInvalid")]
    [InlineData("group-many", "Notification.TooManyCodes")]
    [InlineData("profile", "Notification.FilterInvalid")]
    [InlineData("profile-many", "Notification.TooManyCodes")]
    public async Task Put_BadFilter_400WithItsCode_AndNothingStored(string target, string code)
    {
        var (group, _, members) = await GroupAsync("bad-" + target, 1);
        var many = Enumerable.Range(0, 51).Select(i => $"C{i + 10:00}").ToArray();
        var codes = target.EndsWith("many", StringComparison.Ordinal) ? many : ["C34", "X99"];

        var response = target.StartsWith("group", StringComparison.Ordinal)
            ? await members[0].Client.PutAsJsonAsync($"/api/groups/{group}/subscription", new { useProfileFilter = false, filterCodes = codes, dailySummary = true }, Ct)
            : await members[0].Client.PutAsJsonAsync("/api/users/me/notification-settings", new { bodySiteCodes = codes }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain(code);
        (await RowCountAsync(members[0].Id, group)).Should().Be(0);
        (await GetSettingsAsync(members[0])).BodySiteCodes.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_FiftyCodes_AreAccepted()
    {
        var (_, _, members) = await GroupAsync("fifty", 1);
        var fifty = Enumerable.Range(0, 50).Select(i => $"C{i + 10:00}").ToArray();

        var saved = await PutSettingsAsync(members[0], fifty);

        saved.BodySiteCodes.Should().Equal(fifty);
    }

    // G4: 401 anonymous, 403 when the caller cannot act (before any lookup), 404 for a group that is not the caller's (the same body as an unknown id),
    // and a call only ever reaches the caller's own row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Access_AnonymousIs401_CannotActIs403_NotMyGroupIs404LikeUnknown_AndOnlyMyRowChanges()
    {
        var (group, _, members) = await GroupAsync("access", 2);
        var (me, other) = (members[0], members[1]);
        var (stranger, _) = await _factory.SignedInClientAsync("access-stranger", Ct);
        var (admin, _) = await _factory.SignedInClientAsync("access-admin", Ct, Roles.Admin);
        var (locked, lockedAccount) = await _factory.SignedInClientAsync("access-locked", Ct);
        await _factory.MakeUnableToActAsync(lockedAccount.Id, UnableToAct.Locked);
        var anonymous = _factory.CreateClient();
        var unknown = Guid.CreateVersion7();
        var routes = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Get, "/api/users/me/notification-settings"),
            (HttpMethod.Put, "/api/users/me/notification-settings"),
            (HttpMethod.Get, "/api/users/me/group-subscriptions"),
            (HttpMethod.Put, $"/api/groups/{group}/subscription"),
            (HttpMethod.Delete, $"/api/groups/{group}/subscription"),
        };

        foreach (var (method, path) in routes)
        {
            (await anonymous.SendAsync(Request(method, path), Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, path);
            (await locked.SendAsync(Request(method, path), Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
        }

        foreach (var (method, path) in routes.Where(r => r.Path.Contains("/groups/", StringComparison.Ordinal)))
        {
            var theirs = await stranger.SendAsync(Request(method, path), Ct);
            var missing = await stranger.SendAsync(Request(method, path.Replace(group.ToString(), unknown.ToString(), StringComparison.Ordinal)), Ct);
            theirs.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await Problem(theirs)).Should().Be(await Problem(missing));
            (await admin.SendAsync(Request(method, path), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a system admin who is no member has no subscription either");
        }

        await SubscribeAsync(me, group, newCase: false, anyComment: false, myComment: false);
        (await SubscriptionsAsync(other)).Single(s => s.GroupId == group).IsDefault.Should().BeTrue("my call never reaches another person's settings");
        (await RowCountAsync(other.Id, group)).Should().Be(0);
    }

    // P: the profile's default filter, in the profile's JSON; a profile edit keeps it; the version token moves with it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ProfileFilter_RoundTrip_CleansTheCodes_AndAProfileEditKeepsIt()
    {
        var (_, _, members) = await GroupAsync("prof", 1);
        var client = members[0].Client;
        (await GetSettingsAsync(members[0])).BodySiteCodes.Should().BeEmpty();

        var saved = await PutSettingsAsync(members[0], ["c34", "C34", "C50.9", ""]);

        saved.BodySiteCodes.Should().Equal("C34", "C50.9");
        var profile = (await client.GetFromJsonAsync<JsonObject>("/api/account/profile", JsonOptions, Ct))!;
        profile["version"]!.GetValue<string>().Should().Be(saved.ProfileVersion, "the answer carries the profile's new version token");
        profile["version"] = saved.ProfileVersion;
        profile["title"] = "Pathologist";
        (await client.PutAsJsonAsync("/api/account/profile", profile, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetSettingsAsync(members[0])).BodySiteCodes.Should().Equal("C34", "C50.9");

        (await PutSettingsAsync(members[0], [])).BodySiteCodes.Should().BeEmpty();
        (await GetSettingsAsync(members[0])).BodySiteCodes.Should().BeEmpty();
    }

    // ---- helpers ----

    private static List<Guid> Owners(IEnumerable<Notification> rows) => rows.Select(n => n.OwnerId).ToList();

    private static HttpRequestMessage Request(HttpMethod method, string path) =>
        new(method, path) { Content = method == HttpMethod.Get || method == HttpMethod.Delete ? null : JsonContent.Create(new { }) };

    // A community with an Own group, a sender (a member who is not counted among the others) and n members.
    private async Task<(Guid Group, Person Sender, Person[] Members)> GroupAsync(string prefix, int members)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "NOTIF1");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var sender = await SignedAsync(prefix + "-s");
        await _factory.AddGroupMemberAsync(group.Id, sender.Id, Ct);
        var list = new List<Person>();
        for (var i = 0; i < members; i++)
        {
            var person = await SignedAsync($"{prefix}-{i}");
            await _factory.AddGroupMemberAsync(group.Id, person.Id, Ct);
            list.Add(person);
        }

        return (group.Id, sender, [.. list]);
    }

    private async Task<Person> SignedAsync(string prefix)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct);
        return new Person(client, account.Id);
    }

    private async Task<Guid> PublishAsync(Person person, Guid group, string? site, string? title = null)
    {
        var created = await person.Client.PostAsJsonAsync($"/api/groups/{group}/cases", new { title = title ?? "New case", bodySiteCode = site }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(JsonOptions, Ct))!;
        var id = body["id"]!.GetValue<Guid>();
        var publish = await person.Client.PostAsJsonAsync($"/api/cases/{id}/publish", new { version = body["version"]!.GetValue<int>() }, Ct);
        publish.StatusCode.Should().Be(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync(Ct));
        return id;
    }

    private static async Task SetBodySiteAsync(Person person, Guid caseId, string? code)
    {
        var current = (await person.Client.GetFromJsonAsync<JsonObject>($"/api/cases/{caseId}", JsonOptions, Ct))!;
        var response = await person.Client.PutAsJsonAsync($"/api/cases/{caseId}/body-site", new { version = current["version"]!.GetValue<int>(), code }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    // CGRACE1: the others are told when the grace time is over, so the helper lets it pass and runs the publication job.
    private async Task CommentAsync(Person person, Guid caseId)
    {
        (await person.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A comment" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct);
    }

    private Task SubscribeAsync(Person person, Guid group, bool newCase, bool anyComment, bool myComment, bool useProfileFilter = true, string[]? codes = null, bool summary = false) =>
        PutAsync(person, group, new
        {
            sources = new { newCase, commentOnAnyCase = anyComment, commentOnMyCase = myComment },
            useProfileFilter,
            filterCodes = codes ?? [],
            dailySummary = summary,
        });

    private static async Task<GroupSubscriptionDto> PutAsync(Person person, Guid group, object body)
    {
        var response = await person.Client.PutAsJsonAsync($"/api/groups/{group}/subscription", body, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<GroupSubscriptionDto>(JsonOptions, Ct))!;
    }

    private static async Task<IReadOnlyList<GroupSubscriptionDto>> SubscriptionsAsync(Person person) =>
        (await person.Client.GetFromJsonAsync<IReadOnlyList<GroupSubscriptionDto>>("/api/users/me/group-subscriptions", JsonOptions, Ct))!;

    private static async Task<NotificationSettingsDto> GetSettingsAsync(Person person) =>
        (await person.Client.GetFromJsonAsync<NotificationSettingsDto>("/api/users/me/notification-settings", JsonOptions, Ct))!;

    private static async Task<NotificationSettingsDto> PutSettingsAsync(Person person, string[] codes)
    {
        var response = await person.Client.PutAsJsonAsync("/api/users/me/notification-settings", new { bodySiteCodes = codes }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<NotificationSettingsDto>(JsonOptions, Ct))!;
    }

    private static Task SetDefaultFilterAsync(Person person, params string[] codes) => PutSettingsAsync(person, codes);

    private Task<List<Notification>> RowsOfAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.CaseId == caseId).ToListAsync(Ct));

    private async Task<List<Notification>> RowsOfAsync(Person person, Guid caseId, NotificationKind? kind = null) =>
        (await RowsOfAsync(caseId)).Where(n => n.OwnerId == person.Id && (kind is null || n.Kind == kind)).ToList();

    private static async Task<IReadOnlyList<NotificationDto>> ListAsync(Person person) =>
        (await person.Client.GetFromJsonAsync<NotificationPageDto>("/api/notifications", JsonOptions, Ct))!.Items;

    private Task<int> RowCountAsync(Guid userId, Guid group) =>
        _factory.WithDbContextAsync(db => db.GroupSubscriptions.AsNoTracking().CountAsync(s => s.UserId == userId && s.GroupId == group, Ct));

    private static async Task<string> Problem(HttpResponseMessage response)
    {
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        problem.Remove("traceId");
        problem.Remove("instance");
        return problem.ToJsonString();
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteNotificationSubscriptionTests(SqliteApiFactory factory) : NotificationSubscriptionTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresNotificationSubscriptionTests(PostgresApiFactory factory) : NotificationSubscriptionTests(factory), IClassFixture<PostgresApiFactory>;

// F7: the reads that decide who gets an event (the group's subscription rows, the default filters in the profiles) happen once per event,
// whatever the number of recipients. Counted on the SQL text, on a host of its own, so no other class's traffic is in the number.
public sealed class NotificationQueryCountTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Publish_AndComment_ReadTheSettingsOnce_WhateverTheNumberOfRecipients()
    {
        var counter = new SettingsReadCounter();
        await using var factory = new SqliteApiFactory { ExtraServices = services => services.AddSingleton<IInterceptor>(counter) };
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();
        _ = factory.Services;

        var small = await RunAsync(factory, counter, 2);
        var large = await RunAsync(factory, counter, 14);

        small.Publish.Should().BeGreaterThan(0);
        large.Publish.Should().Be(small.Publish, "no read per recipient on a publish");
        small.Comment.Should().BeGreaterThan(0);
        large.Comment.Should().Be(small.Comment, "no read per recipient on a comment");
    }

    private static async Task<(int Publish, int Comment)> RunAsync(ApiFactory factory, SettingsReadCounter counter, int members)
    {
        var community = await factory.CreateCommunityAsync(Ct, "NOTIF1 count");
        var group = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (sender, senderAccount) = await factory.SignedInClientAsync($"count-s{members}", Ct);
        await factory.AddGroupMemberAsync(group.Id, senderAccount.Id, Ct);
        for (var i = 0; i < members; i++)
        {
            var (client, account) = await factory.SignedInClientAsync($"count-{members}-{i}", Ct);
            await factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
            if (i % 2 == 0)
            {
                (await client.PutAsJsonAsync($"/api/groups/{group.Id}/subscription", new { sources = new { newCase = true, commentOnAnyCase = true, commentOnMyCase = true }, useProfileFilter = false, filterCodes = new[] { "C34" } }, Ct)).EnsureSuccessStatusCode();
            }
            else
            {
                (await client.PutAsJsonAsync("/api/users/me/notification-settings", new { bodySiteCodes = new[] { "C18" } }, Ct)).EnsureSuccessStatusCode();
            }
        }

        var created = await sender.PostAsJsonAsync($"/api/groups/{group.Id}/cases", new { title = "Counted", bodySiteCode = "C34.1" }, Ct);
        var body = (await created.Content.ReadFromJsonAsync<JsonObject>(D1Scene.JsonOptions, Ct))!;
        var caseId = body["id"]!.GetValue<Guid>();
        var before = counter.Count;
        (await sender.PostAsJsonAsync($"/api/cases/{caseId}/publish", new { version = body["version"]!.GetValue<int>() }, Ct)).EnsureSuccessStatusCode();
        var publish = counter.Count - before;

        var (commenter, commenterAccount) = await factory.SignedInClientAsync($"count-c{members}", Ct);
        await factory.AddGroupMemberAsync(group.Id, commenterAccount.Id, Ct);
        before = counter.Count;
        (await commenter.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A comment" }, Ct)).EnsureSuccessStatusCode();
        await factory.PublishCommentsAsync(Ct); // CGRACE1: the notification is made by the publication job, so it is part of what is counted
        return (publish, counter.Count - before);
    }

    private sealed class SettingsReadCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Note(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Note(command);
            return ValueTask.FromResult(result);
        }

        private void Note(DbCommand command)
        {
            if (command.CommandText.Contains("GroupSubscriptions", StringComparison.OrdinalIgnoreCase) || command.CommandText.Contains("group_subscriptions", StringComparison.Ordinal)
                || command.CommandText.Contains("UserProfiles", StringComparison.OrdinalIgnoreCase) || command.CommandText.Contains("user_profiles", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
            }
        }
    }
}
