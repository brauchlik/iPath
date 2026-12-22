namespace iPath.Application.Abstractions;

// Resolved as a singleton (AppDbContext and the generated handlers capture it), so implementations must read the user
// per call.
public interface ICurrentUser
{
    // The id written to audit fields and audit entries: the signed-in account's id, ActingUser.Anonymous in a request
    // nobody is signed in to, ActingUser.System outside any request (job worker, startup).
    string UserId { get; }

    // The signed-in account, if any.
    Guid? AccountId { get; }

    // The security stamp the session was issued with (the cookie's claim); null when there is none to compare.
    string? SecurityStamp { get; }

    // The paired device a bearer request came in with; null for a cookie request (MOB1).
    Guid? DeviceId { get; }

    // The API token a bearer request came in with and its name; null for any other request (TOKEN1).
    Guid? ApiTokenId { get; }

    string? ApiTokenName { get; }

    // UPLINK1: the upload link a bearer request came in with and the one case it is for; null for any other request. The link has no rights of its own: AccountId is its creator.
    Guid? UploadLinkId { get; }

    Guid? UploadLinkCaseId { get; }

    // ADMIN2FA1: the random id of the cookie session (kept in the sign-in cookie's properties, never in a claim a client could copy to another
    // session); null for a bearer request and for a cookie from before the id existed.
    string? SessionId { get; }

    // When this cookie session was signed in and with which external provider (null for a password sign-in); null for a bearer request or an older cookie.
    DateTimeOffset? SessionSignedInAt { get; }

    string? SessionSignInMethod { get; }
}

public static class ActingUser
{
    public const string System = "system";
    public const string Anonymous = "anonymous";
}
