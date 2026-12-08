using iPath.Domain.Accounts;

namespace iPath.Application.Accounts;

// PublicBaseUrl: where the UI is served; links in mails point there. RequiredProfileFields: the system setting that
// decides when a profile counts as complete.
public sealed record AccountSettings(Uri PublicBaseUrl, IReadOnlyList<ProfileField> RequiredProfileFields)
{
    // The token travels in the fragment, which a browser never sends to a server, so it cannot reach an access log.
    public string ConfirmEmailLink(Guid userId, string token) => Link("account/confirm-email", userId, token);

    // EMAIL3: the same page; the new address travels with the token, which is bound to it (nothing is stored as pending).
    public string ChangeEmailLink(Guid userId, string newEmail, string token) =>
        $"{new Uri(PublicBaseUrl, "account/confirm-email")}#userId={userId}&email={Uri.EscapeDataString(newEmail)}&token={Uri.EscapeDataString(token)}";

    public string ResetPasswordLink(Guid userId, string token) => Link("account/reset-password", userId, token);

    // The page where an account lists and removes its paired devices.
    public string DevicesLink => new Uri(PublicBaseUrl, "account/devices").ToString();

    // The admin page where API tokens are listed and revoked.
    public string ApiTokensLink => new Uri(PublicBaseUrl, "admin/system/tokens").ToString();

    // UPLINK1: what the slide converter is given. The ticket is in the fragment, so it never reaches the server's page request or a log.
    public string UploadLinkAddress(string ticket) => $"{new Uri(PublicBaseUrl, "upload")}#{ticket}";

    public string CaseLink(Guid caseId) => new Uri(PublicBaseUrl, $"cases/{caseId}").ToString();

    public string CommunityLink(string slug) => new Uri(PublicBaseUrl, $"c/{slug}").ToString();

    // The UI page with a community's pending applications (the admins' queue).
    public string ApplicationQueueLink(string slug) => new Uri(PublicBaseUrl, $"c/{slug}/applications").ToString();

    // REG1: Administration > Users with the pending filter, the newest first.
    public string PendingRegistrationsLink => new Uri(PublicBaseUrl, "admin/users?f=pending&sort=created&desc=1").ToString();

    private string Link(string path, Guid userId, string token) =>
        $"{new Uri(PublicBaseUrl, path)}#userId={userId}&token={Uri.EscapeDataString(token)}";
}
