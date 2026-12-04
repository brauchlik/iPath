using System.Net;
using Google;
using Google.Apis.Auth.OAuth2.Responses;
using iPath.Application.Files;

namespace iPath.Infrastructure.Files.Drive;

public enum DriveFailureKind
{
    // Worth another try after a pause: the rate limit, a 5xx, a dropped connection.
    Transient,

    NotFound,

    // The account's Drive is full or the daily quota is used: a retry later, not now.
    Quota,

    // The sign-in itself (the key, the delegation, the user).
    Auth,

    Denied,

    Other,
}

// What went wrong with a call to Drive, as the admin should read it. Reason is a stable code; the message is safe to show and to log (no key, no token,
// no file name).
public sealed record DriveFailure(DriveFailureKind Kind, string Reason, string Message)
{
    public StorageException ToException(Exception inner) =>
        new(Reason, Message, retryable: Kind is DriveFailureKind.Transient or DriveFailureKind.Quota, inner: inner);
}

public static class DriveErrors
{
    private static readonly HashSet<string> RateLimitReasons = new(StringComparer.Ordinal) { "rateLimitExceeded", "userRateLimitExceeded", "sharingRateLimitExceeded", "backendError" };

    private static readonly HashSet<string> QuotaReasons = new(StringComparer.Ordinal) { "storageQuotaExceeded", "quotaExceeded", "dailyLimitExceeded", "teamDriveFileLimitExceeded" };

    public static bool IsDriveCallFailure(Exception e, CancellationToken ct) =>
        e is GoogleApiException or TokenResponseException or HttpRequestException or TimeoutException
        || (e is IOException and not StorageException)
        || (e is TaskCanceledException && !ct.IsCancellationRequested);

    public static DriveFailure Classify(Exception e)
    {
        switch (e)
        {
            case TokenResponseException token:
                return ClassifyToken(token);
            case GoogleApiException api:
                var reason = api.Error?.Errors?.FirstOrDefault()?.Reason;
                var status = api.HttpStatusCode;
                if (reason is not null && QuotaReasons.Contains(reason))
                {
                    return new DriveFailure(DriveFailureKind.Quota, "QuotaExceeded", "The Google Drive storage or daily quota is used up.");
                }

                if (status == HttpStatusCode.TooManyRequests || (reason is not null && RateLimitReasons.Contains(reason)))
                {
                    return new DriveFailure(DriveFailureKind.Transient, "RateLimited", "Google Drive is limiting requests; try again later.");
                }

                if ((int)status >= 500)
                {
                    return new DriveFailure(DriveFailureKind.Transient, "Unavailable", "Google Drive answered with an error; try again later.");
                }

                if (status == HttpStatusCode.NotFound)
                {
                    return new DriveFailure(DriveFailureKind.NotFound, "NotFound", "Not found in Google Drive.");
                }

                if (reason is "accessNotConfigured" or "SERVICE_DISABLED")
                {
                    return new DriveFailure(DriveFailureKind.Denied, "ApiNotEnabled", "The Google Drive API is not enabled in the Google Cloud project of the service account.");
                }

                if (status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                {
                    return new DriveFailure(DriveFailureKind.Denied, "AccessDenied", "Google Drive refused the request: the account may not do this in this folder.");
                }

                return new DriveFailure(DriveFailureKind.Other, "Failed", $"Google Drive refused the request ({(int)status}).");
            default:
                return new DriveFailure(DriveFailureKind.Transient, "Unavailable", "Google Drive could not be reached.");
        }
    }

    // The token endpoint's answer to the signed request: what the Workspace admin has to fix.
    private static DriveFailure ClassifyToken(TokenResponseException e)
    {
        var code = e.Error?.Error;
        var description = e.Error?.ErrorDescription ?? string.Empty;
        return code switch
        {
            "unauthorized_client" => new DriveFailure(DriveFailureKind.Auth, "DelegationMissing", "Domain-wide delegation is not granted: add the service account's client id and the Drive scope in the Workspace admin console."),
            "invalid_grant" when description.Contains("email", StringComparison.OrdinalIgnoreCase) || description.Contains("user", StringComparison.OrdinalIgnoreCase)
                => new DriveFailure(DriveFailureKind.Auth, "UserInvalid", "The user to act as is not a user of the Workspace."),
            "invalid_grant" => new DriveFailure(DriveFailureKind.Auth, "KeyInvalid", "The service account key was refused (wrong, revoked or expired)."),
            "invalid_client" or "invalid_request" => new DriveFailure(DriveFailureKind.Auth, "KeyInvalid", "The service account key was refused."),
            _ => new DriveFailure(DriveFailureKind.Auth, "AuthFailed", "Signing in to Google failed."),
        };
    }
}
