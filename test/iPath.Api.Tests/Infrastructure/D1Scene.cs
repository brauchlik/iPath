using System.Collections.Concurrent;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Infrastructure;

// The D1 roles around one Inherit group of a home community.
public enum D1Role
{
    Owner,
    Member,
    SecondMember,
    NonMember,
    Moderator,
    CommunityAdmin,
    OtherCommunityAdmin,
    SystemAdmin,
}

// One scene per host, shared by the tests of a class: each test makes its own cases (and its own group when it reads a
// list). Every role has its own signed-in client.
public sealed record D1Scene(Dictionary<D1Role, HttpClient> Clients, Dictionary<D1Role, Guid> Ids, Guid Home, Guid Group)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<D1Scene>> Scenes = new();

    public static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Cases.CaseAccessTests.JsonOptions;

    public static Task<D1Scene> OfAsync(ApiFactory factory) => Scenes.GetOrAdd(factory, CreateAsync);

    public static TheoryData<D1Role> Roles() => new(Enum.GetValues<D1Role>());

    public static bool Manages(D1Role role) => role is D1Role.Moderator or D1Role.CommunityAdmin or D1Role.SystemAdmin;

    public async Task<Guid> NewGroupAsync(ApiFactory factory, CancellationToken ct)
    {
        var group = await factory.CreateGroupAsync(Home, GroupMembershipMode.Inherit, ct);
        await factory.AssignModeratorAsync(group.Id, Ids[D1Role.Moderator], ct);
        return group.Id;
    }

    public async Task<CaseDto> DetailsAsync(D1Role role, Guid caseId, CancellationToken ct) =>
        (await Clients[role].GetFromJsonAsync<CaseDto>($"/api/cases/{caseId}", JsonOptions, ct))!;

    private static async Task<D1Scene> CreateAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "D1");
        await factory.SetSlideScanAsync(home.Id, true, ct);
        var other = await factory.CreateCommunityAsync(ct, "D1 other");
        var group = await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, ct);
        var clients = new Dictionary<D1Role, HttpClient>();
        var ids = new Dictionary<D1Role, Guid>();
        foreach (var role in Enum.GetValues<D1Role>())
        {
            var roles = role == D1Role.SystemAdmin ? [Application.Accounts.Roles.Admin] : Array.Empty<string>();
            var (client, account) = await factory.SignedInClientAsync($"d1{role}".ToLowerInvariant(), ct, roles);
            clients[role] = client;
            ids[role] = account.Id;
        }

        await factory.AddMembershipAsync(home.Id, ids[D1Role.Owner], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[D1Role.Member], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[D1Role.SecondMember], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[D1Role.Moderator], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[D1Role.CommunityAdmin], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[D1Role.OtherCommunityAdmin], CommunityRole.Admin, ct);
        await factory.AssignModeratorAsync(group.Id, ids[D1Role.Moderator], ct);
        return new D1Scene(clients, ids, home.Id, group.Id);
    }
}
