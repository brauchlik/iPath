using iPath.Domain.Common;

namespace iPath.Domain.ApiTokens;

public static class ApiTokenErrors
{
    // The 401 of a token request. One code for an unknown, a revoked and an expired token and for an account that cannot act or is no
    // admin, so the answer does not say which.
    public static readonly Error Refused = Error.Unauthorized("ApiToken.Refused", "The API token was refused.");

    // Only an answer for a token request to something a token may not do (the guard in the host); never a business outcome.
    public static readonly Error NotAllowed = Error.Forbidden("ApiToken.NotAllowed", "An API token may not do this.");

    public static readonly Error ScopeMissing = Error.Forbidden("ApiToken.ScopeMissing", "The API token does not have the scope this needs.");

    public static readonly Error NotFound = Error.NotFound("ApiToken.NotFound", "The API token was not found.");

    // TOKEN2: the account the token acts as (the subject) is chosen by the admin and judged when the token is made.
    public static readonly Error SubjectNotFound = Error.Validation("ApiToken.SubjectNotFound", "accountId", "The account the token should act as was not found.");

    public static readonly Error SubjectCannotAct = Error.Validation("ApiToken.SubjectCannotAct", "accountId", "That account cannot act now (not active, address not confirmed, locked, or the terms not accepted).");

    public static readonly Error SubjectIsAdmin = Error.Validation("ApiToken.SubjectIsAdmin", "accountId", "A token cannot act as another system admin.");

    public static readonly Error PeriodInvalid = Error.Validation("ApiToken.PeriodInvalid", "period", "The period must be 7d, 30d or 90d.");

    public static readonly Error NameInvalid = Error.Validation("ApiToken.NameInvalid", "name", "The token needs a name of at most 60 characters without control characters.");

    public static readonly Error NameTaken = Error.Conflict("ApiToken.NameTaken", "You already have an active token with this name.");

    public static readonly Error ScopesInvalid = Error.Validation("ApiToken.ScopesInvalid", "scopes", "Choose at least one scope, and only known scopes.");

    public static readonly Error ExpiryInvalid = Error.Validation("ApiToken.ExpiryInvalid", "expiresInDays", "The expiry must be 30, 90 or 365 days, or none.");

    public static readonly Error Throttled = Error.TooManyRequests("ApiToken.Throttled", "Too many refused API tokens from this address. Try again later.");

    public static Error LimitReached(int max) =>
        Error.Conflict("ApiToken.LimitReached", $"You have reached the limit of {max} active API tokens. Revoke one first.");
}

public static class ApiTokenRevokeReasons
{
    public const string Admin = "Admin";

    // ACCT1: the person the token acts as revoked it on their Security page.
    public const string Owner = "Owner";
    public const string RoleRemoved = "RoleRemoved";
    public const string Recovery = "Recovery";

    // TOKEN2: the token acts as another account (the subject) and the subject was locked or banned; or the subject was made a system admin
    // (a token never acts as an admin other than its creator); or the creator, who is a different person, lost the Admin role.
    public const string SubjectDisabled = "SubjectDisabled";
    public const string SubjectNowAdmin = "SubjectNowAdmin";
    public const string CreatorRoleRemoved = "CreatorRoleRemoved";

    // The creator was locked or banned: the tokens it made for other accounts end with it.
    public const string CreatorDisabled = "CreatorDisabled";
}

public sealed record ApiTokenCreated(Guid TokenId, Guid AccountId, Guid CreatedById, string Name, string DisplayPrefix, string Scopes, DateTimeOffset? ExpiresOn, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record ApiTokenRevoked(Guid TokenId, Guid AccountId, string Name, string Reason, DateTimeOffset OccurredOn) : IDomainEvent;

// A personal access token (TOKEN1), made by a system admin. AccountId is the account it acts as (the subject: TOKEN2; TOKEN1 rows act as their
// creator), CreatedById the admin who made it. Only the SHA-256 of the secret is stored. Append-and-mark like Device: its own
// times instead of the audit fields, because LastUsedOn is written by a set-based update on the request path that must not stamp anything.
// Scopes: space-separated, sorted, distinct names from the catalog (iPath.Application.ApiTokens.ApiScopes).
public sealed class ApiToken : Entity
{
    public const int NameMaxLength = 60;
    public const int TokenHashLength = 64;
    public const int DisplayPrefixMaxLength = 12;
    public const int ScopesMaxLength = 500;
    public const int RevokedByMaxLength = 64;
    public const int RevokeReasonMaxLength = 20;

    private ApiToken(Guid id, Guid accountId, Guid createdById, string name, string tokenHash, string displayPrefix, string scopes, DateTimeOffset createdOn, DateTimeOffset? expiresOn)
        : base(id)
    {
        AccountId = accountId;
        CreatedById = createdById;
        Name = name;
        TokenHash = tokenHash;
        DisplayPrefix = displayPrefix;
        Scopes = scopes;
        CreatedOn = createdOn;
        ExpiresOn = expiresOn;
    }

    public Guid AccountId { get; private set; }

    public Guid CreatedById { get; private set; }

    public string Name { get; private set; }

    public string TokenHash { get; private set; }

    public string DisplayPrefix { get; private set; }

    public string Scopes { get; private set; }

    public DateTimeOffset CreatedOn { get; private set; }

    public DateTimeOffset? ExpiresOn { get; private set; }

    public DateTimeOffset? LastUsedOn { get; private set; }

    public DateTimeOffset? RevokedOn { get; private set; }

    public string? RevokedBy { get; private set; }

    public string? RevokeReason { get; private set; }

    public IReadOnlyList<string> ScopeList => Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // A name is required: control and format characters out, one line, at most NameMaxLength characters.
    public static Result<string, Error> CleanName(string? name)
    {
        var cleaned = DisplayText.Clean(name ?? string.Empty);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return ApiTokenErrors.NameInvalid;
        }

        if (cleaned.Length > NameMaxLength)
        {
            var cut = char.IsHighSurrogate(cleaned[NameMaxLength - 1]) ? NameMaxLength - 1 : NameMaxLength;
            cleaned = cleaned[..cut].TrimEnd();
        }

        return cleaned;
    }

    public static ApiToken Create(Guid id, Guid accountId, Guid createdById, string cleanedName, string tokenHash, string displayPrefix, IEnumerable<string> scopes, DateTimeOffset now, DateTimeOffset? expiresOn)
    {
        var joined = string.Join(' ', scopes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var token = new ApiToken(id, accountId, createdById, cleanedName, tokenHash, displayPrefix, joined, now, expiresOn);
        token.Raise(new ApiTokenCreated(id, accountId, createdById, cleanedName, displayPrefix, joined, expiresOn, now));
        return token;
    }

    // Set once, never cleared; a second call changes nothing.
    public void Revoke(DateTimeOffset now, string revokedBy, string reason)
    {
        if (RevokedOn is not null)
        {
            return;
        }

        RevokedOn = now;
        RevokedBy = revokedBy.Length > RevokedByMaxLength ? revokedBy[..RevokedByMaxLength] : revokedBy;
        RevokeReason = reason;
        Raise(new ApiTokenRevoked(Id, AccountId, Name, reason, now));
    }

    // Refused from exactly the expiry instant.
    public bool IsExpired(DateTimeOffset now) => ExpiresOn is { } expires && now >= expires;
}
