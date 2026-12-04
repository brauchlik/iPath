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
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Notifications;

// N1a, driven from the rule table in the N1a report (project archive): N (reading only one's own notifications), E (the two case
// events), M (who may message whom), P (the preference). Each test makes its own accounts, so the counts are its own.
public abstract class NotificationTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- N: reading, marking and deleting one's own notifications ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_OnlyTheCallersOwn_NewestFirstWithTiesById()
    {
        var (mine, me) = await SignedInAsync("n-list");
        var (_, other) = await SignedInAsync("n-other");
        var now = _factory.Time.GetUtcNow();
        var a = await AddMessageAsync(me, other, "first", now);
        var b = await AddMessageAsync(me, other, "second", now);
        var c = await AddMessageAsync(me, other, "third", now.AddMinutes(1));
        await AddMessageAsync(other, me, "not mine", now.AddMinutes(2));

        var list = await ListAsync(mine);

        list.Select(n => n.Id).Should().Equal(c, new[] { a, b }.Max(), new[] { a, b }.Min());
        list.Select(n => n.Text).Should().NotContain("not mine");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(NotificationFilter.All, 3)]
    [InlineData(NotificationFilter.Messages, 1)]
    [InlineData(NotificationFilter.Cases, 2)]
    public async Task List_Filter_ShowsThatKindOnly(NotificationFilter filter, int expected)
    {
        var (mine, me) = await SignedInAsync("n-filter");
        var (_, other) = await SignedInAsync("n-filter-o");
        var caseId = await PublishedCaseAsync(other);
        await AddMessageAsync(me, other, "hello", _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.Notifications.Add(Notification.CaseComment(Guid.CreateVersion7(), me, other, caseId, _factory.Time.GetUtcNow())), Ct);
        await _factory.SaveAsync(db => db.Notifications.Add(Notification.CaseNew(Guid.CreateVersion7(), me, other, caseId, _factory.Time.GetUtcNow())), Ct);

        var list = await ListAsync(mine, filter);

        list.Should().HaveCount(expected);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Count_MarkRead_MarkAll_TouchOnlyTheCallersRows()
    {
        var (mine, me) = await SignedInAsync("n-mark");
        var (theirs, other) = await SignedInAsync("n-mark-o");
        var now = _factory.Time.GetUtcNow();
        var first = await AddMessageAsync(me, other, "one", now);
        await AddMessageAsync(me, other, "two", now);
        await AddMessageAsync(other, me, "theirs", now);
        (await CountAsync(mine)).Should().Be(new UnreadCountDto(2, 2, 0));

        (await mine.PostAsync($"/api/notifications/{first}/read", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await CountAsync(mine)).Total.Should().Be(1);
        (await ListAsync(mine)).Single(n => n.Id == first).Read.Should().BeTrue();

        (await mine.PostAsync("/api/notifications/read-all", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await CountAsync(mine)).Total.Should().Be(0);
        (await CountAsync(theirs)).Total.Should().Be(1, "mark all never reaches another owner's rows");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MarkAll_WithAFilter_LeavesTheOtherKind()
    {
        var (mine, me) = await SignedInAsync("n-markf");
        var (_, other) = await SignedInAsync("n-markf-o");
        var caseId = await PublishedCaseAsync(other);
        await AddMessageAsync(me, other, "msg", _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.Notifications.Add(Notification.CaseNew(Guid.CreateVersion7(), me, other, caseId, _factory.Time.GetUtcNow())), Ct);

        (await mine.PostAsync("/api/notifications/read-all?filter=Messages", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await CountAsync(mine)).Should().Be(new UnreadCountDto(1, 0, 1));
    }

    // IDOR: every caller, the system admin included, gets the same 404 for another owner's row as for an unknown id, and nothing changes;
    // for a case event too, so a delete never answers 409 Notification.NotAMessage before the owner check (fix round 1, S1).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("POST", "read", false, NotificationKind.Message)]
    [InlineData("DELETE", "", false, NotificationKind.Message)]
    [InlineData("POST", "read", true, NotificationKind.Message)]
    [InlineData("DELETE", "", true, NotificationKind.Message)]
    [InlineData("POST", "read", false, NotificationKind.CaseNew)]
    [InlineData("DELETE", "", false, NotificationKind.CaseNew)]
    [InlineData("DELETE", "", true, NotificationKind.CaseNew)]
    public async Task AnotherOwnersNotification_404LikeAnUnknownId_AndUnchanged(string method, string suffix, bool asSystemAdmin, NotificationKind kind)
    {
        var (_, owner) = await SignedInAsync("n-idor-owner");
        var (caller, callerId) = await SignedInAsync("n-idor-caller", asSystemAdmin ? [Roles.Admin] : []);
        Guid row;
        if (kind == NotificationKind.Message)
        {
            row = await AddMessageAsync(owner, callerId, "private", _factory.Time.GetUtcNow());
        }
        else
        {
            var caseEvent = Notification.CaseNew(Guid.CreateVersion7(), owner, callerId, await PublishedCaseAsync(callerId), _factory.Time.GetUtcNow());
            await _factory.SaveAsync(db => db.Notifications.Add(caseEvent), Ct);
            row = caseEvent.Id;
        }

        var path = suffix.Length == 0 ? $"/api/notifications/{row}" : $"/api/notifications/{row}/{suffix}";
        var unknownPath = path.Replace(row.ToString(), Guid.CreateVersion7().ToString(), StringComparison.Ordinal);

        var theirs = await caller.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Ct);
        var unknown = await caller.SendAsync(new HttpRequestMessage(new HttpMethod(method), unknownPath), Ct);

        theirs.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ProblemAsync(theirs)).Should().Be(await ProblemAsync(unknown));
        var stored = await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().SingleOrDefaultAsync(n => n.Id == row, Ct));
        stored.Should().NotBeNull();
        stored!.ReadOn.Should().BeNull();
        (await ListAsync(caller)).Should().NotContain(n => n.Id == row);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("GET", "/api/notifications")]
    [InlineData("GET", "/api/notifications/unread-count")]
    [InlineData("POST", "/api/notifications/read-all")]
    [InlineData("POST", "/api/notifications/{id}/read")]
    [InlineData("DELETE", "/api/notifications/{id}")]
    public async Task Endpoints_AnonymousIs401_CannotActIs403BeforeTheLookup(string method, string route)
    {
        var (client, me) = await SignedInAsync("n-state");
        var row = await AddMessageAsync(me, me, "own", _factory.Time.GetUtcNow());
        var url = route.Replace("{id}", row.ToString(), StringComparison.Ordinal);
        using var anonymous = _factory.CreateBrowser();

        (await anonymous.SendAsync(new HttpRequestMessage(new HttpMethod(method), url), Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await _factory.MakeUnableToActAsync(me, UnableToAct.Banned);
        (await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), url), Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var stored = await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().SingleOrDefaultAsync(n => n.Id == row, Ct));
        stored.Should().NotBeNull();
        stored!.ReadOn.Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    public async Task List_CallerLockedOrDisabled_403(UnableToAct state)
    {
        var (client, me) = await SignedInAsync("n-locked");
        await _factory.MakeUnableToActAsync(me, state);

        (await client.GetAsync("/api/notifications", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_OwnMessage_IsAHardDelete_ACaseEventIs409()
    {
        var (mine, me) = await SignedInAsync("n-del");
        var (_, other) = await SignedInAsync("n-del-o");
        var caseId = await PublishedCaseAsync(other);
        var message = await AddMessageAsync(me, other, "bye", _factory.Time.GetUtcNow());
        var caseEvent = Notification.CaseNew(Guid.CreateVersion7(), me, other, caseId, _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.Notifications.Add(caseEvent), Ct);

        (await mine.DeleteAsync($"/api/notifications/{message}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var refused = await mine.DeleteAsync($"/api/notifications/{caseEvent.Id}", Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Notification.NotAMessage");
        var ids = await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.OwnerId == me).Select(n => n.Id).ToListAsync(Ct));
        ids.Should().Equal(caseEvent.Id);
    }

    // ---- E1: a new comment on a case I sent ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_ByAMember_NotifiesTheOwnerOnly_WithIdsAndNoText()
    {
        var world = await WorldAsync();
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group, title: "Secret title marker");

        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "Comment text marker" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        var rows = await RowsAboutAsync(caseId);
        rows.Should().ContainSingle();
        rows[0].Should().BeEquivalentTo(new { OwnerId = world.Owner.Id, Kind = NotificationKind.CaseComment, Subject = Notification.CaseCommentSubject, ActorId = world.Member.Id, CaseId = caseId });
        var raw = await world.Owner.Client.GetStringAsync("/api/notifications", Ct);
        raw.Should().NotContain("Comment text marker");
        var item = (await ListAsync(world.Owner.Client)).Single();
        item.Should().BeEquivalentTo(new { Kind = NotificationKind.CaseComment, Text = (string?)null, CaseId = caseId, CaseTitle = "Secret title marker", GroupId = world.Group, Read = false });
        item.Actor!.UserId.Should().Be(world.Member.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_OnADocumentOfTheCase_NotifiesTheOwnerToo()
    {
        var world = await WorldAsync();
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group);
        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", null, Ct);

        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "On the image", documentId = image.Id }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        (await RowsAboutAsync(caseId)).Should().ContainSingle(n => n.OwnerId == world.Owner.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_ByTheOwnerThemself_NotifiesNobody()
    {
        var world = await WorldAsync();
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group);

        (await world.Owner.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "Mine" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        (await RowsAboutAsync(caseId)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Disabled)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Unconfirmed)]
    [InlineData(UnableToAct.AwaitingTakeover)]
    public async Task Comment_OwnerCannotAct_NotifiesNobody(UnableToAct state)
    {
        var world = await WorldAsync();
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group);
        await _factory.MakeUnableToActAsync(world.Owner.Id, state);

        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "Hello" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        (await RowsAboutAsync(caseId)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("community ban")]
    [InlineData("group ban")]
    [InlineData("left the community")]
    public async Task Comment_OwnerNoLongerSeesTheCase_NotifiesNobody(string how)
    {
        var world = await WorldAsync();
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group);
        switch (how)
        {
            case "community ban":
                await _factory.SaveAsync(db => db.CommunityMemberships.Single(m => m.CommunityId == world.Community && m.UserId == world.Owner.Id).ChangeRole(CommunityRole.Banned, "Test ban", _factory.Time.GetUtcNow()), Ct);
                break;
            case "group ban":
                await _factory.BanGroupMemberAsync(world.Group, world.Owner.Id, "Test ban", Ct);
                break;
            default:
                await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.CommunityId == world.Community && m.UserId == world.Owner.Id)), Ct);
                break;
        }

        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "Hello" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        (await RowsAboutAsync(caseId)).Should().BeEmpty();
    }

    // A blind opinion that the owner does not see yet produces nothing (the notification must not reveal what the case page hides).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Comment_BlindOpinionTheOwnerDoesNotSee_NotifiesNobody(bool ownerHasALockedOpinion)
    {
        var world = await WorldAsync();
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group, blind: true);
        if (ownerHasALockedOpinion)
        {
            await _factory.AddCommentAsync(caseId, world.Owner.Id, "Owner's locked opinion", _factory.Time.GetUtcNow(), Ct);
        }

        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "My opinion" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        (await RowsAboutAsync(caseId)).Should().BeEmpty();
    }

    // X4 (H1, the maintainer 8 Nov: blind opinions are online only). Even when the owner would see the new opinion (the community's grace time
    // is 0, so it is locked at once, and the owner has a locked opinion of their own), a blind case notifies nobody.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_BlindOpinionTheOwnerSees_NotifiesNobodyEither()
    {
        var world = await WorldAsync(graceMinutes: 0);
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group, blind: true);
        await _factory.AddCommentAsync(caseId, world.Owner.Id, "Owner's locked opinion", _factory.Time.GetUtcNow(), Ct);

        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "My opinion" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        (await RowsAboutAsync(caseId)).Should().BeEmpty();
    }

    // ---- E2: a new case in a group I belong to ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Publish_FirstTime_OwnGroup_NotifiesItsMembersWhoCanAct_NotTheActorAdminsOrBanned()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "N1a own");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var sender = await SignedAsync("e2-sender");
        var member = await SignedAsync("e2-member");
        var moderator = await SignedAsync("e2-mod");
        var banned = await SignedAsync("e2-banned");
        var locked = await SignedAsync("e2-locked");
        var communityAdmin = await SignedAsync("e2-cadmin");
        var systemAdmin = await SignedAsync("e2-sadmin", Roles.Admin);
        var communityMember = await SignedAsync("e2-cmember");
        foreach (var id in new[] { sender.Id, member.Id, banned.Id, locked.Id })
        {
            await _factory.AddGroupMemberAsync(group.Id, id, Ct);
        }

        await _factory.AssignModeratorAsync(group.Id, moderator.Id, Ct);
        await _factory.BanGroupMemberAsync(group.Id, banned.Id, "Test ban", Ct);
        await _factory.MakeUnableToActAsync(locked.Id, UnableToAct.Locked);
        await _factory.AddMembershipAsync(community.Id, communityAdmin.Id, CommunityRole.Admin, Ct);
        await _factory.AddMembershipAsync(community.Id, communityMember.Id, CommunityRole.Member, Ct);

        var caseId = await StartAndPublishAsync(sender.Client, group.Id);

        var rows = await RowsAboutAsync(caseId);
        rows.Select(n => n.OwnerId).Should().BeEquivalentTo([member.Id, moderator.Id]);
        rows.Should().OnlyContain(n => n.Kind == NotificationKind.CaseNew && n.Subject == Notification.CaseNewSubject && n.ActorId == sender.Id);
        _ = systemAdmin;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(GroupMembershipMode.Inherit)]
    [InlineData(GroupMembershipMode.InheritDelta)]
    public async Task Publish_FirstTime_InheritModes_NotifyTheEffectiveMembers(GroupMembershipMode mode)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "N1a inherit");
        var group = await _factory.CreateGroupAsync(community.Id, mode, Ct);
        var sender = await SignedAsync("e2i-sender");
        var communityMember = await SignedAsync("e2i-cmember");
        var communityBanned = await SignedAsync("e2i-cbanned");
        var groupBanned = await SignedAsync("e2i-gbanned");
        var delta = await SignedAsync("e2i-delta");
        foreach (var id in new[] { sender.Id, communityMember.Id, communityBanned.Id, groupBanned.Id })
        {
            await _factory.AddMembershipAsync(community.Id, id, CommunityRole.Member, Ct);
        }

        await _factory.SaveAsync(db => db.CommunityMemberships.Single(m => m.CommunityId == community.Id && m.UserId == communityBanned.Id).ChangeRole(CommunityRole.Banned, "Test ban", _factory.Time.GetUtcNow()), Ct);
        await _factory.BanGroupMemberAsync(group.Id, groupBanned.Id, "Test ban", Ct);
        await _factory.AddGroupMemberAsync(group.Id, delta.Id, Ct);

        var caseId = await StartAndPublishAsync(sender.Client, group.Id);

        var expected = mode == GroupMembershipMode.InheritDelta ? new[] { communityMember.Id, delta.Id } : [communityMember.Id];
        (await RowsAboutAsync(caseId)).Select(n => n.OwnerId).Should().BeEquivalentTo(expected);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Draft_StartedEditedAndGivenImages_NotifiesNobody_RepublishNotifiesNobodyAgain()
    {
        var world = await WorldAsync();
        var created = await StartAsync(world.Owner.Client, world.Group);
        var edit = await world.Owner.Client.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Edited draft" }, Ct);
        edit.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16)), "file", "draft.png");
            (await world.Owner.Client.PostAsync($"/api/cases/{created.Id}/images", form, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        (await RowsAboutAsync(created.Id)).Should().BeEmpty("a draft notifies nobody");

        var version = (await world.Owner.Client.GetFromJsonAsync<JsonObject>($"/api/cases/{created.Id}", Ct))!["version"]!.GetValue<int>();
        (await world.Owner.Client.PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var first = (await RowsAboutAsync(created.Id)).Count;
        first.Should().BeGreaterThan(0);
        (await world.Owner.Client.PostAsync($"/api/cases/{created.Id}/unpublish", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        version = (await world.Owner.Client.GetFromJsonAsync<JsonObject>($"/api/cases/{created.Id}", Ct))!["version"]!.GetValue<int>();
        (await world.Owner.Client.PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await RowsAboutAsync(created.Id)).Should().HaveCount(first, "republishing is no new case");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseTitle_ShownOnlyWhileTheReaderSeesTheCase()
    {
        var world = await WorldAsync();
        var caseId = await StartAndPublishAsync(world.Owner.Client, world.Group);
        (await ListAsync(world.Member.Client)).Single(n => n.CaseId == caseId).CaseTitle.Should().NotBeNull();

        await _factory.BanGroupMemberAsync(world.Group, world.Member.Id, "Test ban", Ct);

        var item = (await ListAsync(world.Member.Client)).Single(n => n.Kind == NotificationKind.CaseNew);
        item.Should().BeEquivalentTo(new { CaseId = (Guid?)null, CaseTitle = (string?)null, GroupId = (Guid?)null, GroupName = (string?)null, Actor = (object?)null });
        (await world.Member.Client.GetStringAsync("/api/notifications", Ct)).Should().NotContain(caseId.ToString(), "no id of a case the reader cannot see (S4)");
    }

    // ---- M: messages ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_ToAPersonSharingAGroup_ArrivesAsAMessageForTheRecipientOnly()
    {
        var world = await WorldAsync();

        var response = await SendAsync(world.Member.Client, world.Owner.Id, "Hello there");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var item = (await ListAsync(world.Owner.Client)).Single();
        item.Should().BeEquivalentTo(new { Kind = NotificationKind.Message, Text = "Hello there", CaseId = (Guid?)null, Read = false });
        item.Actor!.UserId.Should().Be(world.Member.Id);
        (await ListAsync(world.Member.Client)).Should().BeEmpty("no sent folder");
    }

    // The maintainer's rule (fix round 1, B1): any signed-in user who can act may message anyone who allows messages; no shared group needed.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_OutsiderSharingNoGroup_Arrives(bool asSystemAdmin)
    {
        var world = await WorldAsync();
        var (outsider, outsiderId) = await SignedInAsync("m-outsider", asSystemAdmin ? [Roles.Admin] : []);

        (await SendAsync(outsider, world.Owner.Id, "From outside")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await ListAsync(world.Owner.Client)).Should().ContainSingle(n => n.Text == "From outside" && n.Actor!.UserId == outsiderId);
    }

    // A user who blocked messages refuses everyone: a group member, an outsider and a system admin all get the one 403.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_RecipientBlocksMessages_EveryoneGetsTheSame403()
    {
        var world = await WorldAsync();
        (await world.Owner.Client.PutProfileAsync("/api/account/profile", new { firstName = "Test", familyName = "Person", allowInAppMessages = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var (outsider, _) = await SignedInAsync("m-block-out");
        var (admin, _) = await SignedInAsync("m-block-admin", [Roles.Admin]);

        var answers = new[]
        {
            await SendAsync(world.Member.Client, world.Owner.Id, "Hi"),
            await SendAsync(outsider, world.Owner.Id, "Hi"),
            await SendAsync(admin, world.Owner.Id, "Hi"),
        };

        answers.Should().OnlyContain(a => a.StatusCode == HttpStatusCode.Forbidden);
        var bodies = new List<string>();
        foreach (var answer in answers)
        {
            bodies.Add(await ProblemAsync(answer));
        }

        bodies.Distinct().Should().ContainSingle();
        (await RowsOwnedByAsync(world.Owner.Id)).Should().BeEmpty();
    }

    // S2: "About this case" is checked before the recipient, so the same bad case id answers the same 404 for an accepting, a blocking and
    // an unknown recipient; the case id says nothing about the recipient.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_BadCaseId_TheSame404WhateverTheRecipient()
    {
        var world = await WorldAsync();
        var (blocking, blockingId) = await SignedInAsync("m-order-block");
        (await blocking.PutProfileAsync("/api/account/profile", new { firstName = "Test", familyName = "Person", allowInAppMessages = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var badCase = Guid.CreateVersion7();

        var accepting = await SendAsync(world.Member.Client, world.Owner.Id, "Hi", badCase);
        var refusing = await SendAsync(world.Member.Client, blockingId, "Hi", badCase);
        var unknown = await SendAsync(world.Member.Client, Guid.CreateVersion7(), "Hi", badCase);

        new[] { accepting, refusing, unknown }.Should().OnlyContain(a => a.StatusCode == HttpStatusCode.NotFound);
        (await ProblemAsync(refusing)).Should().Be(await ProblemAsync(accepting));
        (await ProblemAsync(unknown)).Should().Be(await ProblemAsync(accepting));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_Anonymous_401()
    {
        var world = await WorldAsync();
        using var anonymous = _factory.CreateBrowser();

        (await SendAsync(anonymous, world.Owner.Id, "Hi")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await RowsOwnedByAsync(world.Owner.Id)).Should().BeEmpty();
    }

    // The sender cannot act: refused by the authorizer before the target is looked up, the same for an existing and an unknown target.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    public async Task Send_SenderCannotAct_403BeforeTheTarget(UnableToAct state)
    {
        var world = await WorldAsync();
        await _factory.MakeUnableToActAsync(world.Member.Id, state);

        var existing = await SendAsync(world.Member.Client, world.Owner.Id, "Hi");
        var unknown = await SendAsync(world.Member.Client, Guid.CreateVersion7(), "Hi");

        existing.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await existing.ProblemCodeAsync(Ct)).Should().NotBe("Message.NotAllowed");
        (await ProblemAsync(existing)).Should().Be(await ProblemAsync(unknown));
        (await RowsOwnedByAsync(world.Owner.Id)).Should().BeEmpty();
    }

    // M4 to M8: one 403 with one body for every refused target, so the sender cannot tell an unknown account from one that refuses.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("preference off")]
    [InlineData("banned")]
    [InlineData("locked")]
    [InlineData("disabled")]
    [InlineData("unconfirmed")]
    [InlineData("awaiting takeover")]
    [InlineData("self")]
    public async Task Send_RefusedTarget_TheSame403AsAnUnknownId(string target)
    {
        var world = await WorldAsync();
        var recipient = target switch
        {
            "self" => world.Member.Id,
            _ => world.Owner.Id,
        };
        switch (target)
        {
            case "preference off":
                (await world.Owner.Client.PutProfileAsync("/api/account/profile", new { firstName = "Test", familyName = "Person", allowInAppMessages = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
                break;
            case "banned":
                await _factory.MakeUnableToActAsync(recipient, UnableToAct.Banned);
                break;
            case "locked":
                await _factory.MakeUnableToActAsync(recipient, UnableToAct.Locked);
                break;
            case "disabled":
                await _factory.MakeUnableToActAsync(recipient, UnableToAct.Disabled);
                break;
            case "unconfirmed":
                await _factory.MakeUnableToActAsync(recipient, UnableToAct.Unconfirmed);
                break;
            case "awaiting takeover":
                await _factory.MakeUnableToActAsync(recipient, UnableToAct.AwaitingTakeover);
                break;
        }

        var refused = await SendAsync(world.Member.Client, recipient, "Hi");
        var unknown = await SendAsync(world.Member.Client, Guid.CreateVersion7(), "Hi");

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Message.NotAllowed");
        (await ProblemAsync(refused)).Should().Be(await ProblemAsync(unknown));
        (await RowsOwnedByAsync(recipient)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("", "Message.TextRequired")]
    [InlineData("   ​\u0007  ", "Message.TextRequired")]
    [InlineData(null, "Message.TextRequired")]
    [InlineData("2001", "Message.TextLength")]
    public async Task Send_BadText_400AndNothingStored(string? text, string code)
    {
        var world = await WorldAsync();
        var body = text == "2001" ? new string('x', Notification.MessageMaxLength + 1) : text;

        var response = await SendAsync(world.Member.Client, world.Owner.Id, body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        (await RowsOwnedByAsync(world.Owner.Id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_Text_StoredAsPlainTextWithControlCharactersRemovedAndLineBreaksKept()
    {
        var world = await WorldAsync();
        var max = new string('y', Notification.MessageMaxLength);

        (await SendAsync(world.Member.Client, world.Owner.Id, "<b>bold</b>‮\r\nline <script>x()</script>\u0000")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a NUL is refused, never repaired");
        (await SendAsync(world.Member.Client, world.Owner.Id, "<b>bold</b>‮\r\nline <script>x()</script>")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(world.Member.Client, world.Owner.Id, max)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var texts = (await RowsOwnedByAsync(world.Owner.Id)).Select(n => n.Subject).ToList();
        texts.Should().BeEquivalentTo(["<b>bold</b>\nline <script>x()</script>", max]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_AboutACase_IdAndTitleOnlyForARecipientWhoSeesIt()
    {
        var world = await WorldAsync();
        var shared = await PublishedCaseAsync(world.Owner.Id, world.Group, title: "Shared case");
        var other = await _factory.CreateGroupAsync(world.Community, GroupMembershipMode.Own, Ct);
        await _factory.AddGroupMemberAsync(other.Id, world.Member.Id, Ct);
        var hidden = await PublishedCaseAsync(world.Member.Id, other.Id, title: "Hidden case");

        (await SendAsync(world.Member.Client, world.Owner.Id, "About the shared one", shared)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(world.Member.Client, world.Owner.Id, "About the other one", hidden)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var items = await ListAsync(world.Owner.Client);
        items.Single(n => n.Text == "About the shared one").Should().BeEquivalentTo(new { CaseId = shared, CaseTitle = "Shared case" });
        items.Single(n => n.Text == "About the other one").Should().BeEquivalentTo(new { CaseId = (Guid?)null, CaseTitle = (string?)null, GroupId = (Guid?)null, GroupName = (string?)null });
        items.Single(n => n.Text == "About the other one").Actor!.UserId.Should().Be(world.Member.Id, "a message keeps its sender");
        (await world.Owner.Client.GetStringAsync("/api/notifications", Ct)).Should().NotContain(hidden.ToString());
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("draft")]
    [InlineData("not seen")]
    [InlineData("unknown")]
    public async Task Send_AboutACaseTheSenderMayNotName_404AndNothingStored(string which)
    {
        var world = await WorldAsync();
        var other = await _factory.CreateGroupAsync(world.Community, GroupMembershipMode.Own, Ct);
        var caseId = which switch
        {
            "draft" => (await _factory.CreateCaseAsync(world.Group, world.Member.Id, CaseState.Draft, Ct)).Id,
            "not seen" => await PublishedCaseAsync(world.Owner.Id, other.Id),
            _ => Guid.CreateVersion7(),
        };

        var response = await SendAsync(world.Member.Client, world.Owner.Id, "About it", caseId);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RowsOwnedByAsync(world.Owner.Id)).Should().BeEmpty();
    }

    // M13 and "no email address in any response": a marker text through a success, a 400, a 403 and a 404 reaches no log line, no audit
    // entry and no problem body; the list, the count and the card hold neither account's email. (User names are shown as they are,
    // and some legacy user names look like addresses: see Actor_AddressShapedLegacyUserName_IsShownAsItIs.)
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MessageText_NeverInLogsAuditOrProblems_AndNoAddressInAnyResponse()
    {
        var world = await WorldAsync();
        const string Marker = "marker-n1a-7f3c";
        var skip = _factory.Logs.Events.Count;
        var auditBefore = await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct));

        var answers = new[]
        {
            await SendAsync(world.Member.Client, world.Owner.Id, Marker),
            await SendAsync(world.Member.Client, world.Owner.Id, Marker + new string('z', Notification.MessageMaxLength)),
            await SendAsync(world.Member.Client, Guid.CreateVersion7(), Marker),
            await SendAsync(world.Member.Client, world.Owner.Id, Marker, Guid.CreateVersion7()),
        };

        answers.Select(a => a.StatusCode).Should().Equal(HttpStatusCode.NoContent, HttpStatusCode.BadRequest, HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        foreach (var answer in answers)
        {
            (await answer.Content.ReadAsStringAsync(Ct)).Should().NotContain(Marker);
        }

        _factory.Logs.Events.Skip(skip).Select(LogCapture.FullText).Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal));
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct))).Should().Be(auditBefore, "a message writes no audit entry");
        var owner = await _factory.FindUserAsync(world.Owner.Id, Ct);
        var member = await _factory.FindUserAsync(world.Member.Id, Ct);
        var bodies = new[]
        {
            await world.Owner.Client.GetStringAsync("/api/notifications", Ct),
            await world.Owner.Client.GetStringAsync("/api/notifications/unread-count", Ct),
            await world.Member.Client.GetStringAsync($"/api/users/{world.Owner.Id}/card", Ct),
        };
        bodies.Should().OnlyContain(b => !b.Contains(owner.Email!, StringComparison.OrdinalIgnoreCase) && !b.Contains(member.Email!, StringComparison.OrdinalIgnoreCase));
    }

    // S6, the architect's decision (N1b rule A1): an imported user name of the shape of an address is never shown; the full name stands in, and
    // with none the actor's name is null (the UI says "iPath user"). The account's email never appears either.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Actor_AddressShapedLegacyUserName_NeverShown_TheFullNameOrNothing(bool hasFullName)
    {
        var world = await WorldAsync();
        var userName = $"old.{Guid.NewGuid():N}"[..20] + "@old-ipath.localhost";
        var sender = await _factory.CreateAccountAsync("m-addrname", Ct, userName: userName);
        await SetNamesAsync(sender.Id, hasFullName ? "Ada" : null, hasFullName ? "Lovelace" : null);
        var client = await _factory.SignInAsync(sender, Ct);

        (await SendAsync(client, world.Owner.Id, "Hello")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var item = (await ListAsync(world.Owner.Client)).Single();
        item.Actor!.UserName.Should().Be(hasFullName ? "Ada Lovelace" : null);
        var body = await world.Owner.Client.GetStringAsync("/api/notifications", Ct);
        body.Should().NotContain(userName).And.NotContain(sender.Email).And.NotContain("@old-ipath");
    }

    // The same rule on the case page (sender, comment author) and on the person card.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CasePageAndCard_AddressShapedUserName_NeverShown()
    {
        var world = await WorldAsync();
        var userName = $"old.{Guid.NewGuid():N}"[..20] + "@old-ipath.localhost";
        var sender = await _factory.CreateAccountAsync("m-addrcase", Ct, userName: userName);
        await _factory.AddMembershipAsync(world.Community, sender.Id, CommunityRole.Member, Ct);
        await SetNamesAsync(sender.Id, null, null);
        var client = await _factory.SignInAsync(sender, Ct);
        var caseId = await PublishedCaseAsync(sender.Id, world.Group);
        (await client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A comment" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        var page = await world.Member.Client.GetStringAsync($"/api/cases/{caseId}", Ct);
        var list = await world.Member.Client.GetStringAsync($"/api/groups/{world.Group}/cases", Ct);
        var card = await world.Member.Client.GetStringAsync($"/api/users/{sender.Id}/card", Ct);

        foreach (var body in new[] { page, list, card })
        {
            body.Should().NotContain("@old-ipath").And.NotContain(sender.Email);
        }

        (await CardAsync(world.Member.Client, sender.Id)).Name.Should().BeNull("no full name: the UI says iPath user");
        await SetNamesAsync(sender.Id, "Ada", "Lovelace");
        (await CardAsync(world.Member.Client, sender.Id)).Name.Should().Be("Ada Lovelace");
        (await CardAsync(world.Member.Client, world.Owner.Id)).Name.Should().Be("Test Person");
    }

    // M13, the path the payload redactor exists for: the save throws, Wolverine logs the failed invocation; the message text reaches no
    // log line and no problem body, and nothing is stored.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_SaveThrows_500AndTheLogsCarryNoMessageText()
    {
        var world = await WorldAsync();
        const string Marker = "marker-n1a-save-9b2e";
        var skip = _factory.Logs.Events.Count;
        _factory.Faults.BeforeNotificationSave(world.Owner.Id, () => throw new InvalidOperationException("Simulated save failure"));

        var response = await SendAsync(world.Member.Client, world.Owner.Id, Marker);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(Marker);
        var logs = _factory.Logs.Events.Skip(skip).Select(LogCapture.FullText).ToList();
        logs.Should().Contain(t => t.Contains("Simulated save failure", StringComparison.Ordinal), "the failure itself is logged");
        logs.Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal));
        (await RowsOwnedByAsync(world.Owner.Id)).Should().BeEmpty();
    }

    // ---- P: the preference ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Preference_SwitchedOff_ThenAnEditWithoutTheField_StaysOff_AndOnAgainAllows()
    {
        var world = await WorldAsync();
        var off = await world.Owner.Client.PutProfileAsync("/api/account/profile", new { firstName = "Test", familyName = "Person", allowInAppMessages = false }, Ct);
        off.StatusCode.Should().Be(HttpStatusCode.OK);
        (await off.Content.ReadFromJsonAsync<ProfileDto>(JsonOptions, Ct))!.AllowInAppMessages.Should().BeFalse();

        (await world.Owner.Client.PutProfileAsync("/api/account/profile", new { firstName = "Renamed", familyName = "Person" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await world.Owner.Client.GetFromJsonAsync<ProfileDto>("/api/account/profile", JsonOptions, Ct))!.AllowInAppMessages.Should().BeFalse("an edit without the field keeps it");
        (await SendAsync(world.Member.Client, world.Owner.Id, "Hi")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CardAsync(world.Member.Client, world.Owner.Id)).CanMessage.Should().BeFalse();

        (await world.Owner.Client.PutProfileAsync("/api/account/profile", new { firstName = "Renamed", familyName = "Person", allowInAppMessages = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(world.Member.Client, world.Owner.Id, "Hi")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await CardAsync(world.Member.Client, world.Owner.Id)).CanMessage.Should().BeTrue();
    }

    // S3 (rule P2): the system admin's edit of the person's profile switches the preference, and an admin edit without the field keeps it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Preference_SystemAdminEdit_SwitchesIt_AndAnEditWithoutTheFieldKeepsIt()
    {
        var world = await WorldAsync();
        var (admin, _) = await SignedInAsync("p-admin-edit", [Roles.Admin]);

        var off = await admin.PutProfileAsync($"/api/users/{world.Owner.Id}/profile", new { firstName = "Test", familyName = "Person", allowInAppMessages = false }, Ct);
        off.StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(world.Member.Client, world.Owner.Id, "Hi")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await admin.PutProfileAsync($"/api/users/{world.Owner.Id}/profile", new { firstName = "Renamed", familyName = "Person" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.GetFromJsonAsync<ProfileDto>($"/api/users/{world.Owner.Id}/profile", JsonOptions, Ct))!.AllowInAppMessages.Should().BeFalse("an edit without the field keeps it");
        (await SendAsync(world.Member.Client, world.Owner.Id, "Hi")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await admin.PutProfileAsync($"/api/users/{world.Owner.Id}/profile", new { firstName = "Renamed", familyName = "Person", allowInAppMessages = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(world.Member.Client, world.Owner.Id, "Hi")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Preference_StoredProfileWithoutTheProperty_ReadsAsAllowed()
    {
        var world = await WorldAsync();
        var sql = _factory.Backend.Database.Provider == DatabaseProvider.Sqlite
            ? $"UPDATE \"UserProfiles\" SET \"Data\" = json_remove(\"Data\", '$.InAppMessagesBlocked') WHERE \"Id\" = '{world.Owner.Id.ToString().ToUpperInvariant()}'"
            : $"UPDATE user_profiles SET data = data - 'InAppMessagesBlocked' WHERE id = '{world.Owner.Id}'";
        await _factory.WithDbContextAsync(db => db.Database.ExecuteSqlRawAsync(sql, Ct));
        var stored = await _factory.WithDbContextAsync(db => db.Database.SqlQueryRaw<string>(
            _factory.Backend.Database.Provider == DatabaseProvider.Sqlite
                ? $"SELECT \"Data\" AS \"Value\" FROM \"UserProfiles\" WHERE \"Id\" = '{world.Owner.Id.ToString().ToUpperInvariant()}'"
                : $"SELECT data::text AS \"Value\" FROM user_profiles WHERE id = '{world.Owner.Id}'").SingleAsync(Ct));
        stored.Should().NotContain("InAppMessagesBlocked");

        (await world.Owner.Client.GetFromJsonAsync<ProfileDto>("/api/account/profile", JsonOptions, Ct))!.AllowInAppMessages.Should().BeTrue();
        (await CardAsync(world.Member.Client, world.Owner.Id)).CanMessage.Should().BeTrue();
        (await SendAsync(world.Member.Client, world.Owner.Id, "Hi")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_CanMessage_NotForOneselfOrAPersonWhoCannotAct()
    {
        var world = await WorldAsync();

        (await CardAsync(world.Member.Client, world.Owner.Id)).CanMessage.Should().BeTrue();
        (await CardAsync(world.Member.Client, world.Member.Id)).CanMessage.Should().BeFalse();
        var (admin, _) = await SignedInAsync("p-sadmin", [Roles.Admin]);
        await _factory.MakeUnableToActAsync(world.Owner.Id, UnableToAct.Banned);
        (await CardAsync(admin, world.Owner.Id)).CanMessage.Should().BeFalse();
    }

    // ---- N2: no case events for an owner banned in the group or the community ----

    private async Task BanAsync(World world, string how)
    {
        if (how == "community")
        {
            await _factory.SaveAsync(db => db.CommunityMemberships.Single(m => m.CommunityId == world.Community && m.UserId == world.Owner.Id).ChangeRole(CommunityRole.Banned, "Test ban", _factory.Time.GetUtcNow()), Ct);
            return;
        }

        await _factory.BanGroupMemberAsync(world.Group, world.Owner.Id, "Test ban", Ct);
    }

    private async Task UnbanAsync(World world, string how)
    {
        if (how == "community")
        {
            await _factory.SaveAsync(db => db.CommunityMemberships.Single(m => m.CommunityId == world.Community && m.UserId == world.Owner.Id).ChangeRole(CommunityRole.Member, null, _factory.Time.GetUtcNow()), Ct);
            return;
        }

        await _factory.SaveAsync(db => db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == world.Group && m.UserId == world.Owner.Id)), Ct);
    }

    private Task AddCaseEventAsync(Guid ownerId, Guid actorId, Guid caseId) =>
        _factory.SaveAsync(db => db.Notifications.Add(Notification.CaseComment(Guid.CreateVersion7(), ownerId, actorId, caseId, _factory.Time.GetUtcNow())), Ct);

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("group")]
    [InlineData("community")]
    public async Task BannedOwner_GetsNoCaseEvents_OldRowsAreHidden_TheyCanStillOpenTheCase_UnbanRestoresThem(string how)
    {
        var world = await WorldAsync();
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group);
        await AddCaseEventAsync(world.Owner.Id, world.Member.Id, caseId);
        await AddMessageAsync(world.Owner.Id, world.Member.Id, "a message stays", _factory.Time.GetUtcNow());
        (await CountAsync(world.Owner.Client)).Should().Be(new UnreadCountDto(2, 1, 1));

        await BanAsync(world, how);
        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "After the ban" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        (await RowsAboutAsync(caseId)).Should().ContainSingle("the comment after the ban created no row for the banned owner");
        (await CountAsync(world.Owner.Client)).Should().Be(new UnreadCountDto(1, 1, 0));
        (await ListAsync(world.Owner.Client)).Should().ContainSingle(n => n.Kind == NotificationKind.Message);
        (await ListAsync(world.Owner.Client, NotificationFilter.Cases)).Should().BeEmpty();
        (await world.Owner.Client.PostAsync("/api/notifications/read-all", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowsAboutAsync(caseId)).Single().ReadOn.Should().BeNull("a hidden row is not marked read behind the owner's back");
        (await world.Owner.Client.GetAsync($"/api/cases/{caseId}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "D1: the owner still views the case");

        await UnbanAsync(world, how);

        (await CountAsync(world.Owner.Client)).Should().Be(new UnreadCountDto(1, 0, 1));
        (await ListAsync(world.Owner.Client, NotificationFilter.Cases)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BannedOwner_OtherMembersKeepTheirRows()
    {
        var world = await WorldAsync();
        var theirs = await PublishedCaseAsync(world.Member.Id, world.Group);
        await AddCaseEventAsync(world.Member.Id, world.Owner.Id, theirs);
        await BanAsync(world, "group");

        (await CountAsync(world.Member.Client)).Should().Be(new UnreadCountDto(1, 0, 1));
        (await ListAsync(world.Member.Client)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OwnerWhoLeft_KeepsTodaysBehaviour_OldRowsStayNoNewComment()
    {
        var world = await WorldAsync();
        var caseId = await PublishedCaseAsync(world.Owner.Id, world.Group);
        await AddCaseEventAsync(world.Owner.Id, world.Member.Id, caseId);
        await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.CommunityId == world.Community && m.UserId == world.Owner.Id)), Ct);

        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "After they left" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        (await RowsAboutAsync(caseId)).Should().ContainSingle();
        (await CountAsync(world.Owner.Client)).Should().Be(new UnreadCountDto(1, 0, 1));
        (await ListAsync(world.Owner.Client)).Should().ContainSingle();
    }

    // ---- helpers ----

    private sealed record Person(HttpClient Client, Guid Id);

    // A community with an Inherit group: Owner and Member are community members, so both are effective members of the group and share it.
    private sealed record World(Guid Community, Guid Group, Person Owner, Person Member);

    private async Task<World> WorldAsync(int? graceMinutes = null)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "N1a");
        if (graceMinutes is not null)
        {
            await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == community.Id).SetCommentGraceMinutes(graceMinutes, _factory.Time.GetUtcNow()), Ct);
        }

        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var owner = await SignedAsync("w-owner");
        var member = await SignedAsync("w-member");
        await _factory.AddMembershipAsync(community.Id, owner.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, member.Id, CommunityRole.Member, Ct);
        return new World(community.Id, group.Id, owner, member);
    }

    private async Task<Person> SignedAsync(string prefix, params string[] roles)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct, roles);
        return new Person(client, account.Id);
    }

    private async Task<(HttpClient Client, Guid Id)> SignedInAsync(string prefix, string[]? roles = null)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct, roles ?? []);
        return (client, account.Id);
    }

    private Task SetNamesAsync(Guid userId, string? firstName, string? familyName) =>
        _factory.SaveAsync(db =>
        {
            var profile = db.UserProfiles.Single(p => p.Id == userId);
            profile.Update(profile.ToValues() with { FirstName = firstName, FamilyName = familyName }).IsSuccess.Should().BeTrue();
        }, Ct);

    private async Task<Guid> AddMessageAsync(Guid ownerId, Guid senderId, string text, DateTimeOffset at)
    {
        var row = Notification.Message(Guid.CreateVersion7(), ownerId, senderId, text, null, at);
        await _factory.SaveAsync(db => db.Notifications.Add(row), Ct);
        return row.Id;
    }

    private async Task<Guid> PublishedCaseAsync(Guid ownerId, Guid? groupId = null, string? title = null, bool blind = false)
    {
        if (groupId is null)
        {
            var community = await _factory.CreateCommunityAsync(Ct, "N1a case");
            groupId = (await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct)).Id;
        }

        var created = await _factory.CreateCaseAsync(groupId.Value, ownerId, CaseState.Published, Ct, title: title);
        if (blind)
        {
            await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == created.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        }

        return created.Id;
    }

    private sealed record Created(Guid Id, int Version);

    private static async Task<Created> StartAsync(HttpClient client, Guid groupId)
    {
        var response = await client.PostAsJsonAsync($"/api/groups/{groupId}/cases", new { title = "New case" }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!;
    }

    private static async Task<Guid> StartAndPublishAsync(HttpClient client, Guid groupId)
    {
        var created = await StartAsync(client, groupId);
        var publish = await client.PostAsJsonAsync($"/api/cases/{created.Id}/publish", new { version = created.Version }, Ct);
        publish.StatusCode.Should().Be(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync(Ct));
        return created.Id;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid recipient, string? text, Guid? caseId = null) =>
        client.PostAsJsonAsync($"/api/users/{recipient}/messages", new { text, caseId }, Ct);

    private static async Task<IReadOnlyList<NotificationDto>> ListAsync(HttpClient client, NotificationFilter filter = NotificationFilter.All) =>
        (await client.GetFromJsonAsync<NotificationPageDto>($"/api/notifications?filter={filter}", JsonOptions, Ct))!.Items;

    private static async Task<UnreadCountDto> CountAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count", JsonOptions, Ct))!;

    private static async Task<PersonCardDto> CardAsync(HttpClient client, Guid person) =>
        (await client.GetFromJsonAsync<PersonCardDto>($"/api/users/{person}/card", JsonOptions, Ct))!;

    private Task<List<Notification>> RowsAboutAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.CaseId == caseId).ToListAsync(Ct));

    private Task<List<Notification>> RowsOwnedByAsync(Guid ownerId) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.OwnerId == ownerId).ToListAsync(Ct));

    private static async Task<string> ProblemAsync(HttpResponseMessage response)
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

public sealed class SqliteNotificationTests(SqliteApiFactory factory) : NotificationTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresNotificationTests(PostgresApiFactory factory) : NotificationTests(factory), IClassFixture<PostgresApiFactory>;

// M12: the rate limit per sender, on a host of its own with a small limit.
public sealed class MessageRateLimitTests(MessageRateLimitTests.LimitedApiFactory factory) : IClassFixture<MessageRateLimitTests.LimitedApiFactory>
{
    private const int Permits = 3;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_MoreThanTheLimitByOneSender_429ForThatSenderOnly()
    {
        factory.SkipIfUnavailable();
        var (target, targetAccount) = await factory.SignedInClientAsync("rl-target", Ct, Roles.Admin);
        var (first, _) = await factory.SignedInClientAsync("rl-first", Ct, Roles.Admin);
        var (second, _) = await factory.SignedInClientAsync("rl-second", Ct, Roles.Admin);

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= Permits; i++)
        {
            answers.Add((await first.PostAsJsonAsync($"/api/users/{targetAccount.Id}/messages", new { text = "Hi" }, Ct)).StatusCode);
        }

        var other = await second.PostAsJsonAsync($"/api/users/{targetAccount.Id}/messages", new { text = "Hi" }, Ct);

        answers.Should().Equal([.. Enumerable.Repeat(HttpStatusCode.NoContent, Permits), HttpStatusCode.TooManyRequests]);
        other.StatusCode.Should().Be(HttpStatusCode.NoContent, "another sender has a budget of its own");
        var count = await target.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count", D1Scene.JsonOptions, Ct);
        count!.Messages.Should().Be(Permits + 1);
    }

    public sealed class LimitedApiFactory : ApiFactory
    {
        public LimitedApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            MessagePermits = Permits;
        }
    }
}
