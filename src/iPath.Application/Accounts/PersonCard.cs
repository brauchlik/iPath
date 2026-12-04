using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Notifications;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Accounts;

public static class PersonErrors
{
    // The one answer for an unknown id, a person the caller shares no group with, and an account that is banned,
    // disabled or locked: the caller cannot tell them apart.
    public static readonly Error NotFound = Error.NotFound("Person.NotFound", "The person was not found.");
}

// A business card only (N1b rule table C): Title (the position), Organisation, Place and Specialisation are profile fields and
// are null when left empty. Name: the full name, else a user name that does not look like an address, else null (the UI says
// "iPath user"). MemberSince: a year only. No membership, role or case figures; never the account's address, sign-in or ban data.
public sealed record PersonCardDto(
    Guid UserId,
    string? Name,
    string? Title,
    string? Organisation,
    string? Place,
    string? Specialisation,
    bool CanMessage = false,
    int? MemberSince = null);

// Who may see a card: a caller who shares at least one group with the person (in it both are an effective member or an
// assigned moderator; admin of the home community alone does not count), the person themself, and a system admin
// (who sees every group). Accounts the person cannot be reached
// as (banned, disabled, locked by an admin) have no card for anyone but a system admin.
public sealed record GetPersonCard(Guid UserId) : IQuery<Result<PersonCardDto, Error>>;

public static class GetPersonCardHandler
{
    public static async Task<Result<PersonCardDto, Error>> Handle(
        GetPersonCard query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var caller = actor.Value;
        // The same query for every id, known or not, so the answer's timing tells nothing.
        var shared = await SharedGroupsAsync(db, caller.UserId, query.UserId, ct);
        var person = await users.FindByIdAsync(query.UserId.ToString());
        if (person is null)
        {
            return PersonErrors.NotFound;
        }

        var reachable = person.Status == AccountStatus.Active && !person.IsLockedByAdmin;
        var allowed = caller.IsSystemAdmin || person.Id == caller.UserId || (reachable && shared.Count > 0);
        if (!allowed)
        {
            return PersonErrors.NotFound;
        }

        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == person.Id, ct);
        return new PersonCardDto(
            person.Id,
            PersonNames.FullName(profile?.FirstName, profile?.FamilyName) ?? PersonNames.ShownUserName(person.UserName),
            profile?.Title,
            profile?.Organisation,
            Join(", ", profile?.City, profile?.Country),
            profile?.Specialisation,
            await MessageRecipients.AcceptsAsync(users, db, person.Id, caller.UserId, ct),
            (profile?.Data.LegacyRegisteredOn ?? person.CreatedOn).UtcDateTime.Year);
    }

    // Groups in which both are an effective member or an assigned moderator. Being admin of the home community alone does not
    // make a person part of a group.
    private static Task<List<Guid>> SharedGroupsAsync(IAppDbContext db, Guid callerId, Guid personId, CancellationToken ct)
    {
        var mine = TakingPartIn(db, callerId);
        var theirs = TakingPartIn(db, personId);
        return db.Groups.Where(g => mine.Contains(g.Id) && theirs.Contains(g.Id)).Select(g => g.Id).ToListAsync(ct);
    }

    private static IQueryable<Guid> TakingPartIn(IAppDbContext db, Guid userId)
    {
        var members = EffectiveMembers.GroupIdsOf(db, userId);
        var moderated = ContentAccess.ModeratedGroupIdsOf(db, userId);
        return db.Groups.Where(g => members.Contains(g.Id) || moderated.Contains(g.Id)).Select(g => g.Id);
    }

    private static string? Join(string separator, params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return present.Count == 0 ? null : string.Join(separator, present);
    }
}
