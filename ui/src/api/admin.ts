import { request } from './http';
import type { TaskSettings, ValueSetChoice } from './types';

const id = (value: string) => encodeURIComponent(value);

export interface AdminUser {
  id: string;
  userName: string;
  email: string;
  firstName: string | null;
  familyName: string | null;
  status: 'Active' | 'Disabled' | 'Banned';
  emailConfirmed: boolean;
  lockedByAdmin: boolean;
  imported: boolean;
  roles: string[];
  organisation: string | null;
  groups: number;
  // REG1: an active, confirmed sign-up that belongs to no community and has no pending application (derived by the server).
  pendingRegistration: boolean;
  createdOn: string | null;
}

export interface Paged<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface Membership {
  communityId: string;
  name: string;
  slug: string;
  role: 'Member' | 'Admin';
}

export interface UserDetail {
  user: AdminUser;
  banReason: string | null;
  lockoutEnd: string | null;
  accessFailedCount: number;
  importedOn: string | null;
  takenOverOn: string | null;
  keepOnReimport: boolean;
  memberships: Membership[];
  // The latest SignedIn audit entry; null when none is recorded.
  lastSignInOn: string | null;
}

export interface AdminCommunity {
  id: string;
  name: string;
  slug: string;
  acceptsRegistrations: boolean;
  memberCount: number;
  groupCount: number;
}

export interface CommunityDetails {
  id: string;
  name: string;
  description: string | null;
  slug: string;
  portalText: string | null;
  acceptsRegistrations: boolean;
  // REG1: gets the new-application mails instead of the community admins; null: the admins do. Only for those who may edit the community.
  applicationAlertAddress?: string | null;
  // X12: the version this page was loaded with; the save sends it back (409 Conflict.Concurrency when someone saved in between).
  version: number;
  // Minutes authors may still edit their own comment; null: the system default. The system admin's.
  commentGraceMinutes: number | null;
  // S1: the storage profile of this community's new files (null: the server default) and the configured choices (empty unless the caller may edit).
  storageProfile: string | null;
  storageProfiles: string[];
  // K1c: per case-level comment type the community's morphology switch (null: the default, off), and the value sets it chose (null: the system default).
  // Only for those who may edit the community.
  commentTypes?: { type: string; own: boolean | null; effective: boolean; ownMorphology: boolean | null; effectiveMorphology: boolean }[];
  valueSets?: ValueSetChoice;
  // TASK1a: the community's own task settings and the ones that count; only for those who may edit the community.
  tasks?: TaskSettings;
  // WSI1: Slide Scan upload is on for the community (default off); only for those who may edit the community.
  slideScanUpload?: boolean;
  // NOTIF2: the new-case mail's subject names the body site and the case type (default on); only for those who may edit the community.
  caseDetailsInMailSubject?: boolean;
  // NOTIF4: the subject names the case title (default on) and the mail may carry the case description (default on); only for those who may edit the community.
  caseTitleInMailSubject?: boolean;
  // SUMTPL1: community template overrides (null/empty = system default).
  summaryTemplate?: string | null;
  titleTemplate?: string | null;
  caseContentInMails?: boolean;
  // CFIELD1: the wizard and case edit offer a case type / a subtitle (default on); only for those who may edit the community.
  showCaseType?: boolean;
  showSubtitle?: boolean;
}

export interface CommunityApplication {
  id: string;
  userId: string;
  userName: string;
  firstName: string | null;
  familyName: string | null;
  organisation: string | null;
  city: string | null;
  country: string | null;
  canBeGranted: boolean;
  message: string | null;
  appliedOn: string;
  status: string;
}

export interface TermsVersion {
  version: number;
  text: string;
  publishedOn: string;
  publishedBy: string;
  // CT1: how many accounts accepted this version (the list of the general terms; 0 elsewhere).
  acceptedBy?: number;
}

export interface GridRequest {
  page: number;
  pageSize: number;
  sort: string;
  desc: boolean;
  search: string;
  filter: string;
  extra: string;
}

export interface UserChipCounts {
  all: number;
  active: number;
  locked: number;
  banned: number;
  notConfirmed: number;
  imported: number;
  admin: number;
  pending: number;
}

export interface AdminGroupRow {
  id: string;
  name: string;
  communityId: string;
  communityName: string;
  membershipMode: 'Own' | 'Inherit';
  memberCount: number;
  moderatorCount: number;
}

export interface FullProfile {
  firstName: string | null;
  familyName: string | null;
  initials: string | null;
  specialisation: string | null;
  organisation: string | null;
  phone: string | null;
  street: string | null;
  postalCode: string | null;
  city: string | null;
  country: string | null;
  title: string | null;
  isConsultant: boolean;
  allowInAppMessages: boolean;
  // UIMOB2: the account language, for the UI and the mails (en, de, fr); null: none set. Left null in a PUT it stays as stored.
  language: string | null;
  // X12: the version this form was loaded with (a timestamp token); the save sends it back, 409 Conflict.Concurrency when someone saved in between.
  version: string;
}

export const searchUsers = (r: GridRequest) =>
  request<Paged<AdminUser>>('POST', '/api/admin/users/search', {
    text: r.search || null,
    communityId: r.extra || null,
    page: r.page,
    pageSize: r.pageSize,
    sort: r.sort || null,
    desc: r.desc,
    filter: r.filter && r.filter !== 'all' ? r.filter : null,
  });
export const getUserCounts = (r: Pick<GridRequest, 'search' | 'extra'>) =>
  request<UserChipCounts>('POST', '/api/admin/users/counts', { text: r.search || null, communityId: r.extra || null });
export const listAdminGroups = (r: GridRequest) => {
  const query = new URLSearchParams({ page: String(r.page), pageSize: String(r.pageSize), desc: String(r.desc) });
  if (r.sort) query.set('sort', r.sort);
  if (r.search) query.set('search', r.search);
  if (r.extra) query.set('community', r.extra);
  return request<Paged<AdminGroupRow>>('GET', `/api/admin/groups?${query.toString()}`);
};
export const getUserProfile = (userId: string) => request<FullProfile>('GET', `/api/users/${id(userId)}/profile`);
export const putUserProfile = (userId: string, profile: FullProfile) => request<FullProfile>('PUT', `/api/users/${id(userId)}/profile`, profile);
export const getUser = (userId: string) => request<UserDetail>('GET', `/api/admin/users/${id(userId)}`);
export const userCommand = (userId: string, action: 'lock' | 'unlock' | 'ban' | 'unban') =>
  request<void>('POST', `/api/admin/users/${id(userId)}/${action}`, action === 'ban' || action === 'unban' ? {} : undefined);
export const changeUserName = (userId: string, userName: string) => request<void>('PUT', `/api/admin/users/${id(userId)}/username`, { userName });
export const changeUserEmail = (userId: string, email: string) => request<void>('PUT', `/api/admin/users/${id(userId)}/email`, { email });
export const setUserRole = (userId: string, role: string, on: boolean) =>
  request<void>(on ? 'PUT' : 'DELETE', `/api/admin/users/${id(userId)}/roles/${id(role)}`);
// R32: the password travels in the body of this one call and nowhere else (no query string, no log).
export const setUserPassword = (userId: string, password: string) => request<void>('PUT', `/api/admin/users/${id(userId)}/password`, { password });
export const sendPasswordReset = (email: string) => request<void>('POST', '/api/account/password/forgot', { email });

export const listCommunities = () => request<AdminCommunity[]>('GET', '/api/communities');
export const createGroup = (communityId: string, name: string, membershipMode: string) =>
  request<{ id: string }>('POST', `/api/communities/${id(communityId)}/groups`, { name, membershipMode });
export const createCommunity = (body: { name: string; slug: string; description: string | null }) =>
  request<CommunityDetails>('POST', '/api/communities', { ...body, portalText: null, acceptsRegistrations: false });
export const getCommunity = (communityId: string) => request<CommunityDetails>('GET', `/api/communities/${id(communityId)}`);
// morphologyField: a type left out is untouched; the value set ids: '' returns to the system default, left out is untouched.
export type CommunityEdit = Pick<CommunityDetails, 'version' | 'name' | 'description' | 'slug' | 'portalText' | 'acceptsRegistrations' | 'commentGraceMinutes' | 'storageProfile'> & {
  morphologyField?: Record<string, 'inherit' | 'on' | 'off'>;
  morphologyValueSet?: string;
  topographyValueSet?: string;
  // WSI1: on or off; left out is untouched.
  slideScanUpload?: boolean;
  // REG1: '' returns to the community admins; left out is untouched.
  applicationAlertAddress?: string;
  // NOTIF2: on or off; left out is untouched.
  caseDetailsInMailSubject?: boolean;
  // NOTIF4: on or off; left out is untouched.
  caseTitleInMailSubject?: boolean;
  // SUMTPL1: community template overrides (null/empty = system default).
  summaryTemplate?: string | null;
  titleTemplate?: string | null;
  caseContentInMails?: boolean;
  // CFIELD1: on or off; left out is untouched.
  showCaseType?: boolean;
  showSubtitle?: boolean;
};
export const editCommunity = (communityId: string, body: CommunityEdit) =>
  request<CommunityDetails>('PUT', `/api/communities/${id(communityId)}`, body);
export const getCommunityTerms = (communityId: string) => request<TermsVersion[]>('GET', `/api/communities/${id(communityId)}/terms`);
export const publishCommunityTerms = (communityId: string, text: string) =>
  request<TermsVersion>('PUT', `/api/communities/${id(communityId)}/terms`, { text });
export const listApplications = (communityId: string) => request<CommunityApplication[]>('GET', `/api/communities/${id(communityId)}/applications`);
export const grantApplication = (communityId: string, applicationId: string) =>
  request<CommunityApplication>('POST', `/api/communities/${id(communityId)}/applications/${id(applicationId)}/grant`);

// W1: the community's General form (system admins and admins of that community). The choices are the active CaseDescription questionnaires.
export interface CommunityGeneralForm {
  questionnaireId: string | null;
  name: string | null;
  choices: { id: string; name: string }[];
}

export const getCommunityGeneralForm = (communityId: string) =>
  request<CommunityGeneralForm>('GET', `/api/communities/${id(communityId)}/general-form`);

export const setCommunityGeneralForm = (communityId: string, questionnaireId: string | null) =>
  request<CommunityGeneralForm>('PUT', `/api/communities/${id(communityId)}/general-form`, { questionnaireId });
