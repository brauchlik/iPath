using iPath.Domain.Common;

namespace iPath.Domain.UploadLinks;

public static class UploadLinkErrors
{
    // The 401 of a link request: one code for an unknown, a revoked and an expired link, for a creator who can no longer act or upload to the case, and for a case that is
    // gone or no longer takes uploads, so the answer does not say which.
    public static readonly Error Refused = Error.Unauthorized("UploadLink.Refused", "The upload link was refused.");

    // Only an answer for a link request to something a link may not do (the guard in the host); never a business outcome.
    public static readonly Error NotAllowed = Error.Forbidden("UploadLink.NotAllowed", "An upload link may not do this.");

    public static readonly Error WrongCase = Error.Forbidden("UploadLink.WrongCase", "This upload link is for another case.");

    // A link adds slides to its case and nothing else: the stored file was classified and is not a slide, so it is removed again.
    public static readonly Error SlidesOnly = Error.Unprocessable("UploadLink.SlidesOnly", "An upload link accepts slides only. The file was not kept.");

    public static readonly Error NotFound = Error.NotFound("UploadLink.NotFound", "The upload link was not found.");

    public static readonly Error Throttled = Error.TooManyRequests("UploadLink.Throttled", "Too many refused upload links from this address. Try again later.");

    public static Error LimitReached(int max) =>
        Error.Conflict("UploadLink.LimitReached", $"This case already has {max} active upload links. Revoke one first.");
}

public static class UploadLinkRevokeReasons
{
    public const string User = "User";

    // The creator was locked, banned or disabled, or a recovery step (password reset by link, an admin's password, the break-glass reset) threw the account's sessions out.
    public const string CreatorDisabled = "CreatorDisabled";
    public const string Recovery = "Recovery";
}

public sealed record UploadLinkCreated(Guid LinkId, Guid CaseId, Guid CreatedById, string DisplayPrefix, DateTimeOffset ExpiresOn, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record UploadLinkRevoked(Guid LinkId, Guid CaseId, Guid CreatedById, string Reason, DateTimeOffset OccurredOn) : IDomainEvent;

// A ticket that lets the slide converter add slides to ONE case (UPLINK1). Only the SHA-256 of the ticket is stored. It has no rights of its own: every
// request acts as the creator, narrowed to the routes of the allowlist and to this case. No foreign keys (agreed with the import owner): CaseId and
// CreatedById are checked at use time and by the daily cleanup, so a link of a case or an account that is gone never works. Append-and-mark like Device:
// its own times instead of the audit fields, because LastUsedOn is written by a set-based update on the request path that must not stamp anything.
public sealed class UploadLink : Entity
{
    public const int TokenHashLength = 64;
    public const int DisplayPrefixMaxLength = 12;
    public const int RevokedByMaxLength = 64;
    public const int RevokeReasonMaxLength = 20;

    // How many active links one case may have at once.
    public const int MaxActivePerCase = 10;

    private UploadLink(Guid id, Guid caseId, Guid createdById, string tokenHash, string displayPrefix, DateTimeOffset createdOn, DateTimeOffset expiresOn)
        : base(id)
    {
        CaseId = caseId;
        CreatedById = createdById;
        TokenHash = tokenHash;
        DisplayPrefix = displayPrefix;
        CreatedOn = createdOn;
        ExpiresOn = expiresOn;
    }

    public Guid CaseId { get; private set; }

    public Guid CreatedById { get; private set; }

    public string TokenHash { get; private set; }

    public string DisplayPrefix { get; private set; }

    public DateTimeOffset CreatedOn { get; private set; }

    public DateTimeOffset ExpiresOn { get; private set; }

    public DateTimeOffset? LastUsedOn { get; private set; }

    public DateTimeOffset? RevokedOn { get; private set; }

    public string? RevokedBy { get; private set; }

    public string? RevokeReason { get; private set; }

    public static UploadLink Create(Guid id, Guid caseId, Guid createdById, string tokenHash, string displayPrefix, DateTimeOffset now, DateTimeOffset expiresOn)
    {
        var link = new UploadLink(id, caseId, createdById, tokenHash, displayPrefix, now, expiresOn);
        link.Raise(new UploadLinkCreated(id, caseId, createdById, displayPrefix, expiresOn, now));
        return link;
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
        Raise(new UploadLinkRevoked(Id, CaseId, CreatedById, reason, now));
    }

    // Refused from exactly the expiry instant.
    public bool IsExpired(DateTimeOffset now) => now >= ExpiresOn;

    public bool IsActive(DateTimeOffset now) => RevokedOn is null && !IsExpired(now);
}
