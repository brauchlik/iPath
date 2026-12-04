using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Communities;
using iPath.Application.Devices;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.ApiTokens;

public static class ApiTokenStates
{
    public const string Active = "Active";
    public const string Expired = "Expired";
    public const string Revoked = "Revoked";

    // The token is fine but its account cannot act right now (disabled, banned, locked, not confirmed): paused, back when the account is.
    public const string Dormant = "Dormant";
}

public sealed record ApiTokenPerson(Guid Id, string? DisplayName);

public sealed record ApiTokenDto(
    Guid Id,
    string Name,
    string DisplayPrefix,
    IReadOnlyList<string> Scopes,
    DateTimeOffset CreatedOn,
    ApiTokenPerson CreatedBy,
    ApiTokenPerson ActsAs,
    DateTimeOffset? ExpiresOn,
    DateTimeOffset? LastUsedOn,
    DateTimeOffset? RevokedOn,
    string? RevokeReason,
    string State);

// Token: shown once, here only; the table holds its hash.
public sealed record ApiTokenCreatedDto(Guid Id, string Name, string DisplayPrefix, IReadOnlyList<string> Scopes, DateTimeOffset? ExpiresOn, string Token);

// To the creator's address when a token is created: what, which scopes, when and where to revoke it. Never the token.
public sealed record ApiTokenCreatedMail(string UserName, string TokenName, string Scopes, DateTimeOffset CreatedOn, string Link, string? ActsAs = null) : IMailModel
{
    public static string TemplateName => "ApiTokenCreated";
}

public static class ApiTokenLimits
{
    public const int MaxActivePerAccount = 10;
    public static readonly int[] ExpiryDays = [30, 90, 365];
}

public sealed record ListApiScopes : IQuery<Result<IReadOnlyList<ApiScopeInfo>, Error>>;

public static class ListApiScopesHandler
{
    public static async Task<Result<IReadOnlyList<ApiScopeInfo>, Error>> Handle(ListApiScopes query, IAuthorizer authorizer, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageApiTokens, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return Result<IReadOnlyList<ApiScopeInfo>, Error>.Success(ApiScopes.All);
    }
}

public sealed record ListApiTokens(bool IncludeRevoked) : IQuery<Result<IReadOnlyList<ApiTokenDto>, Error>>;

public static class ListApiTokensHandler
{
    public static async Task<Result<IReadOnlyList<ApiTokenDto>, Error>> Handle(
        ListApiTokens query,
        IAuthorizer authorizer,
        IAppDbContext db,
        UserManager<User> users,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageApiTokens, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var tokens = await db.ApiTokens.AsNoTracking().Where(t => query.IncludeRevoked || t.RevokedOn == null).ToListAsync(ct);
        var view = await ApiTokenViews.LoadAsync(db, users, tokens, ct);
        var now = clock.UtcNow;
        return tokens
            .OrderByDescending(t => t.CreatedOn)
            .Select(t => new ApiTokenDto(t.Id, t.Name, t.DisplayPrefix, t.ScopeList, t.CreatedOn, view.Person(t.CreatedById), view.Person(t.AccountId), t.ExpiresOn, t.LastUsedOn, t.RevokedOn, t.RevokeReason, view.State(t, now)))
            .ToList();
    }
}

// What the token list and the use view (TOKEN3) both show of a token: who made it and whom it acts as, and its state.
internal sealed class ApiTokenViews
{
    private readonly Dictionary<Guid, User> _accounts;
    private readonly Dictionary<Guid, UserProfile> _profiles;

    private ApiTokenViews(Dictionary<Guid, User> accounts, Dictionary<Guid, UserProfile> profiles)
    {
        _accounts = accounts;
        _profiles = profiles;
    }

    public static async Task<ApiTokenViews> LoadAsync(IAppDbContext db, UserManager<User> users, IEnumerable<ApiToken> tokens, CancellationToken ct)
    {
        var accountIds = tokens.SelectMany(t => new[] { t.AccountId, t.CreatedById }).Distinct().ToList();
        var accounts = await users.Users.AsNoTracking().Where(u => accountIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var profiles = await db.UserProfiles.AsNoTracking().Where(p => accountIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        return new ApiTokenViews(accounts, profiles);
    }

    public string State(ApiToken token, DateTimeOffset now) =>
        token.RevokedOn is not null ? ApiTokenStates.Revoked
        : token.IsExpired(now) ? ApiTokenStates.Expired
        : _accounts.GetValueOrDefault(token.AccountId)?.ActRefusal() is not null ? ApiTokenStates.Dormant
        : ApiTokenStates.Active;

    public ApiTokenPerson Person(Guid id)
    {
        _accounts.TryGetValue(id, out var account);
        _profiles.TryGetValue(id, out var profile);
        return new ApiTokenPerson(id, PersonNames.FullName(profile?.FirstName, profile?.FamilyName) ?? PersonNames.ShownUserName(account?.UserName));
    }
}

// AccountId: the account the token acts as; null is the caller itself.
public sealed record CreateApiToken(string? Name, IReadOnlyList<string>? Scopes, int? ExpiresInDays, Guid? AccountId = null);

// The token acts as the subject: the caller itself, or (TOKEN2) another account that can act and is no other system admin (ApiTokenPolicy). Only
// a system admin makes tokens; the creator is mailed, so a hijacked session that mints a token is noticed.
public static class CreateApiTokenHandler
{
    public static async Task<Result<ApiTokenCreatedDto, Error>> Handle(
        CreateApiToken command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        UserManager<User> users,
        IMailQueue mail,
        AccountSettings account,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageApiTokens, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!ApiTokenPolicy.AccountMayUse(actor.Value))
        {
            return AccessRules.Forbidden;
        }

        // ADMIN2FA1: making a token is a sensitive function (revoking one stays free: it only takes power away).
        if (await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        var subjectId = command.AccountId ?? actor.Value.UserId;

        var name = ApiToken.CleanName(command.Name);
        if (name.IsFailure)
        {
            return name.Error;
        }

        var scopes = (command.Scopes ?? []).Distinct(StringComparer.Ordinal).ToList();
        if (scopes.Count == 0 || scopes.Any(s => !ApiScopes.IsKnown(s)))
        {
            return ApiTokenErrors.ScopesInvalid;
        }

        if (command.ExpiresInDays is { } days && !ApiTokenLimits.ExpiryDays.Contains(days))
        {
            return ApiTokenErrors.ExpiryInvalid;
        }

        var now = clock.UtcNow;
        var active = (await db.ApiTokens.AsNoTracking().Where(t => t.AccountId == subjectId && t.RevokedOn == null).ToListAsync(ct))
            .Where(t => !t.IsExpired(now))
            .ToList();
        if (active.Count >= ApiTokenLimits.MaxActivePerAccount)
        {
            return ApiTokenErrors.LimitReached(ApiTokenLimits.MaxActivePerAccount);
        }

        if (active.Any(t => string.Equals(t.Name, name.Value, StringComparison.OrdinalIgnoreCase)))
        {
            return ApiTokenErrors.NameTaken;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        if (user is null)
        {
            return AccountErrors.NotSignedIn;
        }

        var subject = subjectId == user.Id ? user : await users.FindByIdAsync(subjectId.ToString());
        if (subject is null)
        {
            return ApiTokenErrors.SubjectNotFound;
        }

        var refusal = ApiTokenPolicy.SubjectRefusal(
            subject,
            user.Id,
            subject.Id != user.Id && await users.IsInRoleAsync(subject, Roles.Admin),
            subject.Id != user.Id ? await TermsGate.RefusalAsync(subject, db, ct) : null);
        if (refusal is not null)
        {
            return refusal;
        }

        var (secret, hash) = BearerTokens.Generate(ApiTokenFormat.Prefix);
        var token = ApiToken.Create(
            Guid.CreateVersion7(),
            subject.Id,
            user.Id,
            name.Value,
            hash,
            secret[..ApiTokenFormat.DisplayPrefixLength],
            scopes,
            now,
            command.ExpiresInDays is { } d ? now.AddDays(d) : null);
        db.ApiTokens.Add(token);
        mail.EnqueueValidated(user.Email, new ApiTokenCreatedMail(user.UserName!, token.Name, string.Join(", ", token.ScopeList), token.CreatedOn, account.ApiTokensLink, subject.Id == user.Id ? null : subject.UserName));
        return new ApiTokenCreatedDto(token.Id, token.Name, token.DisplayPrefix, token.ScopeList, token.ExpiresOn, secret);
    }
}

public sealed record RevokeApiToken(Guid TokenId);

// Any system admin may revoke any token (incident response). Revoking a revoked token is a success that changes nothing.
public static class RevokeApiTokenHandler
{
    public static async Task<Result<Unit, Error>> Handle(RevokeApiToken command, IAuthorizer authorizer, IAppDbContext db, IOperationClock clock, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageApiTokens, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var token = await db.ApiTokens.SingleOrDefaultAsync(t => t.Id == command.TokenId, ct);
        if (token is null)
        {
            return ApiTokenErrors.NotFound;
        }

        token.Revoke(clock.UtcNow, actor.Value.UserId.ToString(), ApiTokenRevokeReasons.Admin);
        return Unit.Value;
    }
}

// The shape of a token string; the scanner pattern in docs/api-for-ui.md follows from it.
public static class ApiTokenFormat
{
    public const string Prefix = "ipt_";

    // "ipt_" and the first 8 characters of the random part: shown in the list so a token can be recognised (48 of 256 bits).
    public const int DisplayPrefixLength = 12;

    public static string? FromAuthorizationHeader(string? header) => BearerTokens.FromAuthorizationHeader(header, Prefix);
}
