using System.Net;

namespace iPath.Api.Tests.Admin;

public enum MatrixActor
{
    Anonymous,
    User,

    // A plain member (role Member) of the community the request acts on.
    CommunityMember,

    // Admin of the community the request acts on.
    CommunityAdminOwn,

    // Admin of another community, acting on this one.
    CommunityAdminOther,

    // Global role Admin, not Developer.
    SystemAdmin,

    // Global role Developer, not Admin.
    Developer,

    // Both global roles (P1b: the legacy import needs both).
    DeveloperAdmin,

    // QROLE1: global role QuestionnaireAdmin only (no community, no other role): the questionnaires and nothing else.
    QuestionnaireAdmin,
}

[Flags]
public enum Allowed
{
    SystemAdmin = 1,
    CommunityAdmin = 2,
    Developer = 4,
    AnySignedIn = 8,
    Anonymous = 16,

    // P1a content: whoever sees the scene's published case (a member of the community, through its Inherit group; an
    // admin of that community; a system admin). Everyone else gets 404, never 403, so existence is not revealed.
    ContentReader = 32,

    // P1b: Developer and Admin both (the legacy import).
    DeveloperAndAdmin = 64,

    // CE1 writes on the scene's published case (owned by the target User): its editors (community admin of the home
    // community, system admin). A reader who is no editor (a plain member) gets 403; whoever does not see it, 404.
    ContentEditor = 128,

    // CE1, R34: creating a case needs an effective member of the group (CommunityMember, CommunityAdminOwn), or an admin who
    // manages the group without being a member (the system admin; the community admin of the home community, whose
    // own-group row is cases.create.own-group). Whoever does not see the group: 404.
    GroupMember = 256,

    // CE1: discarding is the owner's (the target User, no matrix actor): 403 for everyone who sees the case, else 404.
    CaseOwner = 512,

    ContentWriter = ContentEditor | GroupMember | CaseOwner,

    // Admin P1: an admin of any community (the scope of the call is theirs: the answer is a list or a set within it).
    AnyCommunityAdmin = 1024,

    // Admin P1: whoever may not is told "not found", never 403 (a person's full profile: nobody learns that it exists).
    HiddenFromOthers = 2048,

    // QROLE1: the global role QuestionnaireAdmin (Permission.ManageQuestionnaires).
    QuestionnaireAdmin = 4096,
}

// The authorization matrix of A5 (extended in A6 and P1a): every endpoint of the sprints (and the mail queue), who may call it, and what a
// successful call answers. Refusals: 401 for a caller who is not signed in, 403 for a signed-in caller without the
// right. The 403 is decided before the target is looked up, so it is the same for an existing and a missing target;
// only a caller with the right can get a 404.
public static class AuthorizationMatrix
{
    public sealed record Entry(string Method, string Route, Allowed Allowed, HttpStatusCode Success, bool HasTarget = true);

    public static readonly IReadOnlyDictionary<string, Entry> Endpoints = new Dictionary<string, Entry>
    {
        ["users.search"] = new("POST", "/api/admin/users/search", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["users.get"] = new("GET", "/api/admin/users/{user}", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["users.lock"] = new("POST", "/api/admin/users/{user}/lock", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.unlock"] = new("POST", "/api/admin/users/{user}/unlock", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.grant-role"] = new("PUT", "/api/admin/users/{user}/roles/Admin", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.revoke-role"] = new("DELETE", "/api/admin/users/{user}/roles/Developer", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.username"] = new("PUT", "/api/admin/users/{user}/username", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.email"] = new("PUT", "/api/admin/users/{user}/email", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.reactivate"] = new("POST", "/api/admin/users/{user}/reactivate", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.password"] = new("PUT", "/api/admin/users/{user}/password", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.ban"] = new("POST", "/api/admin/users/{user}/ban", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.unban"] = new("POST", "/api/admin/users/{user}/unban", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        // Admin P1. The person themself may also read and change their profile (UserProfileTests); the matrix covers the others.
        ["users.profile.get"] = new("GET", "/api/users/{user}/profile", Allowed.SystemAdmin | Allowed.HiddenFromOthers, HttpStatusCode.OK),
        ["users.profile.put"] = new("PUT", "/api/users/{user}/profile", Allowed.SystemAdmin | Allowed.HiddenFromOthers, HttpStatusCode.OK),
        // M1: the membership grid. The user views are the system admin's alone (H1 X8: no account oracle for community admins). The group and
        // community views take the people who manage that group or community.
        ["users.group-memberships.search"] = new("POST", "/api/admin/users/{user}/group-memberships/search", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["users.group-memberships.set"] = new("PUT", "/api/admin/users/{user}/group-memberships", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.group-choices"] = new("POST", "/api/admin/users/{user}/group-choices", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["users.community-memberships.search"] = new("POST", "/api/admin/users/{user}/community-memberships/search", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["users.community-memberships.set"] = new("PUT", "/api/admin/users/{user}/community-memberships", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["users.community-choices"] = new("POST", "/api/admin/users/{user}/community-choices", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["communities.member-rows.search"] = new("POST", "/api/communities/{community}/member-rows/search", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.member-rows.set"] = new("PUT", "/api/communities/{community}/member-rows", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.NoContent),
        ["communities.member-candidates"] = new("POST", "/api/communities/{community}/member-candidates", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        // Moderators manage their group's rows too (Permission.ManageGroupMembers) but are no matrix actor: MembershipGridTests.
        ["groups.member-rows.search"] = new("POST", "/api/groups/{owngroup}/member-rows/search", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["groups.member-rows.set"] = new("PUT", "/api/groups/{owngroup}/member-rows", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.NoContent),
        ["groups.member-candidates"] = new("POST", "/api/groups/{owngroup}/member-candidates", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["groups.admin-list"] = new("GET", "/api/admin/groups", Allowed.SystemAdmin | Allowed.AnyCommunityAdmin, HttpStatusCode.OK, HasTarget: false),
        ["users.counts"] = new("POST", "/api/admin/users/counts", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["communities.create"] = new("POST", "/api/communities", Allowed.SystemAdmin, HttpStatusCode.Created, HasTarget: false),
        ["communities.list"] = new("GET", "/api/communities", Allowed.AnySignedIn, HttpStatusCode.OK, HasTarget: false),
        ["communities.groups"] = new("GET", "/api/communities/{community}/groups", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.get"] = new("GET", "/api/communities/{community}", Allowed.AnySignedIn, HttpStatusCode.OK),
        ["communities.edit"] = new("PUT", "/api/communities/{community}", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.edit-slug"] = new("PUT", "/api/communities/{community}", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["members.list"] = new("GET", "/api/communities/{community}/members", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["members.add"] = new("POST", "/api/communities/{community}/members", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.Created),
        ["members.remove"] = new("DELETE", "/api/communities/{community}/members/{user}", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.NoContent),
        ["members.remove-admin"] = new("DELETE", "/api/communities/{community}/members/{admin}", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["members.appoint-admin"] = new("PUT", "/api/communities/{community}/members/{user}/role", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["terms.general.publish"] = new("PUT", "/api/terms", Allowed.SystemAdmin, HttpStatusCode.Created, HasTarget: false),
        ["terms.general.versions"] = new("GET", "/api/terms", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["terms.community.publish"] = new("PUT", "/api/communities/{community}/terms", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.Created),
        ["terms.community.versions"] = new("GET", "/api/communities/{community}/terms", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["settings.get"] = new("GET", "/api/admin/settings", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["settings.save"] = new("PUT", "/api/admin/settings", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["mail.queue"] = new("GET", "/api/mail/queue", Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        ["mail.status"] = new("GET", "/api/mail/status", Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        // ERRLOG1: the error page is the Developer role's alone (an administrator is not a developer). The one entry's read is in ErrorLogTests.
        ["errors.search"] = new("POST", "/api/errors/search", Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        ["errors.get"] = new("GET", "/api/errors/{errorentry}", Allowed.Developer, HttpStatusCode.OK),
        ["entry-page"] = new("GET", "/api/c/{slug}", Allowed.Anonymous, HttpStatusCode.OK),

        // OIDC1: the list of the external sign-in providers the host offers (an empty list is a valid answer).
        ["account.providers"] = new("GET", "/api/account/external-providers", Allowed.Anonymous, HttpStatusCode.OK, HasTarget: false),

        // A6. Applying is for every signed-in account that is not a member (a member gets 409, see Expected).
        ["applications.apply"] = new("POST", "/api/communities/{community}/applications", Allowed.AnySignedIn, HttpStatusCode.OK),
        ["applications.list"] = new("GET", "/api/communities/{community}/applications", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["applications.grant"] = new("POST", "/api/communities/{community}/applications/{application}/grant", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),

        // P1a. {group}: an Inherit group of the case's community; {owngroup}: an Own group there, with User as a member.
        ["groups.mine"] = new("GET", "/api/groups", Allowed.AnySignedIn, HttpStatusCode.OK, HasTarget: false),
        ["groups.get"] = new("GET", "/api/groups/{group}", Allowed.ContentReader, HttpStatusCode.OK),
        ["groups.counts"] = new("GET", "/api/groups/{group}/counts", Allowed.ContentReader, HttpStatusCode.OK),
        ["groups.cases"] = new("GET", "/api/groups/{group}/cases", Allowed.ContentReader, HttpStatusCode.OK),
        ["groups.case-neighbours"] = new("GET", "/api/groups/{group}/cases/{case}/neighbours", Allowed.ContentReader, HttpStatusCode.OK),
        // UI P3: group settings, one rule (Permission.EditGroupSettings): the group's moderators, the home community's admins and
        // the system admin. Matrix actors have no moderator role: a plain member gets 403, the admins 200, the rest 404.
        ["groups.name"] = new("PUT", "/api/groups/{group}/name", Allowed.ContentEditor, HttpStatusCode.OK),
        ["groups.cases.read"] = new("POST", "/api/groups/{group}/cases/read", Allowed.ContentReader, HttpStatusCode.OK),
        ["cases.visit"] = new("POST", "/api/cases/{case}/visit", Allowed.ContentReader, HttpStatusCode.NoContent),
        ["cases.hidden"] = new("GET", "/api/cases/hidden", Allowed.AnySignedIn, HttpStatusCode.OK, HasTarget: false),
        ["sync"] = new("POST", "/api/sync", Allowed.AnySignedIn, HttpStatusCode.OK, HasTarget: false),
        ["cases.list"] = new("GET", "/api/cases?pageSize=10", Allowed.AnySignedIn, HttpStatusCode.OK, HasTarget: false),
        ["groups.description"] = new("PUT", "/api/groups/{group}/description", Allowed.ContentEditor, HttpStatusCode.OK),
        ["groups.blind-opinions"] = new("PUT", "/api/groups/{group}/blind-opinions", Allowed.ContentEditor, HttpStatusCode.OK),
        ["groups.create"] = new("POST", "/api/communities/{community}/groups", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.Created),
        // Moderators also add and remove members (Permission.ManageGroupMembers) but are no matrix actor: GroupMemberRulesTests.
        ["cases.get"] = new("GET", "/api/cases/{case}", Allowed.ContentReader, HttpStatusCode.OK),

        // UI P3. The person card of User: whoever shares a group with them (both effective members or moderators: here a member of the community through its Inherit
        // group, and an admin of it, who is a community member; a system admin); everyone else gets 404.
        ["users.card"] = new("GET", "/api/users/{user}/card", Allowed.ContentReader, HttpStatusCode.OK),
        ["cases.comment"] = new("POST", "/api/cases/{case}/comments", Allowed.ContentReader, HttpStatusCode.Created),
        ["images.original"] = new("GET", "/api/images/{image}", Allowed.ContentReader, HttpStatusCode.OK),
        ["images.thumbnail"] = new("GET", "/api/images/{image}/thumbnails/small", Allowed.ContentReader, HttpStatusCode.OK),
        ["files.download"] = new("GET", "/api/files/{image}", Allowed.ContentReader, HttpStatusCode.OK),
        // REVIEW3 (R19). {pdf}: a stored PDF of the same case.
        ["files.preview"] = new("GET", "/api/files/{pdf}/preview", Allowed.ContentReader, HttpStatusCode.OK),
        // V1a. {slide}: a generated .dzi.zip of the same case.
        ["files.dzi"] = new("GET", "/api/files/{slide}/dzi", Allowed.ContentReader, HttpStatusCode.OK),
        ["files.tile"] = new("GET", "/api/files/{slide}/dzi_files/10/0_0.jpeg", Allowed.ContentReader, HttpStatusCode.OK),

        // CE1. Publish on the published scene case: an editor gets 409 (Case.InvalidTransition).
        ["cases.create"] = new("POST", "/api/groups/{group}/cases", Allowed.GroupMember, HttpStatusCode.Created),
        ["cases.create.own-group"] = new("POST", "/api/groups/{owngroup}/cases", Allowed.GroupMember, HttpStatusCode.Created),
        ["cases.edit"] = new("PUT", "/api/cases/{case}", Allowed.ContentEditor, HttpStatusCode.OK),
        ["cases.publish"] = new("POST", "/api/cases/{case}/publish", Allowed.ContentEditor, HttpStatusCode.Conflict),
        ["cases.unpublish"] = new("POST", "/api/cases/{case}/unpublish", Allowed.ContentEditor, HttpStatusCode.OK),
        ["cases.discard"] = new("DELETE", "/api/cases/{case}", Allowed.CaseOwner, HttpStatusCode.NoContent),
        ["cases.images.upload"] = new("POST", "/api/cases/{case}/images", Allowed.ContentEditor, HttpStatusCode.Created),
        ["cases.images.order"] = new("PUT", "/api/cases/{case}/images/order", Allowed.ContentEditor, HttpStatusCode.NoContent),
        // C4b. {folder}: an empty folder of the scene's case.
        ["cases.folders.create"] = new("POST", "/api/cases/{case}/folders", Allowed.ContentEditor, HttpStatusCode.Created),
        ["cases.folders.order"] = new("PUT", "/api/cases/{case}/folders/{folder}/order", Allowed.ContentEditor, HttpStatusCode.NoContent),
        ["cases.folders.remove"] = new("DELETE", "/api/cases/{case}/folders/{folder}", Allowed.ContentEditor, HttpStatusCode.NoContent),
        ["cases.images.remove"] = new("DELETE", "/api/cases/{case}/images/{image}", Allowed.ContentEditor, HttpStatusCode.NoContent),
        ["cases.documents.edit"] = new("PUT", "/api/cases/{case}/documents/{image}", Allowed.ContentEditor, HttpStatusCode.OK),

        // D1. {comment}: a locked comment of User on the scene's case, so only a manager may edit it and only its author
        // (no matrix actor) lock it; the reveal runs on the scene's case made blind. {trashed}: a draft in the trash.
        ["cases.comment.edit"] = new("PUT", "/api/cases/{case}/comments/{comment}", Allowed.ContentEditor, HttpStatusCode.OK),
        // K1a (rule table D and S in the K1a report (project archive)): delete follows the editors here (the scene's comment is locked, so the
        // author, a plain member, gets 403; the type rules are in CommentTypeRulesTests); the two settings as every group and community setting.
        ["cases.comment.delete"] = new("DELETE", "/api/cases/{case}/comments/{comment}", Allowed.ContentEditor, HttpStatusCode.OK),
        // K1b (rule table F in the K1b report (project archive)): the forms a comment type offers, for whoever sees the case.
        ["cases.comment-forms"] = new("GET", "/api/cases/{case}/comment-forms?type=Comment", Allowed.ContentReader, HttpStatusCode.OK),
        // K1c (rule table V in the K1c report (project archive)): reference data of the loaded ICD-O value sets, for any signed-in user.
        ["value-sets.list"] = new("GET", "/api/value-sets", Allowed.AnySignedIn, HttpStatusCode.OK, HasTarget: false),
        ["value-sets.codes"] = new("GET", "/api/value-sets/icdo-morpho/codes?q=99", Allowed.AnySignedIn, HttpStatusCode.OK, HasTarget: false),
        ["value-sets.titles"] = new("GET", "/api/value-sets/icdo-morpho/titles?codes=9901/3", Allowed.AnySignedIn, HttpStatusCode.OK, HasTarget: false),
        ["groups.comment-types"] = new("PUT", "/api/groups/{group}/comment-types/FinalAssessment", Allowed.ContentEditor, HttpStatusCode.OK),
        ["communities.comment-types"] = new("PUT", "/api/communities/{community}/comment-types/FinalAssessment", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.task-settings"] = new("PUT", "/api/communities/{community}/task-settings", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["cases.comment.lock"] = new("POST", "/api/cases/{case}/comments/{comment}/lock", Allowed.CaseOwner, HttpStatusCode.OK),
        ["cases.hidden-opinions"] = new("POST", "/api/cases/{case}/hidden-opinions", Allowed.ContentEditor, HttpStatusCode.OK),
        ["settings.comment-grace"] = new("PUT", "/api/admin/settings/communities/{community}/comment-grace-time", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["trash.list"] = new("GET", "/api/admin/trash", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["trash.purge"] = new("DELETE", "/api/admin/trash/{trashed}", Allowed.SystemAdmin, HttpStatusCode.NoContent),

        // P1b. The matrix host has no legacy database: a caller with the right gets 409 LegacyImport.NotConfigured.
        ["legacy.groups"] = new("GET", "/api/dev/legacy-import/groups", Allowed.DeveloperAndAdmin, HttpStatusCode.Conflict, HasTarget: false),
        ["legacy.start"] = new("POST", "/api/dev/legacy-import/groups/1/import", Allowed.DeveloperAndAdmin, HttpStatusCode.Conflict, HasTarget: false),
        ["legacy.runs"] = new("GET", "/api/dev/legacy-import/runs", Allowed.DeveloperAndAdmin, HttpStatusCode.OK, HasTarget: false),
        ["legacy.run"] = new("GET", "/api/dev/legacy-import/runs/{run}", Allowed.DeveloperAndAdmin, HttpStatusCode.OK),

        // Q1: questionnaires, system admins only; QROLE1: and questionnaire admins. {questionnaire}: an existing one; the version upload carries a file with its FHIR id.
        ["questionnaires.list"] = new("GET", "/api/admin/questionnaires", Allowed.SystemAdmin | Allowed.QuestionnaireAdmin, HttpStatusCode.OK, HasTarget: false),
        ["questionnaires.create"] = new("POST", "/api/admin/questionnaires", Allowed.SystemAdmin | Allowed.QuestionnaireAdmin, HttpStatusCode.Created, HasTarget: false),
        ["questionnaires.get"] = new("GET", "/api/admin/questionnaires/{questionnaire}", Allowed.SystemAdmin | Allowed.QuestionnaireAdmin, HttpStatusCode.OK),
        ["questionnaires.settings"] = new("PUT", "/api/admin/questionnaires/{questionnaire}/settings", Allowed.SystemAdmin | Allowed.QuestionnaireAdmin, HttpStatusCode.OK),
        ["questionnaires.active"] = new("PUT", "/api/admin/questionnaires/{questionnaire}/active", Allowed.SystemAdmin | Allowed.QuestionnaireAdmin, HttpStatusCode.OK),
        ["questionnaires.versions"] = new("GET", "/api/admin/questionnaires/{questionnaire}/versions", Allowed.SystemAdmin | Allowed.QuestionnaireAdmin, HttpStatusCode.OK),
        ["questionnaires.version.add"] = new("POST", "/api/admin/questionnaires/{questionnaire}/versions", Allowed.SystemAdmin | Allowed.QuestionnaireAdmin, HttpStatusCode.Created),
        ["questionnaires.download"] = new("GET", "/api/admin/questionnaires/{questionnaire}/download", Allowed.SystemAdmin | Allowed.QuestionnaireAdmin, HttpStatusCode.OK),

        // TOKEN1: API tokens, system admins only. {apitoken}: an existing token (of another account; any system admin may revoke any).
        ["apitokens.scopes"] = new("GET", "/api/admin/api-tokens/scopes", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["apitokens.list"] = new("GET", "/api/admin/api-tokens", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["apitokens.create"] = new("POST", "/api/admin/api-tokens", Allowed.SystemAdmin, HttpStatusCode.Created, HasTarget: false),
        ["apitokens.revoke"] = new("DELETE", "/api/admin/api-tokens/{apitoken}", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["apitokens.usage"] = new("GET", "/api/admin/api-tokens/usage", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["apitokens.log"] = new("GET", "/api/admin/api-tokens/{apitoken}/log", Allowed.SystemAdmin, HttpStatusCode.OK),

        // W1. {form}: the General form of the community, linked in the scene (a case response writes only to the case's form). The rule
        // table is the W1 report (project archive); the draft, trash and version rules are in CaseResponseTests, driven from the same table.
        ["communities.general-form.get"] = new("GET", "/api/communities/{community}/general-form", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.general-form.set"] = new("PUT", "/api/communities/{community}/general-form", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["groups.general-form"] = new("GET", "/api/groups/{group}/general-form", Allowed.ContentReader, HttpStatusCode.NoContent),

        // QL1: the links of a community (its admins, system admins: the General form's permission) and of a group (EditGroupSettings, like
        // the group's other settings). A member sees the offers through the form endpoints only.
        ["communities.questionnaire-links.get"] = new("GET", "/api/communities/{community}/questionnaire-links", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.questionnaire-links.put"] = new("PUT", "/api/communities/{community}/questionnaire-links", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        // QCOMM1: every active questionnaire, the preview of one and the community's own text of a linked one: the community's admins and system admins, never
        // the global questionnaire admin (no community right). {questionnaire}: an active one, linked to the scene's community.
        ["communities.questionnaires.list"] = new("GET", "/api/communities/{community}/questionnaires", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.questionnaires.get"] = new("GET", "/api/communities/{community}/questionnaires/{questionnaire}", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.questionnaire-links.text"] = new("PUT", "/api/communities/{community}/questionnaire-links/{questionnaire}/text", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.value-sets.get"] = new("GET", "/api/communities/{community}/value-sets", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["communities.value-sets.put"] = new("PUT", "/api/communities/{community}/value-sets", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK),
        ["groups.questionnaire-links.get"] = new("GET", "/api/groups/{group}/questionnaire-links", Allowed.ContentEditor, HttpStatusCode.OK),
        ["groups.questionnaire-links.put"] = new("PUT", "/api/groups/{group}/questionnaire-links", Allowed.ContentEditor, HttpStatusCode.OK),
        ["groups.case-template"] = new("PUT", "/api/groups/{group}/case-template", Allowed.ContentEditor, HttpStatusCode.OK),
        ["cases.responses.get"] = new("GET", "/api/cases/{case}/responses", Allowed.ContentReader, HttpStatusCode.OK),
        ["cases.responses.put"] = new("PUT", "/api/cases/{case}/responses/{form}", Allowed.ContentEditor, HttpStatusCode.OK),

        // W2 (rule table in the W2 report (project archive)): the body site and the response removal follow the case edit; the group's forms are read
        // by whoever sees the group; the case-types setting by the group's editors, as every group setting. The rest is in FormsWizardTests.
        ["cases.body-site"] = new("PUT", "/api/cases/{case}/body-site", Allowed.ContentEditor, HttpStatusCode.OK),
        ["cases.title-suggestion"] = new("GET", "/api/cases/{case}/title-suggestion", Allowed.ContentEditor, HttpStatusCode.OK),
        ["case-template-preview"] = new("POST", "/api/case-template-preview", Allowed.SystemAdmin | Allowed.CommunityAdmin, HttpStatusCode.OK, HasTarget: false),
        ["cases.responses.delete"] = new("DELETE", "/api/cases/{case}/responses/{form}?version={caseversion}", Allowed.ContentEditor, HttpStatusCode.OK),
        ["groups.forms"] = new("GET", "/api/groups/{group}/forms?site=C77.3", Allowed.ContentReader, HttpStatusCode.OK),
        ["groups.body-site-qualifiers"] = new("GET", "/api/groups/{group}/body-site-qualifiers?site=C77.3", Allowed.ContentReader, HttpStatusCode.OK),
        ["groups.case-types"] = new("PUT", "/api/groups/{group}/case-types", Allowed.ContentEditor, HttpStatusCode.OK),

        // N1a (rule table M in the N1a report (project archive), the maintainer's rule): any signed-in caller who can act may message User, who can act and
        // allows messages; no shared group is needed. A missing target is the one 403 Message.NotAllowed, never 404 (ExpectedForMissingTarget).
        // The bell's own endpoints act on the caller's rows only and are pinned in SelfService; NotificationTests covers their IDOR rows.
        ["users.message"] = new("POST", "/api/users/{user}/messages", Allowed.AnySignedIn, HttpStatusCode.NoContent),

        // FB1 (rule table S, R, X, D in the FB1 report (project archive)): every signed-in user sends; only a system admin or a developer (the architect, 7 Nov) reads, counts, exports and deletes.
        ["feedback.send"] = new("POST", "/api/feedback", Allowed.AnySignedIn, HttpStatusCode.NoContent, HasTarget: false),
        ["feedback.search"] = new("POST", "/api/admin/feedback/search", Allowed.SystemAdmin | Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        ["feedback.new-count"] = new("GET", "/api/admin/feedback/new-count", Allowed.SystemAdmin | Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        ["feedback.export"] = new("POST", "/api/admin/feedback/export", Allowed.SystemAdmin | Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        ["feedback.delete"] = new("POST", "/api/admin/feedback/delete", Allowed.SystemAdmin | Allowed.Developer, HttpStatusCode.NoContent, HasTarget: false),

        // S1 (rule tables V, S, E, P in the S1 report (project archive)): the group's one settings request as every group setting; the public status
        // is anonymous; the event log is for system admins and developers; the Server page for developers alone (a system admin who is no developer: 403).
        ["groups.settings"] = new("PUT", "/api/groups/{group}/settings", Allowed.ContentEditor, HttpStatusCode.OK),
        ["system.status"] = new("GET", "/api/system/status", Allowed.Anonymous, HttpStatusCode.OK, HasTarget: false),
        ["events.search"] = new("POST", "/api/admin/events/search", Allowed.SystemAdmin | Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        ["events.counts"] = new("POST", "/api/admin/events/counts", Allowed.SystemAdmin | Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        ["value-sets.folder"] = new("GET", "/api/admin/value-sets", Allowed.SystemAdmin | Allowed.Developer, HttpStatusCode.OK, HasTarget: false),
        ["server.info"] = new("GET", "/api/admin/server", Allowed.Developer, HttpStatusCode.OK, HasTarget: false),

        // IMG1: the overview of the old images (counts per import status) is for system admins alone.
        ["legacy-images.overview"] = new("GET", "/api/admin/legacy-images", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),

        // E1 (rule tables M, P, L, B, T in the E1 report (project archive)): outgoing mail is for system admins alone (a developer who is no admin: 403).
        ["mail.settings.get"] = new("GET", "/api/admin/mail/settings", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["mail.settings.save"] = new("PUT", "/api/admin/mail/settings", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["mail.pause"] = new("POST", "/api/admin/mail/pause", Allowed.SystemAdmin, HttpStatusCode.NoContent, HasTarget: false),
        ["mail.resume"] = new("POST", "/api/admin/mail/resume", Allowed.SystemAdmin, HttpStatusCode.NoContent, HasTarget: false),
        ["mail.send-now"] = new("POST", "/api/admin/mail/send-now", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["mail.sending-status"] = new("GET", "/api/admin/mail/status", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["mail.log.search"] = new("POST", "/api/admin/mail/log/search", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["mail.log.counts"] = new("POST", "/api/admin/mail/log/counts", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["mail.suspended"] = new("GET", "/api/admin/mail/suspended", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["mail.restore"] = new("POST", "/api/admin/mail/suspended/{user}/restore", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["mail.test"] = new("POST", "/api/admin/mail/test", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),

        // GOOGLE1: the sign-in providers of Admin > System are for system admins alone.
        ["sign-in.get"] = new("GET", "/api/admin/sign-in-providers", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["sign-in.google.save"] = new("PUT", "/api/admin/sign-in-providers/google", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["sign-in.oidc.save"] = new("PUT", "/api/admin/sign-in-providers/oidc", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["sign-in.check"] = new("POST", "/api/admin/sign-in-providers/google/check", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),

        // PUSH1: the push notification settings are for system admins alone.
        ["push.get"] = new("GET", "/api/admin/push", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["push.save"] = new("PUT", "/api/admin/push", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        // STORE1: the storage profiles are for system admins alone. {version}: the version of the settings read. Removing a profile that does not exist answers 404
        // to an admin (the 403 of everybody else comes first); the profile "local" is the one every host has.
        ["storage.get"] = new("GET", "/api/admin/storage", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["storage.profile.save"] = new("PUT", "/api/admin/storage/profiles/matrix-scratch", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["storage.profile.remove"] = new("DELETE", "/api/admin/storage/profiles/matrix-missing?version={version}", Allowed.SystemAdmin, HttpStatusCode.NotFound, HasTarget: false),
        ["storage.default"] = new("PUT", "/api/admin/storage/default", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["storage.profile.communities"] = new("PUT", "/api/admin/storage/profiles/local/communities", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["storage.profile.check"] = new("POST", "/api/admin/storage/profiles/local/check", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["storage.check"] = new("POST", "/api/admin/storage/check", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),

        // EMAILIN1: the mail import is for system admins alone. The save reaches validation (an empty form: 400) and the others find no such mailbox (404), so an
        // admin's answer shows the handler ran; fetch only asks the import host to run.
        ["emailimport.get"] = new("GET", "/api/admin/email-import", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["emailimport.mailbox.save"] = new("PUT", "/api/admin/email-import/mailboxes/matrix-box", Allowed.SystemAdmin, HttpStatusCode.BadRequest, HasTarget: false),
        ["emailimport.mailbox.remove"] = new("DELETE", "/api/admin/email-import/mailboxes/matrix-missing?version={version}", Allowed.SystemAdmin, HttpStatusCode.NotFound, HasTarget: false),
        ["emailimport.mailbox.check"] = new("POST", "/api/admin/email-import/mailboxes/matrix-missing/check", Allowed.SystemAdmin, HttpStatusCode.NotFound, HasTarget: false),
        ["emailimport.fetch"] = new("POST", "/api/admin/email-import/fetch", Allowed.SystemAdmin, HttpStatusCode.Accepted, HasTarget: false),
        ["emailimport.log.search"] = new("POST", "/api/admin/email-import/log/search", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["emailimport.log.counts"] = new("POST", "/api/admin/email-import/log/counts", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),

        // CT1 (rule tables V, W, P in the CT1 report (project archive)): reading news and pages is anonymous (the audience filter is in ContentTests);
        // every write and the admin lists are for system admins alone (a developer, a community admin, a member: 403). {news}, {page}: a public
        // news item and a page of the scene.
        ["news.list"] = new("GET", "/api/news", Allowed.Anonymous, HttpStatusCode.OK, HasTarget: false),
        ["news.get"] = new("GET", "/api/news/{news}", Allowed.Anonymous, HttpStatusCode.OK),
        ["pages.get"] = new("GET", "/api/pages/{page}", Allowed.Anonymous, HttpStatusCode.OK),
        ["news.admin-list"] = new("GET", "/api/admin/news", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["news.admin-counts"] = new("GET", "/api/admin/news/counts", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["news.create"] = new("POST", "/api/admin/news", Allowed.SystemAdmin, HttpStatusCode.Created, HasTarget: false),
        ["news.edit"] = new("PUT", "/api/admin/news/{news}", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["news.delete"] = new("DELETE", "/api/admin/news/{news}", Allowed.SystemAdmin, HttpStatusCode.NoContent),
        ["pages.admin-list"] = new("GET", "/api/admin/pages", Allowed.SystemAdmin, HttpStatusCode.OK, HasTarget: false),
        ["pages.create"] = new("POST", "/api/admin/pages", Allowed.SystemAdmin, HttpStatusCode.Created, HasTarget: false),
        ["pages.edit"] = new("PUT", "/api/admin/pages/{page}", Allowed.SystemAdmin, HttpStatusCode.OK),
        ["pages.delete"] = new("DELETE", "/api/admin/pages/{page}", Allowed.SystemAdmin, HttpStatusCode.NoContent),
    };

    // Each matrix key as the endpoint table names it ("METHOD route pattern"). Fix 7: the mapped endpoints must be exactly
    // these, the pinned anonymous ones and the pinned self-service ones, so a new endpoint cannot ship without rows.
    public static readonly IReadOnlyDictionary<string, string> MappedAs = new Dictionary<string, string>
    {
        ["communities.list"] = "GET /api/communities/",
        ["communities.groups"] = "GET /api/communities/{id:guid}/groups",
        ["users.search"] = "POST /api/admin/users/search",
        ["users.counts"] = "POST /api/admin/users/counts",
        ["users.profile.get"] = "GET /api/users/{id:guid}/profile",
        ["users.profile.put"] = "PUT /api/users/{id:guid}/profile",
        ["users.group-memberships.search"] = "POST /api/admin/users/{id:guid}/group-memberships/search",
        ["users.group-memberships.set"] = "PUT /api/admin/users/{id:guid}/group-memberships",
        ["users.group-choices"] = "POST /api/admin/users/{id:guid}/group-choices",
        ["users.community-memberships.search"] = "POST /api/admin/users/{id:guid}/community-memberships/search",
        ["users.community-memberships.set"] = "PUT /api/admin/users/{id:guid}/community-memberships",
        ["users.community-choices"] = "POST /api/admin/users/{id:guid}/community-choices",
        ["communities.member-rows.search"] = "POST /api/communities/{id:guid}/member-rows/search",
        ["communities.member-rows.set"] = "PUT /api/communities/{id:guid}/member-rows",
        ["communities.member-candidates"] = "POST /api/communities/{id:guid}/member-candidates",
        ["groups.member-rows.search"] = "POST /api/groups/{id:guid}/member-rows/search",
        ["groups.member-rows.set"] = "PUT /api/groups/{id:guid}/member-rows",
        ["groups.member-candidates"] = "POST /api/groups/{id:guid}/member-candidates",
        ["groups.admin-list"] = "GET /api/admin/groups",
        ["users.get"] = "GET /api/admin/users/{id:guid}",
        ["users.lock"] = "POST /api/admin/users/{id:guid}/lock",
        ["users.unlock"] = "POST /api/admin/users/{id:guid}/unlock",
        ["users.grant-role"] = "PUT /api/admin/users/{id:guid}/roles/{role}",
        ["users.revoke-role"] = "DELETE /api/admin/users/{id:guid}/roles/{role}",
        ["users.username"] = "PUT /api/admin/users/{id:guid}/username",
        ["users.email"] = "PUT /api/admin/users/{id:guid}/email",
        ["users.reactivate"] = "POST /api/admin/users/{id:guid}/reactivate",
        ["users.password"] = "PUT /api/admin/users/{id:guid}/password",
        ["users.ban"] = "POST /api/admin/users/{id:guid}/ban",
        ["users.unban"] = "POST /api/admin/users/{id:guid}/unban",
        ["communities.create"] = "POST /api/communities/",
        ["communities.get"] = "GET /api/communities/{id:guid}",
        ["communities.edit"] = "PUT /api/communities/{id:guid}",
        ["communities.edit-slug"] = "PUT /api/communities/{id:guid}",
        ["members.list"] = "GET /api/communities/{id:guid}/members",
        ["members.add"] = "POST /api/communities/{id:guid}/members",
        ["members.remove"] = "DELETE /api/communities/{id:guid}/members/{userId:guid}",
        ["members.remove-admin"] = "DELETE /api/communities/{id:guid}/members/{userId:guid}",
        ["members.appoint-admin"] = "PUT /api/communities/{id:guid}/members/{userId:guid}/role",
        ["terms.general.publish"] = "PUT /api/terms/",
        ["terms.general.versions"] = "GET /api/terms/",
        ["terms.community.publish"] = "PUT /api/communities/{id:guid}/terms",
        ["terms.community.versions"] = "GET /api/communities/{id:guid}/terms",
        ["settings.get"] = "GET /api/admin/settings/",
        ["settings.save"] = "PUT /api/admin/settings/",
        ["mail.queue"] = "GET /api/mail/queue",
        ["mail.status"] = "GET /api/mail/status",
        ["errors.search"] = "POST /api/errors/search",
        ["errors.get"] = "GET /api/errors/{id:guid}",
        ["entry-page"] = "GET /api/c/{slug}",
        ["account.providers"] = "GET /api/account/external-providers",
        ["applications.apply"] = "POST /api/communities/{id:guid}/applications",
        ["applications.list"] = "GET /api/communities/{id:guid}/applications",
        ["applications.grant"] = "POST /api/communities/{id:guid}/applications/{applicationId:guid}/grant",
        ["groups.mine"] = "GET /api/groups/",
        ["groups.get"] = "GET /api/groups/{id:guid}",
        ["groups.counts"] = "GET /api/groups/{id:guid}/counts",
        ["groups.cases"] = "GET /api/groups/{id:guid}/cases",
        ["groups.case-neighbours"] = "GET /api/groups/{id:guid}/cases/{caseId:guid}/neighbours",
        ["groups.name"] = "PUT /api/groups/{id:guid}/name",
        ["groups.settings"] = "PUT /api/groups/{id:guid}/settings",
        ["system.status"] = "GET /api/system/status",
        ["events.search"] = "POST /api/admin/events/search",
        ["events.counts"] = "POST /api/admin/events/counts",
        ["server.info"] = "GET /api/admin/server",
        ["value-sets.folder"] = "GET /api/admin/value-sets",
        ["legacy-images.overview"] = "GET /api/admin/legacy-images",
        ["mail.settings.get"] = "GET /api/admin/mail/settings",
        ["mail.settings.save"] = "PUT /api/admin/mail/settings",
        ["sign-in.get"] = "GET /api/admin/sign-in-providers",
        ["sign-in.google.save"] = "PUT /api/admin/sign-in-providers/google",
        ["sign-in.oidc.save"] = "PUT /api/admin/sign-in-providers/oidc",
        ["sign-in.check"] = "POST /api/admin/sign-in-providers/{provider}/check",
        ["push.get"] = "GET /api/admin/push",
        ["push.save"] = "PUT /api/admin/push",
        ["mail.pause"] = "POST /api/admin/mail/pause",
        ["mail.resume"] = "POST /api/admin/mail/resume",
        ["mail.send-now"] = "POST /api/admin/mail/send-now",
        ["mail.sending-status"] = "GET /api/admin/mail/status",
        ["mail.log.search"] = "POST /api/admin/mail/log/search",
        ["mail.log.counts"] = "POST /api/admin/mail/log/counts",
        ["mail.suspended"] = "GET /api/admin/mail/suspended",
        ["mail.restore"] = "POST /api/admin/mail/suspended/{id:guid}/restore",
        ["mail.test"] = "POST /api/admin/mail/test",
        ["storage.get"] = "GET /api/admin/storage/",
        ["storage.profile.save"] = "PUT /api/admin/storage/profiles/{id}",
        ["storage.profile.remove"] = "DELETE /api/admin/storage/profiles/{id}",
        ["storage.default"] = "PUT /api/admin/storage/default",
        ["storage.profile.communities"] = "PUT /api/admin/storage/profiles/{id}/communities",
        ["storage.profile.check"] = "POST /api/admin/storage/profiles/{id}/check",
        ["storage.check"] = "POST /api/admin/storage/check",
        ["emailimport.get"] = "GET /api/admin/email-import/",
        ["emailimport.mailbox.save"] = "PUT /api/admin/email-import/mailboxes/{id}",
        ["emailimport.mailbox.remove"] = "DELETE /api/admin/email-import/mailboxes/{id}",
        ["emailimport.mailbox.check"] = "POST /api/admin/email-import/mailboxes/{id}/check",
        ["emailimport.fetch"] = "POST /api/admin/email-import/fetch",
        ["emailimport.log.search"] = "POST /api/admin/email-import/log/search",
        ["emailimport.log.counts"] = "POST /api/admin/email-import/log/counts",
        ["groups.cases.read"] = "POST /api/groups/{id:guid}/cases/read",
        ["cases.visit"] = "POST /api/cases/{id:guid}/visit",
        ["cases.hidden"] = "GET /api/cases/hidden",
        ["sync"] = "POST /api/sync",
        ["cases.list"] = "GET /api/cases/",
        ["groups.description"] = "PUT /api/groups/{id:guid}/description",
        ["groups.blind-opinions"] = "PUT /api/groups/{id:guid}/blind-opinions",
        ["groups.create"] = "POST /api/communities/{id:guid}/groups",
        ["cases.get"] = "GET /api/cases/{id:guid}",
        ["users.card"] = "GET /api/users/{id:guid}/card",
        ["cases.comment"] = "POST /api/cases/{id:guid}/comments",
        ["images.original"] = "GET /api/images/{id:guid}",
        ["images.thumbnail"] = "GET /api/images/{id:guid}/thumbnails/{size}",
        ["files.download"] = "GET /api/files/{id:guid}",
        ["files.preview"] = "GET /api/files/{id:guid}/preview",
        ["files.dzi"] = "GET /api/files/{id:guid}/dzi",
        ["files.tile"] = "GET /api/files/{id:guid}/dzi_files/{level}/{tile}",
        ["cases.create"] = "POST /api/groups/{id:guid}/cases",
        ["cases.create.own-group"] = "POST /api/groups/{id:guid}/cases",
        ["cases.edit"] = "PUT /api/cases/{id:guid}",
        ["cases.publish"] = "POST /api/cases/{id:guid}/publish",
        ["cases.unpublish"] = "POST /api/cases/{id:guid}/unpublish",
        ["cases.discard"] = "DELETE /api/cases/{id:guid}",
        ["cases.images.upload"] = "POST /api/cases/{id:guid}/images",
        ["cases.images.order"] = "PUT /api/cases/{id:guid}/images/order",
        ["cases.folders.create"] = "POST /api/cases/{id:guid}/folders",
        ["cases.folders.order"] = "PUT /api/cases/{id:guid}/folders/{folderId:guid}/order",
        ["cases.folders.remove"] = "DELETE /api/cases/{id:guid}/folders/{folderId:guid}",
        ["cases.images.remove"] = "DELETE /api/cases/{id:guid}/images/{imageId:guid}",
        ["cases.documents.edit"] = "PUT /api/cases/{id:guid}/documents/{documentId:guid}",
        ["cases.comment.edit"] = "PUT /api/cases/{id:guid}/comments/{commentId:guid}",
        ["cases.comment.lock"] = "POST /api/cases/{id:guid}/comments/{commentId:guid}/lock",
        ["cases.comment.delete"] = "DELETE /api/cases/{id:guid}/comments/{commentId:guid}",
        ["cases.comment-forms"] = "GET /api/cases/{id:guid}/comment-forms",
        ["value-sets.list"] = "GET /api/value-sets/",
        ["value-sets.codes"] = "GET /api/value-sets/{id}/codes",
        ["value-sets.titles"] = "GET /api/value-sets/{id}/titles",
        ["groups.comment-types"] = "PUT /api/groups/{id:guid}/comment-types/{type}",
        ["communities.comment-types"] = "PUT /api/communities/{id:guid}/comment-types/{type}",
        ["communities.task-settings"] = "PUT /api/communities/{id:guid}/task-settings",
        ["cases.hidden-opinions"] = "POST /api/cases/{id:guid}/hidden-opinions",
        ["settings.comment-grace"] = "PUT /api/admin/settings/communities/{id:guid}/comment-grace-time",
        ["trash.list"] = "GET /api/admin/trash/",
        ["trash.purge"] = "DELETE /api/admin/trash/{id:guid}",
        ["legacy.groups"] = "GET /api/dev/legacy-import/groups",
        ["legacy.start"] = "POST /api/dev/legacy-import/groups/{legacyId:int}/import",
        ["legacy.runs"] = "GET /api/dev/legacy-import/runs",
        ["legacy.run"] = "GET /api/dev/legacy-import/runs/{id:guid}",
        ["apitokens.scopes"] = "GET /api/admin/api-tokens/scopes",
        ["apitokens.list"] = "GET /api/admin/api-tokens/",
        ["apitokens.create"] = "POST /api/admin/api-tokens/",
        ["apitokens.revoke"] = "DELETE /api/admin/api-tokens/{id:guid}",
        ["apitokens.usage"] = "GET /api/admin/api-tokens/usage",
        ["apitokens.log"] = "GET /api/admin/api-tokens/{id:guid}/log",
        ["questionnaires.list"] = "GET /api/admin/questionnaires/",
        ["questionnaires.create"] = "POST /api/admin/questionnaires/",
        ["questionnaires.get"] = "GET /api/admin/questionnaires/{id:guid}",
        ["questionnaires.settings"] = "PUT /api/admin/questionnaires/{id:guid}/settings",
        ["questionnaires.active"] = "PUT /api/admin/questionnaires/{id:guid}/active",
        ["questionnaires.versions"] = "GET /api/admin/questionnaires/{id:guid}/versions",
        ["questionnaires.version.add"] = "POST /api/admin/questionnaires/{id:guid}/versions",
        ["questionnaires.download"] = "GET /api/admin/questionnaires/{id:guid}/download",
        ["communities.general-form.get"] = "GET /api/communities/{id:guid}/general-form",
        ["communities.general-form.set"] = "PUT /api/communities/{id:guid}/general-form",
        ["groups.general-form"] = "GET /api/groups/{id:guid}/general-form",
        ["communities.questionnaire-links.get"] = "GET /api/communities/{id:guid}/questionnaire-links",
        ["communities.questionnaire-links.put"] = "PUT /api/communities/{id:guid}/questionnaire-links",
        ["communities.questionnaires.list"] = "GET /api/communities/{id:guid}/questionnaires",
        ["communities.questionnaires.get"] = "GET /api/communities/{id:guid}/questionnaires/{questionnaireId:guid}",
        ["communities.questionnaire-links.text"] = "PUT /api/communities/{id:guid}/questionnaire-links/{questionnaireId:guid}/text",
        ["communities.value-sets.get"] = "GET /api/communities/{id:guid}/value-sets",
        ["communities.value-sets.put"] = "PUT /api/communities/{id:guid}/value-sets",
        ["groups.questionnaire-links.get"] = "GET /api/groups/{id:guid}/questionnaire-links",
        ["groups.questionnaire-links.put"] = "PUT /api/groups/{id:guid}/questionnaire-links",
        ["groups.case-template"] = "PUT /api/groups/{id:guid}/case-template",
        ["cases.responses.get"] = "GET /api/cases/{id:guid}/responses",
        ["cases.responses.put"] = "PUT /api/cases/{id:guid}/responses/{questionnaireId:guid}",
        ["cases.body-site"] = "PUT /api/cases/{id:guid}/body-site",
        ["cases.title-suggestion"] = "GET /api/cases/{id:guid}/title-suggestion",
        ["case-template-preview"] = "POST /api/case-template-preview",
        ["cases.responses.delete"] = "DELETE /api/cases/{id:guid}/responses/{questionnaireId:guid}",
        ["groups.forms"] = "GET /api/groups/{id:guid}/forms",
        ["groups.body-site-qualifiers"] = "GET /api/groups/{id:guid}/body-site-qualifiers",
        ["groups.case-types"] = "PUT /api/groups/{id:guid}/case-types",
        ["users.message"] = "POST /api/users/{id:guid}/messages",
        ["feedback.send"] = "POST /api/feedback",
        ["feedback.search"] = "POST /api/admin/feedback/search",
        ["feedback.new-count"] = "GET /api/admin/feedback/new-count",
        ["feedback.export"] = "POST /api/admin/feedback/export",
        ["feedback.delete"] = "POST /api/admin/feedback/delete",
        ["news.list"] = "GET /api/news/",
        ["news.get"] = "GET /api/news/{id:guid}",
        ["pages.get"] = "GET /api/pages/{name}",
        ["news.admin-list"] = "GET /api/admin/news/",
        ["news.admin-counts"] = "GET /api/admin/news/counts",
        ["news.create"] = "POST /api/admin/news/",
        ["news.edit"] = "PUT /api/admin/news/{id:guid}",
        ["news.delete"] = "DELETE /api/admin/news/{id:guid}",
        ["pages.admin-list"] = "GET /api/admin/pages/",
        ["pages.create"] = "POST /api/admin/pages/",
        ["pages.edit"] = "PUT /api/admin/pages/{name}",
        ["pages.delete"] = "DELETE /api/admin/pages/{name}",
    };

    // Everything needs a login (the fallback policy); these, and only these, are open. A new anonymous endpoint must be
    // added here on purpose.
    public static readonly IReadOnlyList<string> Anonymous =
    [
        "ANY /health",
        "POST /api/account/register",
        "POST /api/account/confirm-email",
        "POST /api/account/confirm-email/resend",

        // EMAIL3: the link to a new address must work in a browser that is not signed in (the phone). The token (bound to the address and the security stamp) is the
        // proof; the route is under the per-address `Account` rate limit, never signs anyone in, and answers every failure the same (OwnEmailChangeTests).
        "POST /api/account/email/confirm",
        "POST /api/account/login",
        "POST /api/account/logout",
        "POST /api/account/password/forgot",
        "POST /api/account/password/reset",
        "POST /api/account/password/legacy",
        "GET /api/account/password-rules",
        "GET /api/account/google/",
        "GET /api/account/google/callback",
        "POST /api/account/google/complete",
        "GET /api/account/google/pending",
        "GET /api/account/oidc/",
        "GET /api/account/oidc/callback",
        "POST /api/account/oidc/complete",
        "GET /api/account/oidc/pending",
        "GET /api/account/external-providers",
        "GET /api/c/{slug}",
        "GET /api/system/status",
        "GET /api/terms/current",
        "GET /api/registration",
        "GET /api/news/",
        "GET /api/news/{id:guid}",
        "GET /api/pages/{name}",

        // MOB1: the app has no session when it pairs (the code is the proof) or asks for the version; DeviceTests, DeviceScopeTests.
        "GET /api/version",
        "POST /api/devices/pair",

        // CR1: the room's member routes. A guest has no account, so these are open to the policy and decide themselves (RoomCallers):
        // a signed-in caller must be able to act and have accepted the terms; a caller who is no member of a live room, anonymous or
        // not, gets the one 404 Room.NotFound. The invitation token is only ever read by join. Rule tables J, R, S, G in RoomTests.
        "POST /api/rooms/{id:guid}/join",
        "GET /api/rooms/{id:guid}",
        "GET /api/rooms/{id:guid}/stream",
        "POST /api/rooms/{id:guid}/leave",
        "POST /api/rooms/{id:guid}/audio/credentials",
        "POST /api/rooms/{id:guid}/audio/join",
        "POST /api/rooms/{id:guid}/audio/leave",
        "POST /api/rooms/{id:guid}/audio/signal",
        "POST /api/rooms/{id:guid}/audio/switch",

        // ROOMCHAT1: the room's chat, any member with an open stream (RoomChatTests).
        "POST /api/rooms/{id:guid}/chat",
        "POST /api/rooms/{id:guid}/sync",
        "POST /api/rooms/{id:guid}/presenter",
        "GET /api/rooms/{id:guid}/case-view",
        "GET /api/rooms/{id:guid}/media/images/{imageId:guid}",
        "GET /api/rooms/{id:guid}/media/images/{imageId:guid}/thumbnails/{size}",
        "GET /api/rooms/{id:guid}/media/files/{fileId:guid}/dzi",
        "GET /api/rooms/{id:guid}/media/files/{fileId:guid}/dzi_files/{level}/{tile}",
    ];

    // The signed-in owner's own account: every account that may act may call them (the authorizer's OwnAccount), and the
    // ban and lock tests cover their refusals.
    public static readonly IReadOnlyList<string> SelfService =
    [
        "GET /api/account/me",
        "GET /api/account/profile",
        "PUT /api/account/profile",
        "GET /api/cases/counts",
        "POST /api/account/password/change",

        // EMAIL3: asking for a new address of one's own account (current password; a system admin also the verified code). OwnEmailChangeTests, AdminTwoFactorTests.
        "POST /api/account/email/change",
        "POST /api/account/terms",

        // ADMIN2FA1: a system admin's own authenticator app and the code of the session; any other signed-in caller gets 403 Authorization.Forbidden
        // (AdminTwoFactorTests, Enrolment_AccountWithoutPassword_AndOtherCallers_AreRefused). No route names another account.
        "GET /api/account/two-factor/",
        "POST /api/account/two-factor/setup",
        "POST /api/account/two-factor/confirm",
        "POST /api/account/two-factor/verify",
        "POST /api/account/two-factor/disable",
        "POST /api/account/two-factor/recovery-codes",
        "GET /api/notifications/",
        "GET /api/notifications/unread-count",
        "POST /api/notifications/{id:guid}/read",
        "POST /api/notifications/read-all",
        "DELETE /api/notifications/{id:guid}",
        "GET /api/notifications/stream",

        // NOTIF1: the caller's own notification settings; no route names another person (NotificationSubscriptionTests, rule table G4).
        "GET /api/users/me/notification-settings",
        "PUT /api/users/me/notification-settings",
        "GET /api/users/me/group-subscriptions",
        "PUT /api/groups/{id:guid}/subscription",
        "DELETE /api/groups/{id:guid}/subscription",

        // TASK1a: tasks (the community's task settings are a matrix row). Every route asks the authorizer first (401, 403 for an account that cannot act); who may do what, and the 404 for a case or task the
        // caller does not see, are in TaskAssignmentTests (rule tables W and T). Cookie sessions only: no route carries a device or API-token mark.
        "POST /api/cases/{id:guid}/tasks",
        "POST /api/cases/{id:guid}/tasks/take",
        "GET /api/cases/{id:guid}/task-candidates",
        "POST /api/cases/{id:guid}/tasks/follow-up",
        "GET /api/tasks/mine",
        "GET /api/tasks/waiting-count",
        "POST /api/tasks/{id:guid}/accept",
        "POST /api/tasks/{id:guid}/decline",
        "POST /api/tasks/{id:guid}/return",
        "POST /api/tasks/{id:guid}/complete",
        "POST /api/tasks/{id:guid}/cancel",
        "GET /api/groups/{id:guid}/tasks",

        // AI1a: the sender's own draft only (404 for every other case, 409 while assist is off, 422 for a leak, 503 for a cap or a model failure): CaseAssistEndpointTests. A
        // cookie session only: no device or API token mark.
        "POST /api/cases/{id:guid}/assist",

        // MOB1: the owner's own devices (a signed-in web session, can act; a device token never reaches the first three: DeviceScopeTests and DeviceTests).
        "POST /api/devices/pairing-codes",
        "GET /api/devices/",
        "GET /api/devices/self",
        "DELETE /api/devices/{id:guid}",

        // ACCT1: the tokens that act as the caller: list and revoke their own (404 for any other id); a cookie session only, no device or API token mark (OwnApiTokenTests).
        "GET /api/account/api-tokens",
        "DELETE /api/account/api-tokens/{id:guid}",

        // MOB2: a device removes itself (the one device a bearer token may remove; DeviceBearerTests).
        "DELETE /api/devices/self",

        // PUSH1: a device sets or clears the push token of its own row (the token's device claim; no id in the route; PushTests).
        "PUT /api/devices/self/push-token",
        "DELETE /api/devices/self/push-token",

        // UPLINK1: the case's upload links. Create, list and revoke are for a cookie session that may upload to the case (the creator, the owner while a member, the group's moderators, the
        // community's admins, a system admin: 403 for a reader who is none of them, 404 for whoever does not see the case); no device, API token or link mark. The limits are readable by any
        // account that can act, and by a link and an API token with cases:read (UploadLinkTests, UploadLinkScopeTests).
        "POST /api/cases/{id:guid}/upload-links/",
        "GET /api/cases/{id:guid}/upload-links/",
        "DELETE /api/cases/{id:guid}/upload-links/{linkId:guid}",
        "GET /api/upload-link/self",
        "GET /api/upload-limits",

        // UPRES1: the resumable upload. Start asks the case's upload right (UploadLinkAccess, as the normal upload does), every other call finds the session by its random id and answers 404 unless the caller is
        // the session's creator; the right is asked again at each call (ResumableUploadTests). A cookie session, an API token with cases:write or a link of the creator's own case; no device mark.
        "POST /api/cases/{id:guid}/uploads",
        "GET /api/uploads/{uploadId:guid}",
        "PUT /api/uploads/{uploadId:guid}/chunks/{index:int}",
        "POST /api/uploads/{uploadId:guid}/complete",
        "DELETE /api/uploads/{uploadId:guid}",

        // CR1: the owner's room routes (signed in, can act; the owner and membership rules are in RoomTests, rule tables C, I, S, R).
        "POST /api/rooms/",
        "GET /api/rooms/mine",
        "POST /api/rooms/{id:guid}/case",
        "GET /api/rooms/{id:guid}/cases",
        "POST /api/rooms/{id:guid}/invite",
        "POST /api/rooms/{id:guid}/close",
    ];

    // The terms gate lets an account that must accept the terms call these, and only these (A6 default).
    public static readonly IReadOnlyList<string> AllowedBeforeTerms =
    [
        "GET /api/account/me",
        "POST /api/account/logout",
        "POST /api/account/terms",
        "GET /api/terms/current",

        // MOB2: a device ends itself even while the account must accept the terms (it only ends access).
        "DELETE /api/devices/self",
    ];

    public static HttpStatusCode Expected(string endpoint, MatrixActor actor)
    {
        var entry = Endpoints[endpoint];
        if (entry.Allowed.HasFlag(Allowed.Anonymous))
        {
            return entry.Success;
        }

        if (actor == MatrixActor.Anonymous)
        {
            return HttpStatusCode.Unauthorized;
        }

        // R34: a scene fact, not derived: the matrix's community member is no member of the scene's Own group (only the target User
        // is), so the group is not theirs to see. If the scene ever adds that actor to the Own group, this row must go.
        if (endpoint == "cases.create.own-group" && actor == MatrixActor.CommunityMember)
        {
            return HttpStatusCode.NotFound;
        }

        if ((entry.Allowed & Allowed.ContentWriter) != 0)
        {
            if (actor is not (MatrixActor.CommunityMember or MatrixActor.CommunityAdminOwn or MatrixActor.SystemAdmin or MatrixActor.DeveloperAdmin))
            {
                return HttpStatusCode.NotFound;
            }

            var may = entry.Allowed.HasFlag(Allowed.ContentEditor)
                ? actor is MatrixActor.CommunityAdminOwn or MatrixActor.SystemAdmin or MatrixActor.DeveloperAdmin
                : entry.Allowed.HasFlag(Allowed.GroupMember) && actor is MatrixActor.CommunityMember or MatrixActor.CommunityAdminOwn or MatrixActor.SystemAdmin or MatrixActor.DeveloperAdmin;
            return may ? entry.Success : HttpStatusCode.Forbidden;
        }

        // Members cannot apply: the scene makes these two members of the community they apply to.
        if (endpoint == "applications.apply" && actor is MatrixActor.CommunityMember or MatrixActor.CommunityAdminOwn)
        {
            return HttpStatusCode.Conflict;
        }

        var allowed = entry.Allowed.HasFlag(Allowed.AnySignedIn)
            || (actor == MatrixActor.SystemAdmin && entry.Allowed.HasFlag(Allowed.SystemAdmin))
            || (actor == MatrixActor.CommunityAdminOwn && entry.Allowed.HasFlag(Allowed.CommunityAdmin))
            || (actor is MatrixActor.CommunityAdminOwn or MatrixActor.CommunityAdminOther && entry.Allowed.HasFlag(Allowed.AnyCommunityAdmin))
            || (actor == MatrixActor.Developer && entry.Allowed.HasFlag(Allowed.Developer))
            || (actor == MatrixActor.QuestionnaireAdmin && entry.Allowed.HasFlag(Allowed.QuestionnaireAdmin))
            || (actor == MatrixActor.DeveloperAdmin
                && (entry.Allowed & (Allowed.SystemAdmin | Allowed.Developer | Allowed.DeveloperAndAdmin | Allowed.ContentReader)) != 0)
            || (actor is MatrixActor.CommunityMember or MatrixActor.CommunityAdminOwn or MatrixActor.SystemAdmin
                && entry.Allowed.HasFlag(Allowed.ContentReader));
        if (allowed)
        {
            return entry.Success;
        }

        return entry.Allowed.HasFlag(Allowed.ContentReader) || entry.Allowed.HasFlag(Allowed.HiddenFromOthers) ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden;
    }

    // With a target that does not exist: a caller with the right learns it (404), anyone else gets the same refusal
    // as for an existing target. The missing target is the most specific one: the user when the request names one
    // (the community exists), otherwise the community. Nobody is the admin of a community that does not exist, so a
    // community admin gets 403 there.
    public static HttpStatusCode ExpectedForMissingTarget(string endpoint, MatrixActor actor)
    {
        // Removing a member is one endpoint: a community admin may call it for their community, and whether the member
        // is an admin (system admin only) is known only after the lookup. A missing member is a 404 then, which tells
        // nothing the member list does not.
        if (endpoint == "members.remove-admin" && actor == MatrixActor.CommunityAdminOwn)
        {
            return HttpStatusCode.NotFound;
        }

        // N1a: an unknown recipient gets the same 403 as one who refuses (no oracle), whoever asks.
        if (endpoint == "users.message")
        {
            return actor == MatrixActor.Anonymous ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
        }

        // A case or group that does not exist is not seen by anyone.
        if ((Endpoints[endpoint].Allowed & Allowed.ContentWriter) != 0)
        {
            return actor == MatrixActor.Anonymous ? HttpStatusCode.Unauthorized : HttpStatusCode.NotFound;
        }

        var expected = Expected(endpoint, actor);
        if (expected is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return expected;
        }

        var entry = Endpoints[endpoint];
        if (entry.Allowed.HasFlag(Allowed.ContentReader))
        {
            return HttpStatusCode.NotFound;
        }

        // A group that does not exist has no home community, so managing it needs the system admin (P1a).
        var missingCommunity = MissingIsTheCommunity(endpoint) || IsGroupRoute(endpoint);
        return actor == MatrixActor.CommunityAdminOwn && missingCommunity && !entry.Allowed.HasFlag(Allowed.AnySignedIn)
            ? HttpStatusCode.Forbidden
            : HttpStatusCode.NotFound;
    }

    public static bool MissingIsTheCommunity(string endpoint)
    {
        var route = Endpoints[endpoint].Route;
        return route.Contains("{community}", StringComparison.Ordinal)
            && !route.Contains("{user}", StringComparison.Ordinal)
            && !route.Contains("{admin}", StringComparison.Ordinal)
            && !route.Contains("{application}", StringComparison.Ordinal)
            && endpoint != "members.add";
    }

    public static bool IsGroupRoute(string endpoint) =>
        Endpoints[endpoint].Route.Contains("group}", StringComparison.Ordinal);

    // Whether the scene needs groups, a case and an image.
    public static bool NeedsContent(string endpoint) =>
        endpoint.StartsWith("groups.", StringComparison.Ordinal)
        || endpoint.StartsWith("cases.", StringComparison.Ordinal)
        || endpoint.StartsWith("images.", StringComparison.Ordinal)
        || endpoint == "users.card"
        || endpoint.StartsWith("files.", StringComparison.Ordinal);

    // TEST2: about four actors per endpoint instead of eight: anonymous, a signed-in caller without the right, the actor(s)
    // with the right and a wrong admin (high, but not the one the rule names). Another actor stays only where it carries a rule
    // of its own on that endpoint. Dropped: DeveloperAdmin except on the legacy import (its Admin role is the SystemAdmin check),
    // and the plain User where a community member and a foreign admin are kept (both are refused wherever User is).
    //
    // QROLE1: the questionnaire admin is added to every endpoint that is not open to every signed-in caller, so the matrix shows the expected
    // deny (403, or 404 where content is hidden) everywhere except the questionnaires (AccessRulesQuestionnaireAdminTests covers every Permission).
    public static IReadOnlyList<MatrixActor> ActorsFor(string endpoint)
    {
        var actors = RuleActorsFor(endpoint);
        var allowed = Endpoints[endpoint].Allowed;
        return allowed.HasFlag(Allowed.Anonymous) || allowed == Allowed.AnySignedIn ? actors : [.. actors, MatrixActor.QuestionnaireAdmin];
    }

    private static IReadOnlyList<MatrixActor> RuleActorsFor(string endpoint)
    {
        var allowed = Endpoints[endpoint].Allowed;
        if (allowed.HasFlag(Allowed.Anonymous))
        {
            return [MatrixActor.Anonymous, MatrixActor.User];
        }

        if ((allowed & Allowed.ContentWriter) != 0)
        {
            return [MatrixActor.Anonymous, MatrixActor.CommunityMember, MatrixActor.CommunityAdminOther, MatrixActor.CommunityAdminOwn, MatrixActor.SystemAdmin];
        }

        if (allowed.HasFlag(Allowed.ContentReader))
        {
            return [MatrixActor.Anonymous, MatrixActor.CommunityMember, MatrixActor.CommunityAdminOther, MatrixActor.SystemAdmin];
        }

        if (allowed.HasFlag(Allowed.CommunityAdmin))
        {
            return [MatrixActor.Anonymous, MatrixActor.CommunityMember, MatrixActor.CommunityAdminOther, MatrixActor.CommunityAdminOwn, MatrixActor.SystemAdmin];
        }

        if (allowed.HasFlag(Allowed.AnyCommunityAdmin))
        {
            return [MatrixActor.Anonymous, MatrixActor.User, MatrixActor.CommunityAdminOther, MatrixActor.SystemAdmin];
        }

        if (allowed.HasFlag(Allowed.HiddenFromOthers))
        {
            return [MatrixActor.Anonymous, MatrixActor.User, MatrixActor.CommunityAdminOwn, MatrixActor.SystemAdmin];
        }

        if (allowed.HasFlag(Allowed.DeveloperAndAdmin))
        {
            return [MatrixActor.Anonymous, MatrixActor.User, MatrixActor.Developer, MatrixActor.SystemAdmin, MatrixActor.DeveloperAdmin];
        }

        if (allowed.HasFlag(Allowed.Developer))
        {
            return allowed.HasFlag(Allowed.SystemAdmin)
                ? [MatrixActor.Anonymous, MatrixActor.User, MatrixActor.CommunityAdminOwn, MatrixActor.SystemAdmin, MatrixActor.Developer]
                : [MatrixActor.Anonymous, MatrixActor.User, MatrixActor.SystemAdmin, MatrixActor.Developer];
        }

        if (allowed.HasFlag(Allowed.SystemAdmin))
        {
            // E1: a developer who is no admin gets 403 on the mail pages (the one place that rule is written down).
            return endpoint.StartsWith("mail.", StringComparison.Ordinal)
                ? [MatrixActor.Anonymous, MatrixActor.User, MatrixActor.CommunityAdminOwn, MatrixActor.SystemAdmin, MatrixActor.Developer]
                : [MatrixActor.Anonymous, MatrixActor.User, MatrixActor.CommunityAdminOwn, MatrixActor.SystemAdmin];
        }

        // Any signed-in caller: applying has the member's own 409.
        return endpoint == "applications.apply"
            ? [MatrixActor.Anonymous, MatrixActor.User, MatrixActor.CommunityMember]
            : [MatrixActor.Anonymous, MatrixActor.User];
    }

    // The Postgres sample: one or two endpoints per kind of rule and per query shape that touches the provider (reasons in
    // the TEST2 report (project archive)). Sqlite runs every endpoint.
    public static readonly IReadOnlyList<string> PostgresSample =
    [
        "entry-page", "applications.apply", "users.search", "users.ban", "users.profile.get", "members.add",
        "communities.edit", "communities.member-rows.search", "groups.admin-list", "groups.get", "cases.get", "cases.list",
        "cases.edit", "cases.create.own-group", "cases.discard", "cases.comment", "groups.settings", "legacy.runs",
        "feedback.search", "mail.queue", "errors.get",
    ];

    public static TheoryData<string, MatrixActor> AllCases() => CasesOf(Endpoints.Keys);

    public static TheoryData<string, MatrixActor> SampleCases() => CasesOf(PostgresSample);

    public static TheoryData<string, MatrixActor> MissingTargetCases() => MissingOf(Endpoints.Keys);

    public static TheoryData<string, MatrixActor> SampleMissingTargetCases() => MissingOf(PostgresSample);

    private static TheoryData<string, MatrixActor> CasesOf(IEnumerable<string> endpoints)
    {
        var data = new TheoryData<string, MatrixActor>();
        foreach (var endpoint in endpoints)
        {
            foreach (var actor in ActorsFor(endpoint))
            {
                data.Add(endpoint, actor);
            }
        }

        return data;
    }

    private static TheoryData<string, MatrixActor> MissingOf(IEnumerable<string> endpoints)
    {
        var data = new TheoryData<string, MatrixActor>();
        foreach (var endpoint in endpoints.Where(e => Endpoints[e].HasTarget))
        {
            // QROLE1: a refused questionnaire admin answers the same with a missing target (the 403 comes first); only where it is allowed.
            foreach (var actor in ActorsFor(endpoint).Where(a => a != MatrixActor.Anonymous
                && (a != MatrixActor.QuestionnaireAdmin || Endpoints[endpoint].Allowed.HasFlag(Allowed.QuestionnaireAdmin))))
            {
                data.Add(endpoint, actor);
            }
        }

        return data;
    }
}
