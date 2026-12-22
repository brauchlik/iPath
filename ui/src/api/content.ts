import { request, upload } from './http';
import type {
  AssistResult, CaseComment, CaseDetails, CaseResponseRow, CaseFields, CaseImage, CaseNeighbours, CasePage, CaseVersion, BlindOpinionsMode, GroupCounts, GroupDetails, GroupForms, GroupSummary, HiddenCase, PersonCard, RevealedOpinions,
  BodySiteQualifier, BodySiteQualifierAxis,
  CommentType,
  GroupSettingsValues,
  TaskStrategy,
  ViewRegion,
} from './types';

const id = (value: string) => encodeURIComponent(value);

export const getMyGroups = () => request<GroupSummary[]>('GET', '/api/groups');

// LIVE1: one group's counts, refetched when a live event names the group (the server counts; the client never adds or subtracts).
export const getGroupCounts = (groupId: string) => request<GroupCounts>('GET', `/api/groups/${id(groupId)}/counts`);

export const getGroup = (groupId: string) => request<GroupDetails>('GET', `/api/groups/${id(groupId)}`);

// The list state is the address's query (content/caseList.ts); `after` is the keyset cursor of the previous answer.
// One group's cases, or with no group the cases of all of the caller's groups (the same list state, api-for-ui.md §7.3).
export const getCases = (groupId: string | null, query: URLSearchParams) =>
  request<CasePage>('GET', groupId ? `/api/groups/${id(groupId)}/cases?${query.toString()}` : `/api/cases?${query.toString()}`);

export const markGroupRead = (groupId: string) => request<{ count: number }>('POST', `/api/groups/${id(groupId)}/cases/read`);

export const recordCaseVisit = (caseId: string) => request<void>('POST', `/api/cases/${id(caseId)}/visit`);

export const getMyHiddenCases = () => request<HiddenCase[]>('GET', '/api/cases/hidden');

// 404 for an unknown person and for one the caller shares no group with, so the two cannot be told apart.
export const getPersonCard = (userId: string) => request<PersonCard>('GET', `/api/users/${id(userId)}/card`);

export const getCase = (caseId: string) => request<CaseDetails>('GET', `/api/cases/${id(caseId)}`);

export const getCaseNeighbours = (groupId: string, caseId: string) =>
  request<CaseNeighbours>('GET', `/api/groups/${id(groupId)}/cases/${id(caseId)}/neighbours`);

// documentId: the image (or other document) of the case the comment is about; null for the case itself.
// K1b: form is the answers of the comment's calculated form (the questionnaire, its active version, the response as JSON text).
export interface CommentFormInput {
  questionnaireId: string;
  versionId: string;
  response: string;
}

export const postComment = (
  caseId: string,
  text: string,
  documentId: string | null = null,
  type: CommentType | null = null,
  morphologyCode: string | null = null,
  form: CommentFormInput | null = null,
  // MOB3: the comment's id chosen by the app, so a retry over a bad line returns the same comment (the web UI sends none).
  commentId: string | null = null,
  // VIEW1: the visible area of a slide, with an optional small JPEG of it (base64); only for a comment on a Wsi.
  viewRegion: ViewRegion | null = null,
) =>
  request<CaseComment>('POST', `/api/cases/${id(caseId)}/comments`, {
    text, ...(documentId ? { documentId } : {}), ...(type ? { type } : {}), ...(morphologyCode ? { morphologyCode } : {}), ...(form ? { form } : {}), ...(commentId ? { id: commentId } : {}),
    ...(viewRegion ? { viewRegion } : {}),
  });

// K1b (rule table F): the forms a comment of this type offers on this case (its body site, the type's usage); none: free text.
export const getCommentForms = (caseId: string, type: CommentType) =>
  request<GroupForms>('GET', `/api/cases/${id(caseId)}/comment-forms?type=${encodeURIComponent(type)}`);

// K1a: removes a comment and leaves a tombstone (answers with it); moderators and admins any time, the author before their lock.
export const deleteComment = (caseId: string, commentId: string) =>
  request<CaseComment>('DELETE', `/api/cases/${id(caseId)}/comments/${id(commentId)}`);

// D1: the author edits within the grace time, a moderator or admin after it; the author locks an opinion of a blind case.
// K1b: morphologyCode null leaves the code, '' clears it, a code sets it.
export const editComment = (caseId: string, commentId: string, text: string, morphologyCode: string | null = null) =>
  request<CaseComment>('PUT', `/api/cases/${id(caseId)}/comments/${id(commentId)}`, { text, ...(morphologyCode !== null ? { morphologyCode } : {}) });

export const lockComment = (caseId: string, commentId: string) =>
  request<CaseComment>('POST', `/api/cases/${id(caseId)}/comments/${id(commentId)}/lock`);

// Audited on the server every time; the answer holds for this view only.
export const revealHiddenOpinions = (caseId: string) =>
  request<RevealedOpinions>('POST', `/api/cases/${id(caseId)}/hidden-opinions`);

export const unpublishCase = (caseId: string) => request<CaseVersion>('POST', `/api/cases/${id(caseId)}/unpublish`);

// Case entry (api-for-ui.md §7.9).
export const startCase = (groupId: string, fields: CaseFields) => request<CaseVersion>('POST', `/api/groups/${id(groupId)}/cases`, fields);

export const editCase = (caseId: string, version: number, fields: CaseFields) =>
  request<CaseVersion>('PUT', `/api/cases/${id(caseId)}`, { version, ...fields });

export const publishCase = (caseId: string, version: number) =>
  request<CaseVersion>('POST', `/api/cases/${id(caseId)}/publish`, { version });

export const discardCase = (caseId: string) => request<void>('DELETE', `/api/cases/${id(caseId)}`);

// folderId: into that folder of the case (C4b) instead of the root.
export const uploadCaseImage = (caseId: string, file: File, onProgress: (fraction: number) => void, folderId: string | null = null) =>
  upload<CaseImage>(`/api/cases/${id(caseId)}/images${folderId ? `?parentId=${id(folderId)}` : ''}`, file, onProgress);

// folderId: the order inside that folder (C4b); without it the root's.
export const reorderCaseImages = (caseId: string, imageIds: string[], folderId: string | null = null) =>
  request<void>('PUT', folderId ? `/api/cases/${id(caseId)}/folders/${id(folderId)}/order` : `/api/cases/${id(caseId)}/images/order`, { imageIds });

// C4b: a new empty folder at the end of the root; only an empty folder can be removed.
export const createCaseFolder = (caseId: string, title: string) =>
  request<{ id: string; title: string }>('POST', `/api/cases/${id(caseId)}/folders`, { title });

export const removeCaseFolder = (caseId: string, folderId: string) =>
  request<void>('DELETE', `/api/cases/${id(caseId)}/folders/${id(folderId)}`);

// V1a "Edit image": the optional title, description and stain of one stored file; blank clears.
export const editDocument = (caseId: string, documentId: string, title: string | null, description: string | null, stain: string | null) =>
  request<{ title: string | null; description: string | null; stain: string | null }>('PUT', `/api/cases/${id(caseId)}/documents/${id(documentId)}`, { title, description, stain });

export const removeCaseImage = (caseId: string, imageId: string) =>
  request<void>('DELETE', `/api/cases/${id(caseId)}/images/${id(imageId)}`);

// The page is closing: the delete still goes out (keepalive); nobody reads the answer.
export const removeCaseImageOnLeave = (caseId: string, imageId: string) => {
  void fetch(`/api/cases/${id(caseId)}/images/${id(imageId)}`, { method: 'DELETE', credentials: 'same-origin', keepalive: true }).catch(() => undefined);
};

// The sidebar badges, across all the caller's groups.
export const getMyCounts = () => request<{ newCases: number; newComments: number }>('GET', '/api/cases/counts');

// W1: the home community's General form (204: none) and the answers of a case (api: rule table R1 to R9 in the W1 report (project archive)).

export const getCaseResponses = (caseId: string) => request<CaseResponseRow[]>('GET', `/api/cases/${id(caseId)}/responses`);

// version: the case's version the caller saw; the answer names the new one. versionId: the form version the answers were made on.
export const saveCaseResponse = (caseId: string, questionnaireId: string, version: number, versionId: string, response: unknown) =>
  request<CaseVersion>('PUT', `/api/cases/${id(caseId)}/responses/${id(questionnaireId)}`, { version, versionId, response });

// X12 (rules V1, V5 to V8 in the S1 report (project archive)): the group's settings in ONE request, carrying the version the page was loaded with.
// A field that is left out is not touched; commentTypes maps a case-level type to inherit, on or off. 409 Conflict.Concurrency: someone
// else saved first. Moderators, home-community admins and system admins.
export interface GroupSettingsChanges {
  name?: string;
  description?: string;
  blindOpinions?: BlindOpinionsMode;
  caseTemplate?: string;
  caseTypes?: string[];
  commentTypes?: Partial<Record<CommentType, 'inherit' | 'on' | 'off'>>;
  // K1c: per type whether the morphology field is on (inherit: the community's, default off); the value set ids ('' returns to the community's choice).
  morphologyField?: Partial<Record<CommentType, 'inherit' | 'on' | 'off'>>;
  morphologyValueSet?: string;
  topographyValueSet?: string;
  // TASK1a: the three task settings, set together; null returns a value to the community's.
  tasks?: { strategy: TaskStrategy | null; timeoutHours: number | null; maxAttempts: number | null };
  // AI1b: the case assist switch and its provider name ('' takes the system's choice); system admins only, the server refuses anyone else.
  caseAssist?: boolean;
  caseAssistModel?: string;
  // WSI1: Slide Scan upload of the group: inherit (as the community), on or off. A moderator may only take it away (inherit or off); on is for the community's admins and system admins.
  slideScan?: 'inherit' | 'on' | 'off';
  // CFIELD1: show case type / show subtitle of the group: inherit (as the community), on or off.
  showCaseType?: 'inherit' | 'on' | 'off';
  showSubtitle?: 'inherit' | 'on' | 'off';
}

// The server answers the group's own switch as `caseAssist`; GroupDetails keeps that name for the effective flag, so it is renamed here.
export async function saveGroupSettings(groupId: string, version: number, changes: GroupSettingsChanges) {
  const result = await request<GroupSettingsValues & { caseAssist?: { on: boolean; model: string | null } }>('PUT', `/api/groups/${id(groupId)}/settings`, { version, ...changes });
  if (!result.ok) return result;
  const { caseAssist, ...values } = result.data;
  return { ...result, data: { ...values, ...(caseAssist ? { caseAssistSetting: caseAssist } : {}) } as GroupSettingsValues };
}

// W2 (rule table in the W2 report (project archive)): the forms of a body site (whoever sees the group), the body site of a case and the removal
// of a response (the case edit's rule).

export const getCaseTitleSuggestion = (caseId: string, lang: string) =>
  request<string>('GET', `/api/cases/${id(caseId)}/title-suggestion?lang=${encodeURIComponent(lang)}`);

export const previewCaseTemplates = (body: { communityId?: string | null; summaryTemplate?: string | null; titleTemplate?: string | null; lang: string }) =>
  request<{ summary: string; title: string }>('POST', '/api/case-template-preview', body);

export const getGroupForms = (groupId: string, site: string) =>
  request<GroupForms>('GET', `/api/groups/${id(groupId)}/forms?site=${encodeURIComponent(site)}`);

export const setCaseBodySite = (caseId: string, version: number, code: string | null, qualifiers?: BodySiteQualifier[] | null) =>
  request<CaseVersion>('PUT', `/api/cases/${id(caseId)}/body-site`, qualifiers === undefined ? { version, code } : { version, code, qualifiers: (qualifiers ?? []).map(({ axis, code: c, system }) => ({ axis, code: c, system })) });

export const getBodySiteQualifiers = (groupId: string, site: string, lang: string) =>
  request<BodySiteQualifierAxis[]>('GET', `/api/groups/${id(groupId)}/body-site-qualifiers?site=${encodeURIComponent(site)}&lang=${encodeURIComponent(lang)}`);

export const removeCaseResponse = (caseId: string, questionnaireId: string, version: number) =>
  request<CaseVersion>('DELETE', `/api/cases/${id(caseId)}/responses/${id(questionnaireId)}?version=${version}`);

// AI1b (api-for-ui.md section 7t): one case assist run for the sender's own draft. Nothing of the answer is stored by the server. 422 Assist.LeakCheck: the
// text looks like it holds a name or contact data, no call was made; every other refusal is "no suggestions this time".
export const requestCaseAssist = (caseId: string, imageIds: string[], lang: string) =>
  request<AssistResult>('POST', `/api/cases/${id(caseId)}/assist?lang=${encodeURIComponent(lang)}`, imageIds.length > 0 ? { imageIds } : {});
