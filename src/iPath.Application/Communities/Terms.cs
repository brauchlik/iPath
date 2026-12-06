using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

// AcceptedBy: how many accounts accepted this version (filled by the list only; CT1).
public sealed record TermsVersionDto(int Version, string Text, DateTimeOffset PublishedOn, string PublishedBy, int AcceptedBy = 0)
{
    public static TermsVersionDto From(TermsVersion terms) => new(terms.Version, terms.Text, terms.CreatedOn, terms.CreatedBy);
}

// Every edit is a new version; old versions stay (Q26). CommunityId null: the general terms (system admin); otherwise
// that community's own terms (its admins or a system admin).
public sealed record PublishTerms(Guid? CommunityId, string? Text);

public static class PublishTermsHandler
{
    public static async Task<Result<TermsVersionDto, Error>> Handle(
        PublishTerms command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        ICurrentUser currentUser,
        CancellationToken ct)
    {
        var permission = command.CommunityId is null ? Permission.EditGeneralTerms : Permission.EditCommunityTerms;
        var actor = await authorizer.AuthorizeAsync(permission, command.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var text = TermsVersion.ValidText(command.Text);
        if (text.IsFailure)
        {
            return text.Error;
        }

        if (command.CommunityId is { } communityId && !await db.Communities.AnyAsync(c => c.Id == communityId, ct))
        {
            return CommunityErrors.NotFound(communityId);
        }

        // Two edits at once would both take the same number; the unique index on (scope, version) refuses the second.
        var scope = TermsVersion.ScopeKeyOf(command.CommunityId);
        var latest = await db.TermsVersions.Where(t => t.ScopeKey == scope).MaxAsync(t => (int?)t.Version, ct) ?? 0;
        var created = TermsVersion.Create(Guid.CreateVersion7(clock.UtcNow), command.CommunityId, latest + 1, text.Value, clock.UtcNow);
        db.TermsVersions.Add(created.Value);
        return new TermsVersionDto(created.Value.Version, created.Value.Text, clock.UtcNow, currentUser.UserId);
    }
}

// All versions, newest first.
public sealed record GetTermsVersions(Guid? CommunityId) : IQuery<Result<IReadOnlyList<TermsVersionDto>, Error>>;

public static class GetTermsVersionsHandler
{
    public static async Task<Result<IReadOnlyList<TermsVersionDto>, Error>> Handle(
        GetTermsVersions query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var permission = query.CommunityId is null ? Permission.EditGeneralTerms : Permission.EditCommunityTerms;
        var actor = await authorizer.AuthorizeAsync(permission, query.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.CommunityId is { } communityId && !await db.Communities.AnyAsync(c => c.Id == communityId, ct))
        {
            return CommunityErrors.NotFound(communityId);
        }

        var scope = TermsVersion.ScopeKeyOf(query.CommunityId);
        var versions = await db.TermsVersions.AsNoTracking()
            .Where(t => t.ScopeKey == scope)
            .OrderByDescending(t => t.Version)
            .ToListAsync(ct);
        var accepted = await db.TermsAcceptances.AsNoTracking()
            .Where(a => a.CommunityId == query.CommunityId)
            .GroupBy(a => a.Version)
            .Select(g => new { Version = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Version, g => g.Count, ct);
        return versions.Select(v => TermsVersionDto.From(v) with { AcceptedBy = accepted.GetValueOrDefault(v.Version) }).ToList();
    }

    internal static async Task<TermsVersionDto?> CurrentAsync(IAppDbContext db, Guid? communityId, CancellationToken ct)
    {
        var scope = TermsVersion.ScopeKeyOf(communityId);
        var current = await db.TermsVersions.AsNoTracking()
            .Where(t => t.ScopeKey == scope)
            .OrderByDescending(t => t.Version)
            .FirstOrDefaultAsync(ct);
        return current is null ? null : TermsVersionDto.From(current);
    }
}

public sealed record EntryPageTerms(int Version, string Text);

// What the anonymous entry page of a community shows (GET /api/c/{slug}): nothing about members or admins. The id is
// what "apply to join" posts to; it is no secret (any signed-in account may read GET /api/communities/{id}).
public sealed record EntryPageDto(
    Guid Id,
    string Name,
    string? Description,
    string? PortalText,
    bool AcceptsRegistrations,
    EntryPageTerms? GeneralTerms,
    EntryPageTerms? CommunityTerms);

// Anonymous: the one use case without the authorizer besides the account self-service flows. The slug is looked up
// in any case; an address that is no community gets the same 404 whatever it looks like.
public sealed record GetEntryPage(string? Slug) : IQuery<Result<EntryPageDto, Error>>;

public static class GetEntryPageHandler
{
    public static async Task<Result<EntryPageDto, Error>> Handle(GetEntryPage query, IAppDbContext db, CancellationToken ct)
    {
        var slug = Community.NormalizeSlug(query.Slug);
        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Slug == slug, ct);
        if (community is null)
        {
            return CommunityErrors.SlugNotFound;
        }

        var general = await GetTermsVersionsHandler.CurrentAsync(db, null, ct);
        var own = await GetTermsVersionsHandler.CurrentAsync(db, community.Id, ct);
        return new EntryPageDto(
            community.Id,
            community.Name,
            community.Description,
            community.PortalText,
            community.AcceptsRegistrations,
            general is null ? null : new EntryPageTerms(general.Version, general.Text),
            own is null ? null : new EntryPageTerms(own.Version, own.Text));
    }
}

// The current general terms, for anyone (A5 default 6): the front page, and an account the terms gate holds back.
public sealed record CurrentTermsDto(EntryPageTerms? GeneralTerms);

public sealed record GetCurrentTerms : IQuery<Result<CurrentTermsDto, Error>>;

public static class GetCurrentTermsHandler
{
    public static async Task<Result<CurrentTermsDto, Error>> Handle(GetCurrentTerms query, IAppDbContext db, CancellationToken ct)
    {
        var general = await GetTermsVersionsHandler.CurrentAsync(db, null, ct);
        return new CurrentTermsDto(general is null ? null : new EntryPageTerms(general.Version, general.Text));
    }
}

// The signed-in owner accepts the current general terms (Version: the one the UI showed). It lifts the terms gate of
// an imported or Google-created account; accepting a version twice records it once.
public sealed record AcceptTerms(int? Version);

public static class AcceptTermsHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        AcceptTerms command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var current = await ApplicationTerms.CurrentAsync(db, null, ct);
        if (current is null || current.Version != command.Version)
        {
            return TermsErrors.Outdated;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString())
            ?? throw new InvalidOperationException($"Account {actor.Value.UserId} vanished after its authorization.");
        await ApplicationTerms.RecordAsync(db, user, isNew: false, new CurrentTerms(current, null), clock.UtcNow, ct);
        return Unit.Value;
    }
}

// The terms gate (default): an account that must accept the general terms, while there are any, may call nothing but
// /me, the current terms, the acceptance and logout. Asked on every request, so it holds for running sessions too.
public static class TermsGate
{
    public static async Task<Error?> RefusalAsync(User user, IAppDbContext db, CancellationToken ct) =>
        user.MustAcceptTerms && user.CanAct
        && await db.TermsVersions.AnyAsync(t => t.ScopeKey == TermsVersion.GeneralScope, ct)
            ? AccountErrors.TermsRequired
            : null;
}

// What front-page registration shows: the default community and its terms; Open false when there is none or it does
// not accept registrations (then front-page registration is off), unless the system switch "Open sign-up" is on (REG1):
// then Open is true and the community stays empty (the account is made without an application).
public sealed record RegistrationPageDto(
    bool Open,
    Guid? Id,
    string? Slug,
    string? Name,
    EntryPageTerms? GeneralTerms,
    EntryPageTerms? CommunityTerms);

public sealed record GetRegistrationPage : IQuery<Result<RegistrationPageDto, Error>>;

public static class GetRegistrationPageHandler
{
    public static async Task<Result<RegistrationPageDto, Error>> Handle(GetRegistrationPage query, IAppDbContext db, CancellationToken ct)
    {
        var general = await GetTermsVersionsHandler.CurrentAsync(db, null, ct);
        var generalTerms = general is null ? null : new EntryPageTerms(general.Version, general.Text);
        var community = await RegistrationCommunity.ResolveAsync(db, null, ct);
        if (community.IsFailure)
        {
            return new RegistrationPageDto(false, null, null, null, generalTerms, null);
        }

        // REG1: open sign-up without a community (the switch is on and no default community takes registrations): open, with no community.
        if (community.Value is null)
        {
            return new RegistrationPageDto(true, null, null, null, generalTerms, null);
        }

        var own = await GetTermsVersionsHandler.CurrentAsync(db, community.Value.Id, ct);
        return new RegistrationPageDto(
            true,
            community.Value.Id,
            community.Value.Slug,
            community.Value.Name,
            generalTerms,
            own is null ? null : new EntryPageTerms(own.Version, own.Text));
    }
}

// The community a registration is for: the one at the slug, or the default community when there is no slug (null). A
// blank slug is no community (404), so a UI that loses the slug cannot register someone into the default community. It
// must accept registrations; without a default community, front-page registration is off.
public static class RegistrationCommunity
{
    // REG1: the same, but with the system switch "Open sign-up" on, a front-page registration (no slug) that FindAsync would refuse
    // for want of a usable default community is open without a community (null). A slug is never softened: a link to a community
    // that does not exist or does not accept registrations stays refused.
    public static async Task<Result<Community?, Error>> ResolveAsync(IAppDbContext db, string? slug, CancellationToken ct)
    {
        var found = await FindAsync(db, slug, ct);
        if (found.IsSuccess)
        {
            return found.Value;
        }

        if (slug is null && await db.SystemSettings.AsNoTracking().AnyAsync(s => s.Settings.OpenSignUp, ct))
        {
            return (Community?)null;
        }

        return found.Error;
    }

    public static async Task<Result<Community, Error>> FindAsync(IAppDbContext db, string? slug, CancellationToken ct)
    {
        Community? community;
        if (slug is null)
        {
            var defaultId = await db.SystemSettings.AsNoTracking().Select(s => s.DefaultCommunityId).SingleOrDefaultAsync(ct);
            community = defaultId is { } id ? await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) : null;
            if (community is null)
            {
                return CommunityErrors.RegistrationClosed;
            }
        }
        else
        {
            var normalized = Community.NormalizeSlug(slug);
            community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Slug == normalized, ct);
            if (community is null)
            {
                return CommunityErrors.SlugNotFound;
            }
        }

        return community.AcceptsRegistrations ? community : CommunityErrors.RegistrationClosed;
    }
}
