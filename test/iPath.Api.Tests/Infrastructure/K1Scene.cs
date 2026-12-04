using System.Collections.Concurrent;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Infrastructure;

public enum K1Role
{
    Member,
    Sender,
    Moderator,
    Consultant,
    ConsultantOptInOff,
    CommunityAdmin,
    OtherCommunityAdmin,
    SystemAdmin,
    Outsider,

    // The opt-in is on and the consultant flag is set in a sibling group only (rule: this group's row decides).
    ConsultantElsewhere,

    // Moderates a sibling group only; a plain member here.
    ModeratorElsewhere,
}

// K1a: the actors of the comment rule table around one community. Each test makes its own group (so its own "active" flags) and a
// published case by the Sender; accounts and clients are shared by the tests of a class.
public sealed record K1Scene(Dictionary<K1Role, HttpClient> Clients, Dictionary<K1Role, Guid> Ids, Guid Home, Guid Sibling)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<K1Scene>> Scenes = new();

    public static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    public static Task<K1Scene> OfAsync(ApiFactory factory) => Scenes.GetOrAdd(factory, CreateAsync);

    // A group of the home community in the given mode with every role's membership, the consultant rows, and (allOn) the two inactive types switched
    // on for the group. Own is the realistic mode: M1 refuses a Member row (so a consultant flag) for a community member in an Inherit group and in an
    // InheritDelta group; there the rows are "stale" ones that M1 could have kept from before (tests say so).
    public async Task<(Guid Group, Guid Case)> NewCaseAsync(ApiFactory factory, GroupMembershipMode mode, bool allOn, CancellationToken ct, bool blind = false)
    {
        var group = await factory.CreateGroupAsync(Home, mode, ct);
        foreach (var role in new[] { K1Role.Member, K1Role.Sender, K1Role.Consultant, K1Role.ConsultantOptInOff, K1Role.ConsultantElsewhere, K1Role.ModeratorElsewhere })
        {
            if (mode == GroupMembershipMode.Own)
            {
                await factory.AddGroupMemberAsync(group.Id, Ids[role], ct);
            }
        }

        await factory.AssignModeratorAsync(group.Id, Ids[K1Role.Moderator], ct);
        foreach (var role in new[] { K1Role.Consultant, K1Role.ConsultantOptInOff })
        {
            await SetConsultantRowAsync(factory, group.Id, Ids[role], ct);
        }

        if (allOn)
        {
            await SetActiveAsync(factory, group.Id, CommentType.FinalAssessment, true, ct);
            await SetActiveAsync(factory, group.Id, CommentType.FollowUp, true, ct);
        }

        var @case = await factory.CreateCaseAsync(group.Id, Ids[K1Role.Sender], CaseState.Published, ct);
        if (blind)
        {
            await factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, ct);
        }

        return (group.Id, @case.Id);
    }

    public static Task SetConsultantRowAsync(ApiFactory factory, Guid groupId, Guid userId, CancellationToken ct, bool consultant = true) =>
        factory.SaveAsync(
            db =>
            {
                var now = factory.Time.GetUtcNow();
                var row = db.GroupMembers.SingleOrDefault(m => m.GroupId == groupId && m.UserId == userId);
                if (row is null)
                {
                    db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), groupId, userId, GroupRole.Member, consultant, null, now).Value);
                }
                else
                {
                    row.Change(row.Role, consultant, null, now);
                }
            },
            ct);

    public static Task SetActiveAsync(ApiFactory factory, Guid groupId, CommentType type, bool? active, CancellationToken ct) =>
        factory.SaveAsync(db => db.Groups.Single(g => g.Id == groupId).SetCommentTypeActive(type, active, factory.Time.GetUtcNow()), ct);

    public static Task SetCommunityActiveAsync(ApiFactory factory, Guid communityId, CommentType type, bool? active, CancellationToken ct) =>
        factory.SaveAsync(db => db.Communities.Single(c => c.Id == communityId).SetCommentTypeActive(type, active, factory.Time.GetUtcNow()), ct);

    // K1c: the morphology field of a type (null inherits) and the chosen value set ids, straight on the rows.
    public static Task SetMorphologyAsync(ApiFactory factory, Guid groupId, CommentType type, bool? on, CancellationToken ct) =>
        factory.SaveAsync(db => db.Groups.Single(g => g.Id == groupId).SetCommentTypeMorphology(type, on, factory.Time.GetUtcNow()), ct);

    public static Task SetCommunityMorphologyAsync(ApiFactory factory, Guid communityId, CommentType type, bool? on, CancellationToken ct) =>
        factory.SaveAsync(db => db.Communities.Single(c => c.Id == communityId).SetCommentTypeMorphology(type, on, factory.Time.GetUtcNow()), ct);

    public static Task SetValueSetAsync(ApiFactory factory, Guid groupId, ValueSetKind kind, string? id, CancellationToken ct) =>
        factory.SaveAsync(db => db.Groups.Single(g => g.Id == groupId).SetValueSet(kind, id, factory.Time.GetUtcNow()), ct);

    public static Task SetCommunityValueSetAsync(ApiFactory factory, Guid communityId, ValueSetKind kind, string? id, CancellationToken ct) =>
        factory.SaveAsync(db => db.Communities.Single(c => c.Id == communityId).SetValueSet(kind, id, factory.Time.GetUtcNow()), ct);

    public Task<HttpResponseMessage> PostCodedAsync(K1Role role, Guid caseId, string text, string type, string? morphologyCode, CancellationToken ct) =>
        Clients[role].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text, type, morphologyCode }, ct);

    public Task<HttpResponseMessage> PostAsync(K1Role role, Guid caseId, string text, string? type, Guid? documentId, CancellationToken ct) =>
        Clients[role].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text, type, documentId }, ct);

    public async Task<CaseDto> DetailsAsync(K1Role role, Guid caseId, CancellationToken ct) =>
        (await Clients[role].GetFromJsonAsync<CaseDto>($"/api/cases/{caseId}", JsonOptions, ct))!;

    private static async Task<K1Scene> CreateAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "K1");
        var other = await factory.CreateCommunityAsync(ct, "K1 other");
        var clients = new Dictionary<K1Role, HttpClient>();
        var ids = new Dictionary<K1Role, Guid>();
        foreach (var role in Enum.GetValues<K1Role>())
        {
            var roles = role == K1Role.SystemAdmin ? [Application.Accounts.Roles.Admin] : Array.Empty<string>();
            var (client, account) = await factory.SignedInClientAsync($"k1{role}".ToLowerInvariant(), ct, roles);
            clients[role] = client;
            ids[role] = account.Id;
            if (role is K1Role.Member or K1Role.Sender or K1Role.Moderator or K1Role.Consultant or K1Role.ConsultantOptInOff or K1Role.ConsultantElsewhere or K1Role.ModeratorElsewhere)
            {
                await factory.AddMembershipAsync(home.Id, account.Id, CommunityRole.Member, ct);
            }
        }

        var sibling = await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Own, ct);
        await factory.AddGroupMemberAsync(sibling.Id, ids[K1Role.ConsultantElsewhere], ct);
        await SetConsultantRowAsync(factory, sibling.Id, ids[K1Role.ConsultantElsewhere], ct);
        await factory.AssignModeratorAsync(sibling.Id, ids[K1Role.ModeratorElsewhere], ct);
        await factory.AddMembershipAsync(home.Id, ids[K1Role.CommunityAdmin], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[K1Role.OtherCommunityAdmin], CommunityRole.Admin, ct);
        await factory.SaveAsync(
            db =>
            {
                foreach (var consultant in new[] { K1Role.Consultant, K1Role.ConsultantElsewhere })
                {
                    var profile = db.UserProfiles.Single(p => p.Id == ids[consultant]);
                    profile.Update(profile.ToValues() with { IsConsultant = true });
                }
            },
            ct);
        return new K1Scene(clients, ids, home.Id, sibling.Id);
    }

    public Task<List<Comment>> CommentsAsync(ApiFactory factory, Guid caseId, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.Comments.AsNoTracking().Where(c => c.CaseId == caseId).OrderBy(c => c.PostedOn).ThenBy(c => c.Id).ToListAsync(ct));
}
