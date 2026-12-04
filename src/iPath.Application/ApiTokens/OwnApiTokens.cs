using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.ApiTokens;

// ACCT1: what a person sees of the API tokens that act as them (the account they sign in with): enough to recognise and revoke one, never the secret
// or the hash. Making a token is the system admins' call. CreatedBy: the display name of the admin who made it for this person; null when the person made it.
public sealed record OwnApiTokenDto(
    Guid Id,
    string Name,
    string DisplayPrefix,
    IReadOnlyList<string> Scopes,
    DateTimeOffset CreatedOn,
    string? CreatedBy,
    DateTimeOffset? ExpiresOn,
    DateTimeOffset? LastUsedOn,
    string State);

// To the admin who made a token for someone else, when that person revokes it: what, by whom and when. Never the token.
public sealed record ApiTokenRevokedBySubjectMail(string UserName, string TokenName, string RevokedBy, DateTimeOffset RevokedOn, string Link) : IMailModel
{
    public static string TemplateName => "ApiTokenRevokedBySubject";
}

public sealed record ListMyApiTokens : IQuery<Result<IReadOnlyList<OwnApiTokenDto>, Error>>;

// The tokens whose subject is the caller and that are not revoked (an expired one is listed as such). Another account's tokens, and the tokens the caller made
// for others, are not in the list: the system admin's list is the place for those. A caller who passed the authorizer can act, so no token of theirs is "paused".
public static class ListMyApiTokensHandler
{
    public static async Task<Result<IReadOnlyList<OwnApiTokenDto>, Error>> Handle(
        ListMyApiTokens query,
        IAuthorizer authorizer,
        IAppDbContext db,
        UserManager<User> users,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var tokens = await db.ApiTokens.AsNoTracking().Where(t => t.AccountId == actor.Value.UserId && t.RevokedOn == null).ToListAsync(ct);
        var view = await ApiTokenViews.LoadAsync(db, users, tokens, ct);
        var now = clock.UtcNow;
        return tokens
            .OrderByDescending(t => t.CreatedOn)
            .Select(t => new OwnApiTokenDto(
                t.Id,
                t.Name,
                t.DisplayPrefix,
                t.ScopeList,
                t.CreatedOn,
                t.CreatedById == t.AccountId ? null : view.Person(t.CreatedById).DisplayName,
                t.ExpiresOn,
                t.LastUsedOn,
                t.IsExpired(now) ? ApiTokenStates.Expired : ApiTokenStates.Active))
            .ToList();
    }
}

public sealed record RevokeMyApiToken(Guid TokenId);

// A person revokes a token that acts as them and nothing else: an id that is another account's, unknown, or one the caller only made for somebody else
// is "not found". Revoking a revoked token is a success that changes nothing. Taking power away is always allowed (also while the site is read-only).
// A token an admin made for this person is theirs to revoke (it acts as them), but the admin's script would stop without a word, so the admin is mailed.
public static class RevokeMyApiTokenHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RevokeMyApiToken command,
        IAuthorizer authorizer,
        IAppDbContext db,
        UserManager<User> users,
        IMailQueue mail,
        AccountSettings account,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var token = await db.ApiTokens.SingleOrDefaultAsync(t => t.Id == command.TokenId && t.AccountId == actor.Value.UserId, ct);
        if (token is null)
        {
            return ApiTokenErrors.NotFound;
        }

        var now = clock.UtcNow;
        var wasActive = token.RevokedOn is null;
        token.Revoke(now, actor.Value.UserId.ToString(), ApiTokenRevokeReasons.Owner);
        if (wasActive && token.CreatedById != token.AccountId && await users.FindByIdAsync(token.CreatedById.ToString()) is { } creator)
        {
            var subject = await users.FindByIdAsync(actor.Value.UserId.ToString());
            var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == actor.Value.UserId, ct);
            var who = PersonNames.FullName(profile?.FirstName, profile?.FamilyName) ?? PersonNames.ShownUserName(subject?.UserName) ?? string.Empty;
            mail.EnqueueValidated(creator.Email, new ApiTokenRevokedBySubjectMail(creator.UserName!, token.Name, who, now, account.ApiTokensLink));
        }

        return Unit.Value;
    }
}
