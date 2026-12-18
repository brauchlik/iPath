using System.Text.Json;
using iPath.Domain.Accounts;
using iPath.Domain.ApiTokens;
using iPath.Domain.Audit;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Content;
using iPath.Domain.Devices;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using iPath.Domain.Questionnaires;
using iPath.Domain.TaskAssignments;
using iPath.Domain.UploadLinks;

namespace iPath.Application.Audit;

// The only place that decides which domain events become audit entries, and what each entry records: who (the acting
// user), what (the action), and the old and new values the audit needs, nothing more. Unmapped events stay internal.
// The entries are written on save, in the same transaction as the change that raised the events.
public static class DomainEventMappings
{
    public const string UserObjectType = "User";
    public const string DeviceObjectType = "Device";
    public const string ApiTokenObjectType = "ApiToken";
    public const string UploadLinkObjectType = "UploadLink";
    public const string CommunityObjectType = "Community";
    public const string TermsObjectType = "Terms";
    public const string SettingsObjectType = "SystemSettings";
    public const string LegacyImportObjectType = "LegacyUserImport";
    public const string GroupObjectType = "Group";
    public const string CaseObjectType = "Case";
    public const string TaskObjectType = "Task";
    public const string LegacyGroupImportObjectType = "LegacyGroupImport";
    public const string QuestionnaireObjectType = "Questionnaire";
    public const string LegacyStructureImportObjectType = "LegacyStructureImport";
    public const string NewsObjectType = "News";
    public const string PageObjectType = "Page";
    public const string SignInObjectType = "SignIn";
    public const string SignedInAction = "SignedIn";
    public const string SignInFailedAction = "SignInFailed";
    public const string HiddenOpinionsRevealedAction = "HiddenOpinionsRevealed";

    // Long texts of a community edit: the entry says that they changed, not what they say (the community has them).
    // Text and addresses: the audit says that they changed, never what they are.
    private static readonly HashSet<string> TextFields = [nameof(Community.Description), nameof(Community.PortalText), nameof(Community.ApplicationAlertAddress)];

    public static IEnumerable<AuditLogEntry> ToAuditEntries(IDomainEvent domainEvent, string userId) => domainEvent switch
    {
        NewsChanged e => [Audit(userId, e.OccurredOn, e.Action, NewsObjectType, e.NewsId, new { e.Title })],
        PageChanged e => [Audit(userId, e.OccurredOn, e.Action, PageObjectType, e.PageId, new { e.Name })],
        CommunityCreated e => [Audit(userId, e.OccurredOn, "Created", CommunityObjectType, e.CommunityId, new { e.Name, e.Slug })],
        CommunityEdited e => [Audit(userId, e.OccurredOn, "Edited", CommunityObjectType, e.CommunityId, new { Changes = Changes(e.Changes) })],
        CommunityCommentTypeChanged e => [Audit(userId, e.OccurredOn, "CommentTypeChanged", CommunityObjectType, e.CommunityId, new { Type = e.Type.ToString(), e.Active })],
        CommunityMorphologyChanged e => [Audit(userId, e.OccurredOn, "MorphologyChanged", CommunityObjectType, e.CommunityId, new { Type = e.Type.ToString(), e.On })],
        CommunityValueSetChanged e => [Audit(userId, e.OccurredOn, "ValueSetChanged", CommunityObjectType, e.CommunityId, new { Kind = e.Kind.ToString(), e.ValueSet })],
        GroupMorphologyChanged e => [Audit(userId, e.OccurredOn, "MorphologyChanged", GroupObjectType, e.GroupId, new { Type = e.Type.ToString(), e.On })],
        GroupValueSetChanged e => [Audit(userId, e.OccurredOn, "ValueSetChanged", GroupObjectType, e.GroupId, new { Kind = e.Kind.ToString(), e.ValueSet })],
        GroupCommentTypeChanged e => [Audit(userId, e.OccurredOn, "CommentTypeChanged", GroupObjectType, e.GroupId, new { Type = e.Type.ToString(), e.Active })],
        CommentRemoved e => [Audit(userId, e.OccurredOn, "CommentRemoved", CaseObjectType, e.CaseId, new { e.CommentId, RemovedBy = e.RemovedBy.ToString() })],
        CommunityGeneralFormChanged e => [Audit(userId, e.OccurredOn, "GeneralFormChanged", CommunityObjectType, e.CommunityId, new { e.Old, e.New })],
        CommunityQuestionnaireLinksChanged e => [Audit(userId, e.OccurredOn, "QuestionnaireLinksChanged", CommunityObjectType, e.CommunityId, new { Usage = e.Usage.ToString(), e.QuestionnaireIds })],
        CommunityQuestionnaireTextChanged e => [Audit(userId, e.OccurredOn, "QuestionnaireTextChanged", CommunityObjectType, e.CommunityId, new { e.QuestionnaireId, TextMode = e.TextMode?.ToString(), e.TemplateLanguages })],
        GroupQuestionnaireLinksChanged e => [Audit(userId, e.OccurredOn, "QuestionnaireLinksChanged", GroupObjectType, e.GroupId, new { Usage = e.Usage.ToString(), e.QuestionnaireIds })],
        MemberAdded e => [Audit(userId, e.OccurredOn, "MemberAdded", CommunityObjectType, e.CommunityId, new { e.UserId, Role = e.Role.ToString() })],
        MemberLookupFailed e => [Audit(userId, e.OccurredOn, "MemberLookupFailed", CommunityObjectType, e.CommunityId, new { e.AddressHash })],
        MemberRemoved e => [Audit(userId, e.OccurredOn, "MemberRemoved", CommunityObjectType, e.CommunityId, new { e.UserId, Role = e.Role.ToString() })],
        MemberRoleChanged e when e.NewRole == CommunityRole.Admin || e.OldRole == CommunityRole.Admin => [Audit(
            userId,
            e.OccurredOn,
            e.NewRole == CommunityRole.Admin ? "CommunityAdminAppointed" : "CommunityAdminRemoved",
            CommunityObjectType,
            e.CommunityId,
            new { e.UserId, OldRole = e.OldRole.ToString(), NewRole = e.NewRole.ToString() })],
        MemberRoleChanged => [],
        MemberBanned e => [Audit(userId, e.OccurredOn, "MemberBanned", CommunityObjectType, e.CommunityId, new { e.UserId })],
        MemberBanReasonChanged e => [Audit(userId, e.OccurredOn, "BanReasonChanged", CommunityObjectType, e.CommunityId, new { e.UserId })],
        MemberUnbanned e => [Audit(userId, e.OccurredOn, "MemberUnbanned", CommunityObjectType, e.CommunityId, new { e.UserId })],
        TermsVersionCreated e => [Audit(
            userId,
            e.OccurredOn,
            "TermsVersionCreated",
            e.CommunityId is null ? TermsObjectType : CommunityObjectType,
            e.CommunityId ?? e.TermsVersionId,
            new { e.TermsVersionId, e.Version })],
        // Who granted is the entry's user; the applicant and the message stay with the application.
        ApplicationSubmitted e => [Audit(
            userId,
            e.OccurredOn,
            "ApplicationSubmitted",
            CommunityObjectType,
            e.CommunityId,
            new { e.ApplicationId, e.UserId, e.Reopened })],
        ApplicationGranted e => [Audit(
            userId,
            e.OccurredOn,
            "ApplicationGranted",
            CommunityObjectType,
            e.CommunityId,
            new { e.ApplicationId, e.UserId, e.MembershipCreated, e.Via })],
        TermsAccepted e => [Audit(
            userId,
            e.OccurredOn,
            "TermsAccepted",
            UserObjectType,
            e.UserId,
            new { e.TermsVersionId, Scope = e.CommunityId is null ? "General" : "Community", e.CommunityId, e.Version })],
        StorageProfileChanged e => [Audit(userId, e.OccurredOn, "StorageProfileChanged", SettingsObjectType, SystemSettings.SingletonId, new { e.ProfileId, e.Type, e.Action, e.Fields, e.SecretChanged })],
        MailboxChanged e => [Audit(userId, e.OccurredOn, "MailboxChanged", SettingsObjectType, SystemSettings.SingletonId, new { e.MailboxId, e.Action, e.Fields, e.PasswordChanged })],
        StorageDefaultChanged e => [Audit(userId, e.OccurredOn, "StorageDefaultChanged", SettingsObjectType, SystemSettings.SingletonId, new { e.OldProfile, e.NewProfile })],
        SystemSettingsChanged e => [Audit(userId, e.OccurredOn, "SettingsChanged", SettingsObjectType, SystemSettings.SingletonId, new { e.Fields, e.ReadOnly })],
        MailSettingsChanged e => [Audit(userId, e.OccurredOn, "MailSettingsChanged", SettingsObjectType, SystemSettings.SingletonId, new { e.Fields, e.OldHost, e.NewHost })],
        PushSettingsChanged e => [Audit(userId, e.OccurredOn, "PushSettingsChanged", SettingsObjectType, SystemSettings.SingletonId, new { e.Fields, e.Enabled })],
        SignInProviderChanged e => [Audit(userId, e.OccurredOn, "SignInProviderChanged", SettingsObjectType, SystemSettings.SingletonId, new { e.Provider, e.Fields, e.Enabled })],
        MailSendingPaused e => [Audit(userId, e.OccurredOn, "MailSendingPaused", SettingsObjectType, SystemSettings.SingletonId, new { })],
        MailSendingResumed e => [Audit(userId, e.OccurredOn, "MailSendingResumed", SettingsObjectType, SystemSettings.SingletonId, new { })],
        DefaultCommunityChanged e => [Audit(
            userId,
            e.OccurredOn,
            "DefaultCommunityChanged",
            SettingsObjectType,
            SystemSettings.SingletonId,
            new { Old = e.OldCommunityId, New = e.NewCommunityId })],
        GroupCreated e => [Audit(
            userId,
            e.OccurredOn,
            "Created",
            GroupObjectType,
            e.GroupId,
            new { e.CommunityId, e.Name, MembershipMode = e.MembershipMode.ToString() })],
        GroupRenamed e => [Audit(userId, e.OccurredOn, "Renamed", GroupObjectType, e.GroupId, new { e.Old, e.New })],
        GroupDescriptionChanged e => [Audit(userId, e.OccurredOn, "DescriptionChanged", GroupObjectType, e.GroupId, new { })],
        GroupCaseTemplateChanged e => [Audit(userId, e.OccurredOn, "CaseTemplateChanged", GroupObjectType, e.GroupId, new { })],
        GroupBlindOpinionsChanged e => [Audit(userId, e.OccurredOn, "BlindOpinionsChanged", GroupObjectType, e.GroupId, new { Old = e.Old.ToString(), New = e.New.ToString() })],
        GroupCaseAssistChanged e => [Audit(userId, e.OccurredOn, "CaseAssistChanged", GroupObjectType, e.GroupId, new { e.On, e.Model })],
        CommunitySlideScanSwitchedOn e => [Audit(userId, e.OccurredOn, "SlideScanSwitchedOn", CommunityObjectType, e.CommunityId, new { e.Via, e.Operator })],
        GroupCaseFieldChanged e => [Audit(userId, e.OccurredOn, "CaseFieldChanged", GroupObjectType, e.GroupId, new { e.Field, e.Old, e.New })],
        GroupSlideScanChanged e => [Audit(userId, e.OccurredOn, "SlideScanChanged", GroupObjectType, e.GroupId, new { e.Old, e.New })],
        GroupTaskSettingsChanged e => [Audit(userId, e.OccurredOn, "TaskSettingsChanged", GroupObjectType, e.GroupId, new { Strategy = e.Strategy?.ToString(), e.TimeoutHours, e.MaxAttempts })],
        CommunityTaskSettingsChanged e => [Audit(userId, e.OccurredOn, "TaskSettingsChanged", CommunityObjectType, e.CommunityId, new { Strategy = e.Strategy?.ToString(), e.TimeoutHours, e.MaxAttempts })],
        // Ids, states and the kind of the change only: a note or a reason stays on the task row.
        TaskCreated e => [Audit(userId, e.OccurredOn, "Created", TaskObjectType, e.TaskId, new { e.CaseId, Type = e.Type.ToString(), Mode = e.Mode.ToString(), State = e.State.ToString(), e.AssigneeId, e.AssignerId })],
        TaskStateChanged e => [Audit(userId, e.OccurredOn, e.Action.ToString(), TaskObjectType, e.TaskId, new { e.CaseId, State = e.State.ToString(), e.ActorId })],
        GroupCaseTypesChanged e => [Audit(userId, e.OccurredOn, "CaseTypesChanged", GroupObjectType, e.GroupId, new { e.Count })],
        GroupMemberAdded e => [Audit(userId, e.OccurredOn, "MemberAdded", GroupObjectType, e.GroupId, new { e.UserId })],
        GroupMemberRemoved e => [Audit(userId, e.OccurredOn, "MemberRemoved", GroupObjectType, e.GroupId, new { e.UserId })],
        GroupMemberBanned e => [Audit(userId, e.OccurredOn, "MemberBanned", GroupObjectType, e.GroupId, new { e.UserId })],
        GroupMemberBanReasonChanged e => [Audit(userId, e.OccurredOn, "BanReasonChanged", GroupObjectType, e.GroupId, new { e.UserId })],
        GroupMemberUnbanned e => [Audit(userId, e.OccurredOn, "MemberUnbanned", GroupObjectType, e.GroupId, new { e.UserId })],
        GroupConsultantChanged e => [Audit(userId, e.OccurredOn, "ConsultantChanged", GroupObjectType, e.GroupId, new { e.UserId, e.Consultant })],
        GroupModeratorAssigned e => [Audit(userId, e.OccurredOn, "ModeratorAssigned", GroupObjectType, e.GroupId, new { e.UserId })],
        GroupModeratorUnassigned e => [Audit(userId, e.OccurredOn, "ModeratorUnassigned", GroupObjectType, e.GroupId, new { e.UserId })],
        // Titles, texts and the removal reason are case content (possibly medical); the audit records ids and states only,
        // and whether a reason was given (it stays on the case row).
        CaseCreated e => [Audit(userId, e.OccurredOn, "Created", CaseObjectType, e.CaseId, new { e.GroupId, e.OwnerId })],
        CaseStateChanged e => [Audit(
            userId,
            e.OccurredOn,
            "StateChanged",
            CaseObjectType,
            e.CaseId,
            new { Old = e.OldState.ToString(), New = e.NewState.ToString(), ReasonGiven = e.Reason is not null })],
        CaseEdited e => [Audit(userId, e.OccurredOn, "Edited", CaseObjectType, e.CaseId, e.BlindOpinions is { } blind ? (object)new { e.Fields, BlindOpinions = blind } : new { e.Fields })],
        CaseResponseSaved e => [Audit(userId, e.OccurredOn, "ResponseSaved", CaseObjectType, e.CaseId, new { e.QuestionnaireId, e.VersionNumber })],
        CaseResponseRemoved e => [Audit(userId, e.OccurredOn, "ResponseRemoved", CaseObjectType, e.CaseId, new { e.QuestionnaireId })],
        CaseDiscarded e => [Audit(userId, e.OccurredOn, "Discarded", CaseObjectType, e.CaseId, new { e.GroupId, e.ImageCount })],
        CaseImageAdded e => [Audit(userId, e.OccurredOn, "ImageAdded", CaseObjectType, e.CaseId, new { e.ImageId })],
        CaseImageRemoved e => [Audit(userId, e.OccurredOn, "ImageRemoved", CaseObjectType, e.CaseId, new { e.ImageId })],
        CaseFolderAdded e => [Audit(userId, e.OccurredOn, "FolderAdded", CaseObjectType, e.CaseId, new { e.FolderId })],
        CaseFolderRemoved e => [Audit(userId, e.OccurredOn, "FolderRemoved", CaseObjectType, e.CaseId, new { e.FolderId })],
        DocumentReclassified e => [Audit(userId, e.OccurredOn, "DocumentReclassified", CaseObjectType, e.CaseId, new { e.DocumentId, From = e.From.ToString(), To = e.To.ToString(), e.Via, e.Operator })],
        CaseDocumentEdited e => [Audit(userId, e.OccurredOn, "DocumentEdited", CaseObjectType, e.CaseId, new { e.DocumentId, e.Fields })],
        CaseImagesReordered e => [Audit(userId, e.OccurredOn, "ImagesReordered", CaseObjectType, e.CaseId, new { e.CoverImageId })],
        CommentPosted e => [Audit(userId, e.OccurredOn, "CommentPosted", CaseObjectType, e.CaseId, new { e.CommentId, e.AuthorId })],
        CommentEdited e => [Audit(userId, e.OccurredOn, "CommentEdited", CaseObjectType, e.CaseId, new { e.CommentId, Fields = EditedFields(e) })],
        CommentLocked e => [Audit(userId, e.OccurredOn, "OpinionLocked", CaseObjectType, e.CaseId, new { e.CommentId })],
        HiddenOpinionsRevealed e => [Audit(userId, e.OccurredOn, HiddenOpinionsRevealedAction, CaseObjectType, e.CaseId, new { e.Count })],
        CaseTrashed e => [Audit(userId, e.OccurredOn, "MovedToTrash", CaseObjectType, e.CaseId, new { e.GroupId, e.OwnerId, e.ImageCount })],
        CasePurged e => [Audit(userId, e.OccurredOn, "Purged", CaseObjectType, e.CaseId, new { e.GroupId, e.OwnerId, e.ImageCount })],
        DevicePaired e => [Audit(userId, e.OccurredOn, "Paired", DeviceObjectType, e.DeviceId, new { e.AccountId, e.Name })],
        DeviceRemoved e => [Audit(userId, e.OccurredOn, "Removed", DeviceObjectType, e.DeviceId, new { e.AccountId, e.Name })],
        ApiTokenCreated e => [Audit(userId, e.OccurredOn, "Created", ApiTokenObjectType, e.TokenId, new { e.Name, e.DisplayPrefix, e.Scopes, e.ExpiresOn, Subject = e.AccountId })],
        ApiTokenRevoked e => [Audit(userId, e.OccurredOn, "Revoked", ApiTokenObjectType, e.TokenId, new { e.Name, e.Reason })],
        UploadLinkCreated e => [Audit(userId, e.OccurredOn, "Created", UploadLinkObjectType, e.LinkId, new { e.CaseId, e.DisplayPrefix, e.ExpiresOn })],
        UploadLinkRevoked e => [Audit(userId, e.OccurredOn, "Revoked", UploadLinkObjectType, e.LinkId, new { e.CaseId, e.Reason, Creator = e.CreatedById })],
        AccountRegistered e => [Audit(userId, e.OccurredOn, "Registered", UserObjectType, e.UserId, new { e.Method })],
        AccountConfirmed e => [Audit(userId, e.OccurredOn, "EmailConfirmed", UserObjectType, e.UserId, new { })],
        AccountReactivated e => [Audit(userId, e.OccurredOn, "Reactivated", UserObjectType, e.UserId, new { })],
        PasswordChanged { Via: null } e => [Audit(userId, e.OccurredOn, "PasswordChanged", UserObjectType, e.UserId, new { Kind = e.Kind.ToString() })],
        PasswordChanged e => [Audit(userId, e.OccurredOn, "PasswordChanged", UserObjectType, e.UserId, new { Kind = e.Kind.ToString(), e.Via, e.Operator })],
        // SIGNIN1: the account signing in is the entry's user and its object; the stored fields are exactly the keys below (the address only while the system
        // setting is on), nothing typed by the caller. The caller's own entry, not the (anonymous) acting user.
        SignedIn e => [Audit(e.UserId.ToString(), e.OccurredOn, SignedInAction, SignInObjectType, e.UserId, Present(("Method", e.Method), ("Address", e.Address)))],
        SignInFailed e => [Audit(e.UserId.ToString(), e.OccurredOn, SignInFailedAction, SignInObjectType, e.UserId, Present(("Reason", e.Reason), ("Address", e.Address), ("Capped", e.Capped ? true : null)))],
        ExternalLoginLinked e => [Audit(userId, e.OccurredOn, "ExternalLoginLinked", UserObjectType, e.UserId, new { e.Provider })],
        LegacyAccountTakenOver e => [Audit(userId, e.OccurredOn, "TakenOver", UserObjectType, e.UserId, new { e.Method })],
        LegacyTakeoverExpired e => [Audit(userId, e.OccurredOn, "TakeoverExpired", UserObjectType, e.UserId, new { e.Disabled })],
        RoleGranted { LegacyId: not null } e => [Audit(userId, e.OccurredOn, "RoleGranted", UserObjectType, e.UserId, new { e.Role, e.Via, e.Operator, e.LegacyId })],
        RoleGranted { Via: null } e => [Audit(userId, e.OccurredOn, "RoleGranted", UserObjectType, e.UserId, new { e.Role })],
        RoleGranted e => [Audit(userId, e.OccurredOn, "RoleGranted", UserObjectType, e.UserId, new { e.Role, e.Via, e.Operator })],
        AdminCreatedWithForce e => [Audit(userId, e.OccurredOn, "AdminCreatedWithForce", UserObjectType, e.UserId, new { e.ExistingAdmins, e.Via, e.Operator })],
        TwoFactorEnabled e => [Audit(userId, e.OccurredOn, "TwoFactorEnabled", UserObjectType, e.UserId, new { e.Replaced })],
        TwoFactorDisabled { Via: null } e => [Audit(userId, e.OccurredOn, "TwoFactorDisabled", UserObjectType, e.UserId, new { })],
        TwoFactorDisabled e => [Audit(userId, e.OccurredOn, "TwoFactorDisabled", UserObjectType, e.UserId, new { e.Via, e.Operator })],
        RecoveryCodeUsed e => [Audit(userId, e.OccurredOn, "RecoveryCodeUsed", UserObjectType, e.UserId, new { })],
        RecoveryCodesRegenerated e => [Audit(userId, e.OccurredOn, "RecoveryCodesRegenerated", UserObjectType, e.UserId, new { })],
        TwoFactorBlocked e => [Audit(userId, e.OccurredOn, "TwoFactorBlocked", UserObjectType, e.UserId, new { })],
        RoleRevoked e => [Audit(userId, e.OccurredOn, "RoleRevoked", UserObjectType, e.UserId, new { e.Role })],
        AccountBanned e => [Audit(
            userId,
            e.OccurredOn,
            "Banned",
            UserObjectType,
            e.UserId,
            new { e.Reason, e.OldReason, OldStatus = e.OldStatus.ToString() })],
        AccountUnbanned { Via: null } e => [Audit(userId, e.OccurredOn, "Unbanned", UserObjectType, e.UserId, new { e.Reason, e.BanReason })],
        AccountUnbanned e => [Audit(userId, e.OccurredOn, "Unbanned", UserObjectType, e.UserId, new { e.Reason, e.BanReason, e.Via, e.Operator })],
        AccountLocked e => [Audit(userId, e.OccurredOn, "Locked", UserObjectType, e.UserId, new { })],
        AccountUnlocked { Via: null } e => [Audit(userId, e.OccurredOn, "Unlocked", UserObjectType, e.UserId, new { e.WasLockedByAdmin })],
        AccountUnlocked e => [Audit(userId, e.OccurredOn, "Unlocked", UserObjectType, e.UserId, new { e.WasLockedByAdmin, e.Via, e.Operator })],
        AlertsSuspended e => [Audit(userId, e.OccurredOn, "AlertsSuspended", UserObjectType, e.UserId, new { e.Code })],
        AlertsRestored e => [Audit(userId, e.OccurredOn, "AlertsRestored", UserObjectType, e.UserId, new { })],
        SignInBlocksCleared e => [Audit(userId, e.OccurredOn, "AddressBlocksCleared", UserObjectType, e.UserId, new { e.Count, e.Via, e.Operator })],
        UserNameChanged e => [Audit(userId, e.OccurredOn, "UserNameChanged", UserObjectType, e.UserId, new { Old = e.OldUserName, New = e.NewUserName })],
        EmailChangeRequested e => [Audit(userId, e.OccurredOn, "EmailChangeRequested", UserObjectType, e.UserId, new { })],
        EmailChanged e => [Audit(userId, e.OccurredOn, "EmailChanged", UserObjectType, e.UserId, new { Old = e.OldEmail, New = e.NewEmail })],
        ReactivationStarted e => [Audit(
            userId,
            e.OccurredOn,
            "ReactivationStarted",
            UserObjectType,
            e.UserId,
            new { OldEmail = e.OldEmail, NewEmail = e.NewEmail })],
        LegacyUserImportRan e => [Audit(
            userId,
            e.OccurredOn,
            e.DryRun ? "DryRun" : "Run",
            LegacyImportObjectType,
            e.RunId,
            new { e.StartedBy, e.DryRun, e.Outcome, e.Counts, e.DurationMilliseconds })],
        LegacyGroupImported e => [Audit(
            userId,
            e.OccurredOn,
            "Run",
            LegacyGroupImportObjectType,
            e.RunId,
            new { e.LegacyGroupId, e.GroupId, e.StartedBy, e.Counts })],
        LegacyContentRestored e => [Audit(userId, e.OccurredOn, "ImportRestore", CaseObjectType, e.CaseId, new { e.Kind, e.LegacyId, e.RunId })],
        QuestionnaireCreated e => [Audit(userId, e.OccurredOn, "Created", QuestionnaireObjectType, e.QuestionnaireId, new { e.FhirId, e.Name, Usage = e.Usage.ToString() })],
        QuestionnaireVersionAdded e => [Audit(userId, e.OccurredOn, "VersionAdded", QuestionnaireObjectType, e.QuestionnaireId, new { e.Number, e.IdRewritten })],
        QuestionnaireSettingsChanged e => [Audit(userId, e.OccurredOn, "SettingsChanged", QuestionnaireObjectType, e.QuestionnaireId, new { e.Fields })],
        QuestionnaireActiveChanged e => [Audit(userId, e.OccurredOn, "ActiveChanged", QuestionnaireObjectType, e.QuestionnaireId, new { e.Active })],
        LegacyStructureImportRan e => [Audit(
            userId,
            e.OccurredOn,
            "Run",
            LegacyStructureImportObjectType,
            e.RunId,
            new { e.StartedBy, e.Counts, e.DurationMilliseconds, e.Since })],
        LegacyContentImportRan e => [Audit(
            userId,
            e.OccurredOn,
            "RunSince",
            LegacyStructureImportObjectType,
            e.RunId,
            new { e.StartedBy, e.Since, e.GroupsSelected, e.GroupsTotal, e.CasesSelected, e.CasesTotal })],
        LegacyRunsAbandoned e => [Audit(userId, e.OccurredOn, "Abandon", LegacyStructureImportObjectType, e.Id, new { e.StartedBy, e.RunIds, Count = e.RunIds.Count })],
        _ => [],
    };

    // The fields that have a value: an unrecorded address is absent, not null.
    private static Dictionary<string, object> Present(params (string Key, object? Value)[] fields) =>
        fields.Where(f => f.Value is not null).ToDictionary(f => f.Key, f => f.Value!);

    // Which parts of a comment an edit changed; never their content.
    private static string[] EditedFields(CommentEdited e) =>
        new[] { (e.TextChanged, "Text"), (e.MorphologyChanged, "Morphology"), (e.AnswersChanged, "Answers") }.Where(f => f.Item1).Select(f => f.Item2).ToArray();

    private static Dictionary<string, object> Changes(IReadOnlyList<CommunityFieldChange> changes) =>
        changes.ToDictionary(
            c => c.Field,
            c => TextFields.Contains(c.Field) ? new { Changed = true } : (object)new { c.Old, c.New });

    private static AuditLogEntry Audit(
        string userId,
        DateTimeOffset occurredOn,
        string action,
        string objectType,
        Guid objectId,
        object payload) =>
        new(
            Guid.CreateVersion7(occurredOn),
            occurredOn,
            userId,
            action,
            objectType,
            objectId.ToString(),
            JsonSerializer.Serialize(payload));
}
