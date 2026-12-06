using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Live;
using iPath.Domain.Accounts;
using iPath.Domain.Audit;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Content;
using iPath.Domain.ApiTokens;
using iPath.Domain.UploadLinks;
using iPath.Domain.Devices;
using iPath.Domain.EmailImport;
using iPath.Domain.ErrorLog;
using iPath.Domain.Groups;
using iPath.Domain.Jobs;
using iPath.Domain.LegacyImport;
using iPath.Domain.Mail;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using iPath.Domain.UserFeedback;
using iPath.Domain.Questionnaires;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Files.Drive;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Notifications;
using iPath.Infrastructure.Push;
using iPath.Infrastructure.Persistence.Configurations;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace iPath.Infrastructure.Persistence;

// On every save, before anything is written: the domain events of the tracked entities become audit entries
// (DomainEventMappings) and the audit fields are stamped. All of it, together with any new job rows, is written by
// the one SaveChanges, so it commits or rolls back as one. Only after that commit are the job workers woken.
// Identity's tables live here too, so an account change and its audit entries and mails share that one save.
// After a committed save the files of deleted image rows are deleted (imageFiles; absent in design-time and test
// contexts that never delete images). New notification rows are signalled to their owners' live streams after the commit
// too (notifications; absent in design-time and test contexts).
public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    IOperationClock clock,
    ICurrentUser currentUser,
    ProvenAccount provenAccount,
    JobWakeUp jobWakeUp,
    ImageFileCleanup? imageFiles = null,
    PendingBlobs? pendingBlobs = null,
    NotificationBroadcaster? notifications = null,
    LiveEventDispatcher? liveEvents = null,
    StorageProfileCatalog? storageProfiles = null,
    PushDispatcher? push = null) : IdentityDbContext<User, IdentityRole<Guid>, Guid>(options), IAppDbContext, IDataProtectionKeyContext
{
    public DbSet<Community> Communities => Set<Community>();

    public DbSet<CommunityMembership> CommunityMemberships => Set<CommunityMembership>();

    public DbSet<TermsVersion> TermsVersions => Set<TermsVersion>();

    public DbSet<SystemSettings> SystemSettings => Set<SystemSettings>();

    public DbSet<CommunityApplication> CommunityApplications => Set<CommunityApplication>();

    public DbSet<TermsAcceptance> TermsAcceptances => Set<TermsAcceptance>();

    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();

    public DbSet<Group> Groups => Set<Group>();

    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();


    public DbSet<Case> Cases => Set<Case>();

    public DbSet<CaseDocument> CaseDocuments => Set<CaseDocument>();

    public DbSet<CaseImage> CaseImages => Set<CaseImage>();

    public DbSet<PendingUpload> PendingUploads => Set<PendingUpload>();

    public DbSet<EmailImportLog> EmailImportLogs => Set<EmailImportLog>();

    public DbSet<GroupCommunityLink> GroupCommunityLinks => Set<GroupCommunityLink>();

    public DbSet<Comment> Comments => Set<Comment>();

    public DbSet<QuestionnaireResponse> QuestionnaireResponses => Set<QuestionnaireResponse>();

    public DbSet<CommentResponse> CommentResponses => Set<CommentResponse>();

    public DbSet<Questionnaire> Questionnaires => Set<Questionnaire>();

    public DbSet<QuestionnaireVersion> QuestionnaireVersions => Set<QuestionnaireVersion>();

    public DbSet<CommunityQuestionnaireLink> CommunityQuestionnaireLinks => Set<CommunityQuestionnaireLink>();

    public DbSet<GroupQuestionnaireLink> GroupQuestionnaireLinks => Set<GroupQuestionnaireLink>();

    public DbSet<CaseVisit> CaseVisits => Set<CaseVisit>();

    public DbSet<CaseDocumentVisit> CaseDocumentVisits => Set<CaseDocumentVisit>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<GroupSubscription> GroupSubscriptions => Set<GroupSubscription>();

    public DbSet<TaskAssignment> TaskAssignments => Set<TaskAssignment>();

    public DbSet<Feedback> Feedback => Set<Feedback>();

    public DbSet<Device> Devices => Set<Device>();

    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();

    public DbSet<ApiTokenUsageDay> ApiTokenUsage => Set<ApiTokenUsageDay>();

    public DbSet<UploadLink> UploadLinks => Set<UploadLink>();

    public DbSet<UserTwoFactor> UserTwoFactors => Set<UserTwoFactor>();

    public DbSet<News> News => Set<News>();

    public DbSet<Page> Pages => Set<Page>();

    public DbSet<LegacyImportRun> LegacyImportRuns => Set<LegacyImportRun>();

    public DbSet<LegacyGroupImportJob> LegacyGroupImportJobs => Set<LegacyGroupImportJob>();

    public DbSet<LegacyImportLogLine> LegacyImportLogLines => Set<LegacyImportLogLine>();

    public DbSet<LegacyImportReviewItem> LegacyImportReviewItems => Set<LegacyImportReviewItem>();

    public DbSet<LegacyRemoval> LegacyRemovals => Set<LegacyRemoval>();

    IQueryable<LegacyGroupImportJob> IAppDbContext.LegacyGroupImportJobs => LegacyGroupImportJobs.AsNoTracking();

    IQueryable<LegacyImportLogLine> IAppDbContext.LegacyImportLogLines => LegacyImportLogLines.AsNoTracking();

    IQueryable<LegacyImportReviewItem> IAppDbContext.LegacyImportReviewItems => LegacyImportReviewItems.AsNoTracking();

    IQueryable<UserNameRow> IAppDbContext.UserNames => Users.AsNoTracking().Select(u => new UserNameRow { Id = u.Id, UserName = u.UserName });

    IQueryable<IdentityUserRole<Guid>> IAppDbContext.UserRoles => UserRoles.AsNoTracking();

    IQueryable<IdentityUserLogin<Guid>> IAppDbContext.UserLogins => UserLogins.AsNoTracking();

    IQueryable<IdentityRole<Guid>> IAppDbContext.Roles => Roles.AsNoTracking();

    public DbSet<SignInFailure> SignInFailures => Set<SignInFailure>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public IQueryable<AuditLogEntry> AuditLog => Set<AuditLogEntry>().AsNoTracking();

    // ERRLOG1: written by the error log writer only (ErrorLogRecorder); the page reads it through IAppDbContext.
    public DbSet<ErrorLogEntry> ErrorLogEntries => Set<ErrorLogEntry>();

    IQueryable<ErrorLogEntry> IAppDbContext.ErrorLogEntries => ErrorLogEntries.AsNoTracking();

    // Writable for infrastructure (mail queue, job worker); handlers see the read-only IAppDbContext view.
    public DbSet<MailMessage> MailMessages => Set<MailMessage>();

    IQueryable<MailMessage> IAppDbContext.MailMessages => MailMessages.AsNoTracking();

    private readonly List<IDomainEvent> _recordedEvents = [];

    private readonly List<LiveEvent> _pendingLive = [];

    // Queued until the save that holds the change has committed; a failed save drops them (SaveChangesAsync).
    public void RaiseLive(LiveEvent liveEvent) => _pendingLive.Add(liveEvent);

    // For maintenance code that changes rows in bulk past the change tracker (the legacy import): its one event is
    // mapped to audit entries on the next save like any entity's.
    internal void Record(IDomainEvent domainEvent) => _recordedEvents.Add(domainEvent);

    // Off for the legacy import's own removals (a row deleted in legacy): those are not removals made in iPath.
    internal bool RecordsLegacyRemovals { get; set; } = true;

    // UPLINK1: a case that leaves the live set (removed, trashed, deleted: by a person, the import's re-run or the daily sweep) takes its upload links with it in the same save, so
    // undoing the cause later (a restored case, a re-run of the import) never revives one. the import owner's condition: a case that comes back has no link.
    private List<Guid> CasesLeavingTheLiveSet() =>
        ChangeTracker.Entries<Case>()
            .Where(e => e.State == EntityState.Deleted
                || (e.State == EntityState.Modified
                    && ((e.Entity.State == CaseState.Removed && e.Property(nameof(Case.State)).OriginalValue is CaseState before && before != CaseState.Removed)
                        || (e.Entity.TrashedOn != null && e.Property(nameof(Case.TrashedOn)).OriginalValue is null))))
            .Select(e => e.Entity.Id)
            .ToList();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (CasesLeavingTheLiveSet() is { Count: > 0 } leaving)
        {
            UploadLinks.RemoveRange(UploadLinks.Where(l => leaving.Contains(l.CaseId)).ToList());
        }

        var queuedJobTypes = PrepareSave();
        AddCaseJsonChanges(commentCases: null);
        var added = AddedNotifications();
        var removedDevices = RemovedDevices();
        var settingsChanged = SettingsAreChanging();
        int written;
        try
        {
            written = base.SaveChanges(acceptAllChangesOnSuccess);
        }
        catch
        {
            _pendingLive.Clear();
            throw;
        }

        WakeUpJobWorkers(queuedJobTypes);
        SignalNotifications(added);
        SendPushes(added);
        CloseDeviceStreams(removedDevices);
        _pendingLive.Clear();
        InvalidateStorageProfiles(settingsChanged);
        return written;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (CasesLeavingTheLiveSet() is { Count: > 0 } leaving)
        {
            UploadLinks.RemoveRange(await UploadLinks.Where(l => leaving.Contains(l.CaseId)).ToListAsync(cancellationToken));
        }

        var queuedJobTypes = PrepareSave();
        AddCaseJsonChanges(await CaseOfEditedCommentFormsAsync(cancellationToken));
        var added = AddedNotifications();
        var removedDevices = RemovedDevices();
        var deletedImages = ChangeTracker.Entries<CaseImage>().Where(e => e.State == EntityState.Deleted).Select(e => e.Entity).ToList();
        var settingsChanged = SettingsAreChanging();
        int written;
        try
        {
            written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch
        {
            _pendingLive.Clear();
            if (pendingBlobs is not null && Database.CurrentTransaction is null)
            {
                // The rows of the blobs written for this save never arrive (CE1 fix round): the blobs go with them.
                await pendingBlobs.DeleteAllAsync();
            }

            throw;
        }

        if (Database.CurrentTransaction is null)
        {
            pendingBlobs?.Forget();
        }

        WakeUpJobWorkers(queuedJobTypes);
        SignalNotifications(added);
        SendPushes(added);
        CloseDeviceStreams(removedDevices);
        SendLiveEvents();
        InvalidateStorageProfiles(settingsChanged);

        // Inside a transaction opened by someone else the delete is not committed yet, so the files stay (an orphan at
        // worst). Only the async save deletes files; nothing deletes image rows through the synchronous one.
        if (deletedImages.Count > 0 && imageFiles is not null && Database.CurrentTransaction is null)
        {
            await imageFiles.DeleteAsync(deletedImages, CancellationToken.None);
        }

        return written;
    }

    // STORE3: a case.json of a profile that keeps one is out of date once anything about the case changed: one queue row per case and save, in the same save.
    // Nothing is written while no profile keeps a case.json. The cases are those of the changed case, its files and images, comments, forms, responses and tasks.
    private bool KeepsCaseJson() => storageProfiles is { MayKeepCaseJson: true };

    private static bool IsChanged(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted;

    // The form answers of a comment that changed without the comment itself: their case is read (CommentResponse has no case column).
    private async Task<Dictionary<Guid, Guid>?> CaseOfEditedCommentFormsAsync(CancellationToken ct)
    {
        if (!KeepsCaseJson())
        {
            return null;
        }

        var commentIds = ChangeTracker.Entries<CommentResponse>().Where(IsChanged).Select(e => e.Entity.CommentId).Distinct().ToList();
        return commentIds.Count == 0
            ? null
            : await Comments.AsNoTracking().Where(c => commentIds.Contains(c.Id)).Select(c => new { c.Id, c.CaseId }).ToDictionaryAsync(c => c.Id, c => c.CaseId, ct);
    }

    private void AddCaseJsonChanges(Dictionary<Guid, Guid>? commentCases)
    {
        if (!KeepsCaseJson())
        {
            return;
        }

        var caseIds = new HashSet<Guid>();
        foreach (var entry in ChangeTracker.Entries().Where(IsChanged))
        {
            switch (entry.Entity)
            {
                case Case c:
                    caseIds.Add(c.Id);
                    break;
                case CaseDocument d:
                    caseIds.Add(d.CaseId);
                    break;
                case CaseImage i:
                    caseIds.Add(i.CaseId);
                    break;
                case Comment m:
                    caseIds.Add(m.CaseId);
                    break;
                case QuestionnaireResponse r:
                    caseIds.Add(r.CaseId);
                    break;
                case TaskAssignment t:
                    caseIds.Add(t.CaseId);
                    break;
                case CommentResponse f when commentCases is not null && commentCases.TryGetValue(f.CommentId, out var caseId):
                    caseIds.Add(caseId);
                    break;
            }
        }

        var now = clock.UtcNow;
        foreach (var caseId in caseIds)
        {
            Set<CaseJsonChange>().Add(new CaseJsonChange { Id = Guid.CreateVersion7(), CaseId = caseId, ChangedOn = now });
        }
    }

    // STORE1: the storage profiles are part of the settings row; after a committed save of it the next call of BlobStorage reads the profiles again.
    // PUSH1: so are the push settings; the cached state is dropped after the commit.
    private bool SettingsAreChanging() => (storageProfiles is not null || push is not null) && ChangeTracker.Entries<SystemSettings>().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);

    private void InvalidateStorageProfiles(bool settingsChanged)
    {
        if (settingsChanged)
        {
            storageProfiles?.Invalidate();
            push?.Invalidate();
        }
    }

    // PUSH1: a bell row that committed becomes, at most, one content-free push per active phone of its owner. Inside a transaction opened by someone else nothing is
    // committed yet and nothing is sent (a lost push is fine; a rolled-back row sends none). Returns at once: the work runs apart from the save and never fails it.
    private void SendPushes(List<(Guid OwnerId, NotificationSignal Signal)> added)
    {
        if (added.Count > 0 && push is not null && Database.CurrentTransaction is null)
        {
            push.Enqueue(added.Select(a => new PushItem(a.OwnerId, a.Signal.Id, a.Signal.Kind)).ToList());
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite has no timestamp type, and EF Core cannot compare or order DateTimeOffset stored as text.
        // Stored as a ticks-based integer it can; all values are UTC, so integer order is time order.
        if (Database.IsSqlite())
        {
            configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        }
    }

    // Identity's model first, then iPath's changes to it, then everything else.
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        IdentityModel.Configure(modelBuilder, snakeCase: Database.IsNpgsql());
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }

    private string ActingUserId => provenAccount.AccountId?.ToString() ?? currentUser.UserId;

    private List<Type> PrepareSave()
    {
        AddLegacyRemovals();
        AddAuditEntries();
        StampAuditFields();
        RotateConcurrencyStamps();
        var queued = ChangeTracker.Entries<Job>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity.GetType())
            .Distinct()
            .ToList();

        // A saved settings change (a resumed pause, a new outgoing server) is a reason for the mail worker to look again.
        if (!queued.Contains(typeof(MailMessage)) && ChangeTracker.Entries<SystemSettings>().Any(e => e.State is EntityState.Added or EntityState.Modified))
        {
            queued.Add(typeof(MailMessage));
        }

        return queued;
    }

    // Inside a transaction opened by someone else the rows are not committed yet; the workers' poll finds them.
    private void WakeUpJobWorkers(List<Type> queuedJobTypes)
    {
        if (queuedJobTypes.Count > 0 && Database.CurrentTransaction is null)
        {
            jobWakeUp.WakeUp(queuedJobTypes);
        }
    }

    // Only a save that committed on its own sends them (inside a transaction opened by someone else nothing is committed yet, so the
    // events are dropped, like the notification signals: the poll and the next load find the change).
    private void SendLiveEvents()
    {
        if (_pendingLive.Count == 0)
        {
            return;
        }

        var raised = _pendingLive.ToList();
        _pendingLive.Clear();
        if (liveEvents is not null && Database.CurrentTransaction is null)
        {
            liveEvents.Enqueue(raised);
        }
    }

    // Read before the save: afterwards the rows are no longer Added.
    private List<(Guid OwnerId, NotificationSignal Signal)> AddedNotifications() =>
        notifications is null
            ? []
            : ChangeTracker.Entries<Notification>()
                .Where(e => e.State == EntityState.Added)
                .Select(e => (e.Entity.OwnerId, new NotificationSignal(e.Entity.Id, e.Entity.Kind)))
                .ToList();

    // MOB1: a removed device (by its owner, a password reset, the break-glass reset) loses its open live stream at once, whoever removed it. Read
    // before the save, like the notifications.
    private List<(Guid AccountId, Guid DeviceId)> RemovedDevices() =>
        notifications is null
            ? []
            : ChangeTracker.Entries<Device>()
                .Where(e => e.State == EntityState.Modified && e.Entity.RemovedOn is not null && e.Property(nameof(Device.RemovedOn)).OriginalValue is null)
                .Select(e => (e.Entity.AccountId, e.Entity.Id))
                .ToList();

    private void CloseDeviceStreams(List<(Guid AccountId, Guid DeviceId)> removed)
    {
        if (removed.Count == 0 || Database.CurrentTransaction is not null)
        {
            return;
        }

        foreach (var (accountId, deviceId) in removed)
        {
            notifications!.CloseSource(accountId, deviceId);
        }
    }

    // Inside a transaction opened by someone else the rows are not committed yet, so nothing is signalled (the poll finds them).
    private void SignalNotifications(List<(Guid OwnerId, NotificationSignal Signal)> added)
    {
        if (added.Count > 0 && Database.CurrentTransaction is null)
        {
            notifications!.Publish(added);
        }
    }

    // Comments and documents the legacy import wrote stay removed on a re-import (P1b fix round, decision 1), whichever
    // command removes them. Members and moderators are recorded by their commands, which know the legacy user.
    private void AddLegacyRemovals()
    {
        if (!RecordsLegacyRemovals)
        {
            return;
        }

        var removed = ChangeTracker.Entries<Comment>()
            .Where(e => e.State == EntityState.Deleted && e.Entity.LegacyId is not null)
            .Select(e => (Kind: LegacyRemovalKind.Comment, LegacyId: e.Entity.LegacyId!.Value))
            .Concat(ChangeTracker.Entries<Comment>()
                .Where(e => e.State == EntityState.Modified && e.Entity.LegacyId is not null && e.Entity.IsRemoved && e.Property(nameof(Comment.RemovedOn)).OriginalValue is null)
                .Select(e => (Kind: LegacyRemovalKind.Comment, LegacyId: e.Entity.LegacyId!.Value)))
            .Concat(ChangeTracker.Entries<CaseDocument>()
                .Where(e => e.State == EntityState.Deleted && e.Entity.LegacyId is not null)
                .Select(e => (Kind: LegacyRemovalKind.Document, LegacyId: e.Entity.LegacyId!.Value)))
            .ToList();
        foreach (var (kind, legacyId) in removed)
        {
            LegacyRemovals.Add(LegacyRemoval.OfContent(Guid.CreateVersion7(clock.UtcNow), kind, legacyId));
        }
    }

    // MOB1, TOKEN1: what a paired device or an API token did is audited as the account with the credential's id in the payload, so after a leaked
    // token the entries it made can be told apart. A token adds its name as well.
    private IEnumerable<AuditLogEntry> WithCredential(IEnumerable<AuditLogEntry> entries)
    {
        var deviceId = currentUser.DeviceId;
        var tokenId = currentUser.ApiTokenId;
        var linkId = currentUser.UploadLinkId;
        if (deviceId is null && tokenId is null && linkId is null)
        {
            return entries;
        }

        return entries.Select(e =>
        {
            var payload = System.Text.Json.Nodes.JsonNode.Parse(e.Payload)?.AsObject() ?? [];
            if (deviceId is { } device)
            {
                payload["deviceId"] = device;
            }

            if (tokenId is { } token)
            {
                payload["apiTokenId"] = token;
                payload["apiTokenName"] = currentUser.ApiTokenName;
            }

            // UPLINK1: what an upload link did is the creator's own entry "via upload link", with the link's id (never the ticket).
            if (linkId is { } link)
            {
                payload["via"] = "upload link";
                payload["uploadLinkId"] = link;
            }

            return new AuditLogEntry(e.Id, e.OccurredOn, e.UserId, e.Action, e.ObjectType, e.ObjectId, payload.ToJsonString());
        }).ToList();
    }

    private void AddAuditEntries()
    {
        var sources = ChangeTracker.Entries<IHasDomainEvents>()
            .Select(e => e.Entity)
            .Where(e => e.DomainEvents.Count > 0)
            .ToList();
        foreach (var source in sources)
        {
            foreach (var domainEvent in source.DomainEvents)
            {
                Set<AuditLogEntry>().AddRange(WithCredential(DomainEventMappings.ToAuditEntries(domainEvent, ActingUserId)));
            }

            source.ClearDomainEvents();
        }

        foreach (var domainEvent in _recordedEvents)
        {
            Set<AuditLogEntry>().AddRange(WithCredential(DomainEventMappings.ToAuditEntries(domainEvent, ActingUserId)));
        }

        _recordedEvents.Clear();
    }

    // Identity rotates the stamp only in its own UpdateAsync; a change made through a domain method (reactivate, and
    // later ban) must also make a concurrent save of the same account fail instead of silently overwriting it.
    private void RotateConcurrencyStamps()
    {
        foreach (var entry in ChangeTracker.Entries<User>().Where(e => e.State == EntityState.Modified))
        {
            entry.Entity.ConcurrencyStamp = Guid.NewGuid().ToString();
        }
    }

    private void StampAuditFields()
    {
        foreach (var entry in ChangeTracker.Entries<IAuditable>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Property(nameof(IAuditable.CreatedOn)).CurrentValue = clock.UtcNow;
                entry.Property(nameof(IAuditable.CreatedBy)).CurrentValue = ActingUserId;
            }

            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Property(nameof(IAuditable.ModifiedOn)).CurrentValue = clock.UtcNow;
                entry.Property(nameof(IAuditable.ModifiedBy)).CurrentValue = ActingUserId;
            }

            if (entry.State == EntityState.Modified)
            {
                entry.Property(nameof(IAuditable.CreatedOn)).IsModified = false;
                entry.Property(nameof(IAuditable.CreatedBy)).IsModified = false;
            }
        }
    }
}
