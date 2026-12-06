using iPath.Application.Accounts;
using iPath.Application.Live;
using iPath.Domain.Accounts;
using iPath.Domain.ApiTokens;
using iPath.Domain.UploadLinks;
using iPath.Domain.Audit;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Content;
using iPath.Domain.Devices;
using iPath.Domain.EmailImport;
using iPath.Domain.ErrorLog;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using iPath.Domain.Mail;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using iPath.Domain.UserFeedback;
using iPath.Domain.Questionnaires;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Abstractions;

// No SaveChangesAsync: the transaction middleware saves after the handler returns. Accounts are changed through
// UserManager, whose store shares this unit of work.
public interface IAppDbContext
{
    DbSet<Community> Communities { get; }

    DbSet<CommunityMembership> CommunityMemberships { get; }

    DbSet<TermsVersion> TermsVersions { get; }

    DbSet<SystemSettings> SystemSettings { get; }

    DbSet<CommunityApplication> CommunityApplications { get; }

    DbSet<TermsAcceptance> TermsAcceptances { get; }

    DbSet<UserProfile> UserProfiles { get; }

    DbSet<Group> Groups { get; }

    DbSet<GroupMember> GroupMembers { get; }


    DbSet<Case> Cases { get; }

    DbSet<CaseDocument> CaseDocuments { get; }

    DbSet<CaseImage> CaseImages { get; }

    // STORE4: originals saved in the local spool that the upload job has not yet written to their storage profile.
    DbSet<PendingUpload> PendingUploads { get; }

    DbSet<EmailImportLog> EmailImportLogs { get; }

    DbSet<GroupCommunityLink> GroupCommunityLinks { get; }

    DbSet<Comment> Comments { get; }

    DbSet<QuestionnaireResponse> QuestionnaireResponses { get; }

    DbSet<CommentResponse> CommentResponses { get; }

    DbSet<Questionnaire> Questionnaires { get; }

    DbSet<QuestionnaireVersion> QuestionnaireVersions { get; }

    DbSet<CommunityQuestionnaireLink> CommunityQuestionnaireLinks { get; }

    DbSet<GroupQuestionnaireLink> GroupQuestionnaireLinks { get; }

    DbSet<CaseVisit> CaseVisits { get; }

    DbSet<CaseDocumentVisit> CaseDocumentVisits { get; }

    DbSet<Notification> Notifications { get; }

    DbSet<GroupSubscription> GroupSubscriptions { get; }

    // TASK1a: tasks asking one person to review a case or add its follow-up.
    DbSet<TaskAssignment> TaskAssignments { get; }

    DbSet<Feedback> Feedback { get; }

    DbSet<Device> Devices { get; }

    DbSet<ApiToken> ApiTokens { get; }

    DbSet<ApiTokenUsageDay> ApiTokenUsage { get; }

    DbSet<UploadLink> UploadLinks { get; }

    // ADMIN2FA1: the authenticator secret and recovery codes of a system admin.
    DbSet<UserTwoFactor> UserTwoFactors { get; }

    DbSet<News> News { get; }

    DbSet<Page> Pages { get; }

    DbSet<LegacyImportRun> LegacyImportRuns { get; }

    // Read-only: queued through ILegacyImportQueue; the job worker owns every later change.
    IQueryable<LegacyGroupImportJob> LegacyGroupImportJobs { get; }

    // Read-only: written by the import job only.
    IQueryable<LegacyImportLogLine> LegacyImportLogLines { get; }

    IQueryable<LegacyImportReviewItem> LegacyImportReviewItems { get; }

    // A re-import skips what was removed here (members and moderators are recorded by their commands).
    DbSet<LegacyRemoval> LegacyRemovals { get; }

    // Read-only: who has which global role, for lists; roles are changed through UserManager.
    IQueryable<IdentityUserRole<Guid>> UserRoles { get; }

    IQueryable<IdentityRole<Guid>> Roles { get; }

    // Read-only: account ids and user names, for names in lists. Nothing else of an account is reachable through this.
    IQueryable<UserNameRow> UserNames { get; }

    // Read-only: an account's external and legacy logins.
    IQueryable<IdentityUserLogin<Guid>> UserLogins { get; }

    // D1: failed sign-ins per network address (the per-address limit); failures only, swept daily.
    DbSet<SignInFailure> SignInFailures { get; }

    // Read-only: audit entries are written on save, mapped from the domain events (DomainEventMappings).
    IQueryable<AuditLogEntry> AuditLog { get; }

    // SIGNIN1: a sign-in or a failed sign-in of a known account has no entity that raises an event, so its one event is queued here and mapped to an audit
    // entry on the save (DomainEventMappings), like an event the legacy import records.
    void Record(IDomainEvent domainEvent);

    // ERRLOG1: read-only; the web host's error log writer is the only writer, and the daily cleanup the only deleter.
    IQueryable<ErrorLogEntry> ErrorLogEntries { get; }

    // Read-only: a handler queues a mail through IMailQueue; the job worker owns every later change.
    IQueryable<MailMessage> MailMessages { get; }

    // LIVE1: queued here, sent to the open streams only after the save that holds the change has committed (never when it fails or
    // rolls back). A change imported or written past the handlers raises nothing.
    void RaiseLive(LiveEvent liveEvent);
}
