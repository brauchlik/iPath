import type { QuestionnaireResponse } from '../questionnaires/fhir';

export interface TermsText {
  version: number;
  text: string;
}

export interface RegistrationPage {
  open: boolean;
  id: string | null;
  slug: string | null;
  name: string | null;
  generalTerms: TermsText | null;
  communityTerms: TermsText | null;
}

// identifier: the email or the user name (api-for-ui.md §2).
export interface LoginRequest {
  identifier: string;
  password: string;
  rememberMe: boolean;
}

export interface RegisterRequest {
  email: string;
  password: string;
  userName: string;
  firstName: string;
  familyName: string;
  message: string | null;
  generalTermsVersion: number | null;
  communityTermsVersion: number | null;
}

export interface ConfirmEmailRequest {
  userId: string;
  token: string;
}

export interface Me {
  account: {
    id: string;
    userName: string;
    email: string;
    roles: string[];
    hasPassword: boolean;
    externalLogins: string[];
    termsRequired: boolean;
  };
  profile: {
    firstName: string | null;
    familyName: string | null;
    initials: string | null;
    // UIMOB2: the account language (en, de, fr), null when none is set.
    language: string | null;
    // The profile's version token: another save (the language chosen in the menu) moves it.
    version: string;
    completeness: { complete: boolean; missing: string[] };
  };
  memberships: { communityId: string; name: string; slug: string; role: 'Member' | 'Admin' }[];
  pendingApplications: { communityId: string; name: string; slug: string; appliedOn: string }[];
}

// api-for-ui.md §7 (P1a): groups, cases, comments, images.
export type MembershipMode = 'Own' | 'Inherit';
export type CaseState = 'Draft' | 'Published' | 'Unpublished' | 'Removed';

export type BlindOpinionsMode = 'Never' | 'Optional' | 'Default';

export interface GroupSummary {
  id: string;
  name: string;
  communityId: string;
  communityName: string;
  communitySlug: string;
  membershipMode: MembershipMode;
  access: { isMember: boolean; isModerator: boolean; canManage: boolean; canConfigure: boolean; canStartCase: boolean };
  // Published cases that are new or have new comments for the caller.
  unreadCount: number;
  // Published cases of the group the caller can see.
  totalCount: number;
  // UIMOB3: the two reasons behind unreadCount, counted apart: published cases the caller never opened, and published cases with new comments
  // (a case can be in both). Absent on a group's details and in a list a phone kept offline before they existed: read as 0.
  newCasesCount?: number;
  newCommentsCount?: number;
}

// LIVE1: one group's numbers and the caller's two sidebar badges (GET /api/groups/{id}/counts), the answer to a live event.
export interface GroupCounts {
  groupId: string;
  unreadCount: number;
  totalCount: number;
  newCasesCount: number;
  newCommentsCount: number;
  totals: { newCases: number; newComments: number };
}

export interface GroupDetails extends GroupSummary {
  // userName: display-safe (null: an address-shaped user name and no full name, NAMES1): show "iPath user".
  moderators: { userId: string; userName: string | null }[];
  members: { userId: string; userName: string | null }[] | null;
  memberCount: number;
  // The short text of the group's block, null when there is none.
  description: string | null;
  // Never: no blind switch for cases; Optional: offered, new cases start off; Default: offered, new cases start on.
  blindOpinions: BlindOpinionsMode;
  // W1: the group's template for the free text of a new case, null when it has none; and whether its community has a General form.
  caseTemplate: string | null;
  hasGeneralForm: boolean;
  // W2: the case-type chips of the wizard (empty: the built chips).
  caseTypes: string[];
  // K1a: per case-level comment type, the group's own switch (null: the community's) and the value that counts.
  // K1c: the same for the morphology field (on or off, no code list), and the value sets the group chose (null: the community's) with the ones that count.
  commentTypes: { type: CommentType; own: boolean | null; effective: boolean; ownMorphology: boolean | null; effectiveMorphology: boolean }[];
  valueSets: ValueSetChoice;
  // TASK1a: the group's own task settings (null: the community's) and the ones that count (api-for-ui.md section 7r).
  tasks?: TaskSettings;
  // AI1b (api-for-ui.md section 7t): caseAssist is what the wizard goes by (system on, group on, a usable provider, external allowed); caseAssistSetting is the group's own switch.
  caseAssist?: boolean;
  caseAssistSetting?: { on: boolean; model: string | null };
  // WSI1 (api-for-ui.md section 7y): Slide Scan upload: the group's own value (null: as the community) and the value that counts.
  slideScan?: { own: boolean | null; effective: boolean; community: boolean };
  // CFIELD1 (api-for-ui.md section 7y2): whether the wizard and case edit offer a case type / a subtitle (effective values, already resolved; absent = shown), and the group's own switches for the settings page.
  showCaseType?: boolean;
  showSubtitle?: boolean;
  caseFields?: { showCaseType: { own: boolean | null; effective: boolean; community: boolean }; showSubtitle: { own: boolean | null; effective: boolean; community: boolean } };
  // X12: the version this page was loaded with; the next save carries it (409 Conflict.Concurrency when someone saved in between).
  version: number;
}

// TASK1a: the strategy is its name; own values are null while the group (or community) inherits, effective ones are what counts.
export type TaskStrategy = 'None' | 'SelfService' | 'AutoAssign' | 'Moderated' | 'SelfOrModerated';

export interface TaskSettings {
  strategy: TaskStrategy | null;
  effectiveStrategy: TaskStrategy;
  timeoutHours: number | null;
  effectiveTimeoutHours: number;
  maxAttempts: number | null;
  effectiveMaxAttempts: number;
}

// TASK1a/b (api-for-ui.md section 7r): a task, its state and what the caller may do with it.
export type TaskType = 'DiagnosticReview' | 'FollowUp';
export type TaskMode = 'Self' | 'Auto' | 'Moderator' | 'Direct';
export type TaskState = 'Proposed' | 'Accepted' | 'Completed' | 'Declined' | 'Expired' | 'Returned' | 'Cancelled';
export type TaskAction = 'Accept' | 'Decline' | 'Complete' | 'Return' | 'Cancel';
export type TaskAutoStatus = 'None' | 'Waiting' | 'Exhausted' | 'NoCandidate';

// One person of the Assign dialog's list (GET /api/cases/{id}/task-candidates): match as the automatic assignment ranks them (other: a consultant whose
// body-site filter does not match the case; moderator: no consultant), the workload, and why they are not proposed (declined: declined, returned or let an
// earlier task of this case expire).
export type TaskCandidateMatch = 'specialist' | 'generalist' | 'other' | 'moderator';
export type TaskCandidateExclusion = 'owner' | 'openTask' | 'declined';

export interface TaskCandidate {
  userId: string;
  name: string;
  organisation: string | null;
  match: TaskCandidateMatch;
  openReviewTasks: number;
  lastGivenOn: string | null;
  excluded: TaskCandidateExclusion | null;
  isModerator: boolean;
}

export interface Task {
  id: string;
  caseId: string;
  type: TaskType;
  mode: TaskMode;
  state: TaskState;
  assignee: Person;
  assigner: Person | null;
  note: string | null;
  reason: string | null;
  deadline: string | null;
  attempt: number;
  createdOn: string;
  acceptedOn: string | null;
  closedOn: string | null;
  actions: TaskAction[];
}

// The case of a task row: title, body site, group name and owner only while the caller sees the case now.
export interface TaskRowCase {
  caseId: string;
  groupId: string;
  title: string | null;
  bodySiteCode: string | null;
  groupName: string | null;
  owner: Person | null;
  publishedOn: string | null;
}

export interface TaskRow {
  task: Task | null;
  case: TaskRowCase;
  lastState: TaskState | null;
  attempts: number;
  autoStatus: TaskAutoStatus;
}

export interface TaskPage {
  items: TaskRow[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export type MyTaskTab = 'waiting' | 'inProgress' | 'done';
export type TaskCounts = Record<MyTaskTab, number>;

export interface MyTasks {
  page: TaskPage;
  counts: TaskCounts;
}

export type GroupTaskView = 'open' | 'unassigned' | 'history';

// The task state on the case page, for everyone who sees the case: no note, no reason, no comment.
export interface CaseTask {
  id: string;
  type: TaskType;
  mode: TaskMode;
  state: TaskState;
  assignee: Person;
  attempt: number;
  createdOn: string;
  deadline: string | null;
  myActions: TaskAction[];
}

export interface CaseTasks {
  open: CaseTask[];
  can: { assign: boolean; take: boolean; requestFollowUp: boolean };
}

// K1c: a value set id of each kind; own: null inherits (a group the community's, the community the system default); effective: what counts.
export interface ValueSetChoice {
  morphology: string | null;
  topography: string | null;
  effectiveMorphology: string;
  effectiveTopography: string;
}

// What the group's settings panel saves (and hands back to the page that shows it).
export type GroupSettingsValues = Pick<GroupDetails, 'name' | 'description' | 'blindOpinions' | 'caseTemplate' | 'caseTypes' | 'commentTypes' | 'valueSets' | 'tasks' | 'caseAssistSetting' | 'slideScan' | 'caseFields' | 'version'>;

// api-for-ui.md §7.11: a business card only. Profile fields the person left empty are null.
export interface PersonCard {
  userId: string;
  name: string | null;
  title: string | null;
  organisation: string | null;
  place: string | null;
  specialisation: string | null;
  // N1a: show "Send message" only then (the person can act, allows messages and is not the caller); the server decides anyway.
  canMessage: boolean;
  // N1b: the year only ("iPath member since").
  memberSince: number | null;
}

// TASK1a/b: the eight task kinds are case events; the text is worded by the UI from the kind.
export type TaskNotificationKind = 'TaskProposed' | 'TaskAssigned' | 'TaskDeclined' | 'TaskReturned' | 'TaskExpired' | 'TaskCompleted' | 'TaskCancelled' | 'TaskUnassigned';
export type NotificationKind = 'Message' | 'CaseComment' | 'CaseNew' | TaskNotificationKind;

export type NotificationFilter = 'All' | 'Messages' | 'Cases';

// text: a message's plain text (render as text only), null for a case event. caseTitle, groupId, groupName: only while the reader sees the case.
export interface AppNotification {
  id: string;
  kind: NotificationKind;
  text: string | null;
  actor: Person | null;
  caseId: string | null;
  caseTitle: string | null;
  groupId: string | null;
  groupName: string | null;
  createdOn: string;
  read: boolean;
}

export interface NotificationPage {
  items: AppNotification[];
  nextCursor: string | null;
}

// NOTIF1 (api-for-ui.md §7e): the default body-site filter and one group's subscription.
export interface NotificationSettings {
  bodySiteCodes: string[];
  profileVersion: string;
  emailTaskAlerts: boolean;
  // NOTIF2: the default case-type filter (empty: every case type) and the language of the new-case mail (null: English).
  caseTypes: string[];
  mailLanguage: string | null;
  // NOTIF3: the two opt-in mail switches of the profile (off by default): a mail for every new case of all my groups (a group's own choice beats it), and the unread-messages digest.
  emailNewCases: boolean;
  emailUnreadMessages: boolean;
  // NOTIF4: "include the case description in the mail" for all my groups (a group's own choice beats it); on by default.
  emailIncludesCaseContent: boolean;
}

export interface NotificationSources {
  newCase: boolean;
  commentOnAnyCase: boolean;
  commentOnMyCase: boolean;
  // NOTIF3: the e-mail channel, apart from the bell (the three above). In an answer: the value that counts (the group's own choice or the profile default).
  newCaseMail: boolean;
  // NOTIF4: the case description in the new-case mail. In an answer: the value that counts (the group's own choice or the profile default). It counts only while the community allows it.
  newCaseContent: boolean;
  // NOTIF5: an e-mail for a new comment on any case of the group, and for a new comment on my case. The group's own choice only (no profile default: false is off).
  // Always in an answer; in a request a missing field keeps the stored choice.
  commentOnAnyCaseMail: boolean;
  commentOnMyCaseMail: boolean;
}

export interface GroupSubscription {
  groupId: string;
  groupName: string;
  communityName: string;
  sources: NotificationSources;
  useProfileFilter: boolean;
  filterCodes: string[];
  effectiveFilterCodes: string[];
  dailySummary: boolean;
  isDefault: boolean;
  // NOTIF2: the group's own case-type filter, the one that counts, and the group's own case-type list (extra choices beside the built-in types).
  caseTypes: string[];
  effectiveCaseTypes: string[];
  groupCaseTypes: string[];
  // NOTIF3: true while the group's e-mail for new cases follows the profile default; false when this group has its own choice (sources.newCaseMail).
  mailUsesProfile: boolean;
  // NOTIF4: the same for the case description in the mail; communityAllowsContent says whether the group's community lets mails carry it (off: the choice is kept and ignored).
  contentUsesProfile: boolean;
  communityAllowsContent: boolean;
}

export type GroupSubscriptionValues = Pick<GroupSubscription, 'sources' | 'useProfileFilter' | 'filterCodes' | 'dailySummary' | 'caseTypes' | 'mailUsesProfile' | 'contentUsesProfile'>;

export interface UnreadCount {
  total: number;
  messages: number;
  cases: number;
  // TASK1a: tasks proposed to the caller that they may still act on; left out while 0.
  tasksWaiting?: number;
}

// userName: null when the user name looks like an address and there is no full name (N1b, rule A1): show "iPath user".
export interface Person {
  userId: string;
  userName: string | null;
  city: string | null;
}

// isNew: never opened by the caller; newComments: comments of others since the caller's last visit (hidden blind opinions never count).
export interface BodySiteQualifier {
  axis: string;
  code: string;
  system: string;
  title?: string | null;
}

export interface BodySiteQualifierOption {
  code: string;
  system: string;
  display: string;
}

export interface BodySiteQualifierAxis {
  axis: string;
  title: string;
  options: BodySiteQualifierOption[];
}

export interface CaseListItem {
  id: string;
  title: string;
  subtitle?: string | null;
  accessionNo?: string | null;
  caseType?: string | null;
  bodySiteCode?: string | null;
  // The code's name in the language asked for (the group's topography value set); null when the server holds none.
  bodySiteTitle?: string | null;
  bodySiteQualifiers?: BodySiteQualifier[];
  // Images as the case view counts them (slides included); visible comments only.
  imageCount?: number;
  commentCount?: number;
  state: CaseState;
  enteredOn: string;
  owner: Person;
  isNew: boolean;
  newComments: number;
  groupId: string;
  groupName: string;
  // False: the caller's own case that it may no longer open (left or banned in the group); shown, not linked.
  canOpen?: boolean;
}

// nextCursor: pass as `after` for the following items (keyset); unreadCount: the group's unread cases whatever the filters.
export interface CasePage {
  items: CaseListItem[];
  page: number;
  pageSize: number;
  totalCount: number;
  unreadCount: number;
  nextCursor: string | null;
  // True when any case of the whole filtered list (not only this page) has the value.
  hasAccessionNo?: boolean;
  hasBodySite?: boolean;
  hasCaseType?: boolean;
}

export interface HiddenCase {
  id: string;
  title: string;
  state: CaseState;
  enteredOn: string;
  groupId: string;
  groupName: string;
}

// Previous / Next of a case in its group's list (api-for-ui.md §7.3); position counts the visible cases only.
export interface CaseNeighbours {
  previousId: string | null;
  nextId: string | null;
  position: number;
}

export type FileKind = 'Image' | 'Wsi' | 'File';

export interface Thumbnails {
  small: string;
  medium: string;
  large: string;
}

// A stored file of the case (api-for-ui.md §7.5): an image, a slide (Wsi: .dzi.zip, pyramid TIFF or SVS) or any other file.
// original: the inline address of an image, the download address of the others; download: always the attachment address.
// thumbnails: null for a plain File.
export interface CaseImage {
  id: string;
  position: number;
  originalFileName: string;
  contentType: string;
  size: number;
  original: string;
  thumbnails: Thumbnails | null;
  // false: no original is stored (yet); the image addresses answer the placeholder (api-for-ui.md §7.5).
  available: boolean;
  kind: FileKind;
  download: string;
}

export interface CaseComment {
  id: string;
  author: Person;
  text: string;
  postedOn: string;
  // P1d: the document (image, folder, external slide) of the case the comment is about; null for the case.
  documentId: string | null;
  // D1 (api-for-ui.md §7.10): locked = its author locked it or its grace time ended; canEdit / editableUntil / canLock:
  // what the caller may do with it (editableUntil only while the author's grace time is what allows the edit).
  locked: boolean;
  canEdit: boolean;
  editableUntil: string | null;
  canLock: boolean;
  // CGRACE1: the caller's own comment while its grace time runs is a draft only they see; publishAt: when it is published. Absent/false/null otherwise.
  isDraft?: boolean;
  publishAt?: string | null;
  // K1a: null for a removed comment (a tombstone: no text, no type). removedBy: who removed it. canDelete: what the caller may do.
  type: CommentType | null;
  removed: boolean;
  removedBy: 'Author' | 'Manager' | 'Import' | null;
  canDelete: boolean;
  // K1b: an ICD-O morphology code from the type's value set; null for none (and for a tombstone).
  morphologyCode?: string | null;
  // VIEW1: the visible area of a slide the comment was written on (fractions 0..1 of the image), with a small JPEG of it as base64;
  // null for every comment without a view and for a tombstone.
  viewRegion?: ViewRegion | null;
  // K1b: the answers of the comment's form (JSON text, untrusted: only parseResponse, LhcForm and responseToText read it); the form itself is
  // in CaseDetails.commentForms / RevealedOpinions.commentForms under versionId.
  form?: CommentForm | null;
}

export interface ViewRegion {
  x: number;
  y: number;
  width: number;
  height: number;
  thumbnail?: string | null;
}

export interface CommentForm {
  questionnaireId: string;
  versionId: string;
  response: string;
}

export interface CommentFormVersion {
  versionId: string;
  questionnaireId: string;
  name: string;
  versionNumber: number;
  textMode: 'AnswerList' | 'Template' | 'Summary';
  templates: { language: string; text: string }[];
  questionnaire: string;
}

// K1a (principles §16): Note is on an image only; the other three are on the case.
export type CommentType = 'Note' | 'Comment' | 'FinalAssessment' | 'FollowUp';

export interface RevealedOpinions {
  comments: CaseComment[];
  commentForms?: CommentFormVersion[];
}

// A case's document tree (api-for-ui.md §7.4). More kinds may come; an unknown kind is shown as a plain entry.
// title and description: of a folder, an external slide, or (V1a) the optional ones of an image, slide or file.
export interface DocumentNode {
  id: string;
  kind: string; // 'Folder' | 'Image' | 'Wsi' | 'File' | 'ExternalSlide' today
  title: string | null;
  description: string | null;
  // Stored files: the stain, set by hand in Edit image.
  stain: string | null;
  // Imported images: the old iPath's magnification text ("40", "100x", "."), at most 50 characters.
  magnification: string | null;
  image: CaseImage | null;
  // Wsi and File: the stored file (same shape as image, position 0).
  file: CaseImage | null;
  children: DocumentNode[];
  externalSlide: { url: string; host: string } | null;
}

export interface CaseDetails {
  id: string;
  groupId: string;
  groupName: string;
  communityId: string;
  communityName: string;
  title: string;
  subtitle: string | null;
  accessionNo: string | null;
  description: string | null;
  descriptionFormat: 'Plain' | 'LegacyHtml';
  caseType: string | null;
  bodySiteCode: string | null;
  bodySiteQualifiers?: BodySiteQualifier[];
  legacyType: string | null;
  state: CaseState;
  removalReason: string | null;
  enteredOn: string;
  publishedOn: string | null;
  owner: Person;
  images: CaseImage[];
  comments: CaseComment[];
  commentCount: number;
  // Blind opinions (D1): comments holds what the caller sees (their own always; the others' locked ones once their own is
  // locked). commentsHidden: no locked opinion of the caller yet; hiddenOpinionCount: the others' locked opinions not
  // shown; canRevealOpinions: a moderator or admin may ask for them ("Show hidden opinions", audited).
  commentsHidden: boolean;
  blindOpinions: boolean;
  hiddenOpinionCount: number;
  canRevealOpinions: boolean;
  canComment: boolean;
  // K1a: the case-level comment types the caller may write and that are switched on for the group (no choice on an image).
  writableCommentTypes: CommentType[];
  // K1c: the writable types whose morphology field is on (a missing type has none), and the value sets of the case's group that count.
  commentMorphology?: CommentType[];
  valueSets?: ValueSetChoice;
  commentForms?: CommentFormVersion[];
  coverImageId: string | null;
  documents: DocumentNode[];
  version: number;
  can: CaseRights;
  groupBlindOpinions: BlindOpinionsMode;
  // TASK1a: the task state of a published case (absent in the phone's sync).
  tasks?: CaseTasks;
  // CFIELD1: whether the group offers a case type / a subtitle in the wizard and case edit (absent = shown). A saved value is shown in the case view either way.
  showCaseType?: boolean;
  showSubtitle?: boolean;
}

// What the caller may do with the case (api-for-ui.md §7.9); the server checks every call anyway.
export interface CaseRights {
  edit: boolean;
  addImages: boolean;
  // WSI1: may add files and Slide Scan upload is on for the case's group (the upload link for the Slide Converter needs it).
  addSlides?: boolean;
  publish: boolean;
  unpublish: boolean;
  discard: boolean;
  changeBlindOpinions: boolean;
}

export interface CaseVersion {
  id: string;
  version: number;
  state: CaseState;
}

// The fields of the wizard's first step and of the case page's Edit. description: plain text; null keeps an imported
// (LegacyHtml) description.
export interface CaseFields {
  title: string | null;
  // SUB1: one line; absent or null keeps the stored one on an edit, '' (or blank) clears it.
  subtitle?: string | null;
  accessionNo: string | null;
  caseType: string | null;
  description: string | null;
  // Blind opinions (D1, UI P3): null keeps the option on an edit, and means off on a new case.
  blindOpinions?: boolean | null;
  // W2: only on a new case (the Forms wizard's first page); later changes go through PUT .../body-site.
  bodySiteCode?: string | null;
}

// One password rule as the API sends it (GET /api/account/password-rules, and the PasswordChangeRequired answer).
export interface PasswordRule {
  rule: string;
  min?: number | null;
}

export interface LegacyPasswordRequest {
  userId: string;
  proof: string;
  newPassword: string;
  rememberMe: boolean;
}

export interface CurrentTerms {
  generalTerms: TermsText | null;
}

// W1: the home community's General form, the active version (GET /api/groups/{id}/general-form; 204 when there is none). questionnaire
// is the FHIR Questionnaire as JSON text (it goes through sanitizeQuestionnaire inside LhcForm).
export interface GeneralForm {
  questionnaireId: string;
  name: string;
  versionId: string;
  versionNumber: number;
  textMode: 'AnswerList' | 'Template' | 'Summary';
  templates: { language: string; text: string }[];
  questionnaire: string;
}

// W2: the forms of a body site (GET /api/groups/{id}/forms?site=): the active versions, nearest ICD-O level only, in admin order; matchedAt is
// that level (the site or its three-character parent), null when none matched.
export type MatchedForm = GeneralForm;

export interface GroupForms {
  site: string | null;
  matchedAt: string | null;
  forms: MatchedForm[];
}

// W1: a stored response with the form of the version it was made on (a retired version stays readable). Both are JSON text, the
// response untrusted: only parseResponse, LhcForm and responseToText read it.
export interface CaseResponseRow {
  questionnaireId: string;
  questionnaireName: string;
  versionId: string;
  versionNumber: number;
  versionStatus: 'Active' | 'Retired';
  textMode: 'AnswerList' | 'Template' | 'Summary';
  templates: { language: string; text: string }[];
  questionnaire: string;
  response: string;
  savedOn: string;
}

// AI1b: POST /api/cases/{id}/assist, 200 (api-for-ui.md section 7t). source: where the model ran (local: inside the organisation, cloud: outside it).
// bodySite, form and response may each be null; response belongs to form.
export interface AssistResult {
  source: 'local' | 'cloud';
  bodySite: { code: string } | null;
  form: { questionnaireId: string; versionId: string } | null;
  response: QuestionnaireResponse | null;
  imagesUsed: number;
}
