using iPath.Domain.Common;

namespace iPath.Domain.Communities;

// No Rejected (the maintainer): an application is granted or stays pending; abuse is answered with a ban.
public enum ApplicationStatus
{
    Pending,
    Granted,
}

// A user's wish to join a community, from a registration or from "apply to join". One row per user and community
// (unique index): applying again after leaving reopens it, so a repeat while pending is answered with the same row.
// The terms versions are the ones the user accepted with it; the acceptance records hold the same.
public sealed class CommunityApplication : AuditableEntity
{
    public const int MessageMaxLength = 2000;

    private CommunityApplication(Guid id, Guid communityId, Guid userId) : base(id)
    {
        CommunityId = communityId;
        UserId = userId;
    }

    public Guid CommunityId { get; private set; }

    public Guid UserId { get; private set; }

    // To the community's admins; plain text as typed.
    public string? Message { get; private set; }

    public int? GeneralTermsVersion { get; private set; }

    public int? CommunityTermsVersion { get; private set; }

    public DateTimeOffset AppliedOn { get; private set; }

    public ApplicationStatus Status { get; private set; }

    public DateTimeOffset? GrantedOn { get; private set; }

    // When the admins were last told about a new application to this community; the one-per-hour cap reads it.
    public DateTimeOffset? AdminsAlertedOn { get; private set; }

    public static Result<string?, Error> ValidMessage(string? message)
    {
        var trimmed = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        return trimmed?.Length > MessageMaxLength ? ApplicationErrors.MessageLength : trimmed;
    }

    // Takes a message that passed ValidMessage.
    public static CommunityApplication Submit(
        Guid id,
        Guid communityId,
        Guid userId,
        string? message,
        int? generalTermsVersion,
        int? communityTermsVersion,
        DateTimeOffset now)
    {
        var application = new CommunityApplication(id, communityId, userId);
        application.Open(message, generalTermsVersion, communityTermsVersion, now, reopened: false);
        return application;
    }

    // A granted application of someone who is no longer a member: the same row, pending again.
    public void Reopen(string? message, int? generalTermsVersion, int? communityTermsVersion, DateTimeOffset now) =>
        Open(message, generalTermsVersion, communityTermsVersion, now, reopened: true);

    // MembershipCreated false: the user was a member already (added by an admin meanwhile); the application is closed.
    // Via: null for a grant; the admin command that made the user a member otherwise (ApplicationGrantVia).
    public void Grant(bool membershipCreated, DateTimeOffset now, string? via = null)
    {
        if (Status == ApplicationStatus.Granted)
        {
            return;
        }

        Status = ApplicationStatus.Granted;
        GrantedOn = now;
        Raise(new ApplicationGranted(Id, CommunityId, UserId, membershipCreated, via, now));
    }

    public void AdminsAlerted(DateTimeOffset now) => AdminsAlertedOn = now;

    private void Open(string? message, int? generalTermsVersion, int? communityTermsVersion, DateTimeOffset now, bool reopened)
    {
        Message = message;
        GeneralTermsVersion = generalTermsVersion;
        CommunityTermsVersion = communityTermsVersion;
        AppliedOn = now;
        Status = ApplicationStatus.Pending;
        GrantedOn = null;
        Raise(new ApplicationSubmitted(Id, CommunityId, UserId, reopened, now));
    }
}

public static class ApplicationGrantVia
{
    public const string AddMember = "AddMember";
    public const string SetRole = "SetRole";
}

public static class ApplicationErrors
{
    public static readonly Error MessageLength = Error.Validation(
        "Application.MessageLength",
        nameof(CommunityApplication.Message),
        $"The message must not be longer than {CommunityApplication.MessageMaxLength} characters.");

    public static readonly Error NotFound =
        Error.NotFound("Application.NotFound", "There is no such application to this community.");

    public static readonly Error ApplicantBanned =
        Error.Conflict("Application.ApplicantBanned", "The applicant's account is banned; the application cannot be granted.");

    public static readonly Error ApplicantDisabled =
        Error.Conflict("Application.ApplicantDisabled", "The applicant's account is disabled; the application cannot be granted.");

    public static readonly Error ApplicantUnconfirmed =
        Error.Conflict("Application.ApplicantUnconfirmed", "The applicant has not confirmed their email address; the application cannot be granted.");

    public static readonly Error ApplicantCannotAct =
        Error.Conflict("Application.ApplicantCannotAct", "The applicant's account cannot act (locked, or not taken over yet); the application cannot be granted.");
}
