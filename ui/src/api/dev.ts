import { request } from './http';

// The calls the developer tools use (api-for-ui.md §5, §6.3). Shapes as the server sends them.
export interface Paged<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface Application {
  id: string;
  userId: string;
  userName: string;
  firstName: string | null;
  familyName: string | null;
  organisation: string | null;
  country: string | null;
  canBeGranted: boolean;
  message: string | null;
  appliedOn: string;
  status: string;
}

export interface UserListItem {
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
}

export type MailStatus = 'Queued' | 'Processing' | 'Succeeded' | 'Failed';

export interface MailQueueItem {
  id: string;
  templateName: string;
  recipient: string;
  subject: string | null;
  status: MailStatus;
  attempts: number;
  lastError: string | null;
  createdOn: string;
  finishedOn: string | null;
}

export type ManagedRole = 'Admin' | 'Developer' | 'QuestionnaireAdmin';

export const getSettings = () => request<{ defaultCommunityId: string | null }>('GET', '/api/admin/settings');

export const getCommunity = (id: string) => request<{ id: string; name: string }>('GET', `/api/communities/${encodeURIComponent(id)}`);

export const getApplications = (communityId: string) =>
  request<Application[]>('GET', `/api/communities/${encodeURIComponent(communityId)}/applications`);

export const grantApplication = (communityId: string, applicationId: string) =>
  request<Application>(
    'POST',
    `/api/communities/${encodeURIComponent(communityId)}/applications/${encodeURIComponent(applicationId)}/grant`,
  );

export const searchUsers = (text: string, page: number, pageSize: number) =>
  request<Paged<UserListItem>>('POST', '/api/admin/users/search', { text: text || null, page, pageSize });

const userPath = (id: string) => `/api/admin/users/${encodeURIComponent(id)}`;

export const grantRole = (id: string, role: ManagedRole) => request<void>('PUT', `${userPath(id)}/roles/${role}`);

export const revokeRole = (id: string, role: ManagedRole) => request<void>('DELETE', `${userPath(id)}/roles/${role}`);

export const lockUser = (id: string) => request<void>('POST', `${userPath(id)}/lock`);

export const unlockUser = (id: string) => request<void>('POST', `${userPath(id)}/unlock`);

export function getMailQueue(page: number, pageSize: number, status: MailStatus | null) {
  const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
  if (status) query.set('status', status);
  return request<Paged<MailQueueItem>>('GET', `/api/mail/queue?${query}`);
}

export const getMailStatus = () => request<{ configured: boolean }>('GET', '/api/mail/status');

// The legacy group import (api-for-ui.md §7.8). Shapes as the server sends them.
export interface LegacyCommunityRef {
  legacyId: number;
  name: string;
}

export interface LegacyGroup {
  legacyId: number;
  name: string;
  communities: LegacyCommunityRef[];
  caseCount: number;
  memberCount: number;
  lastActivity: string | null;
  importedGroupId: string | null;
  homeCommunityDecided: boolean;
}

export type LegacyRunState = 'Queued' | 'Running' | 'Succeeded' | 'Failed';

export interface LegacyRun {
  id: string;
  legacyGroupId: number;
  groupId: string | null;
  groupName: string | null;
  state: LegacyRunState;
  phase: string;
  attempts: number;
  lastError: string | null;
  startedOn: string;
  finishedOn: string | null;
}

export interface LegacyCount {
  kind: string;
  outcome: 'Imported' | 'Updated' | 'Unchanged' | 'Kept' | 'Restored' | 'Skipped';
  reason: string | null;
  count: number;
}

export type LegacyReviewKind = 'GroupRootFolder' | 'NestedCase';

export interface LegacyReviewItem {
  kind: LegacyReviewKind;
  legacyId: number;
  parentLegacyId: number | null;
  title: string | null;
  caseCount: number;
  imageCount: number;
}

export interface LegacyRunDetails {
  run: LegacyRun;
  counts: LegacyCount[];
  log: { at: string; text: string }[];
  review: LegacyReviewItem[];
}

export function getLegacyGroups(search: string, page: number, pageSize: number) {
  const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
  if (search) query.set('search', search);
  return request<Paged<LegacyGroup>>('GET', `/api/dev/legacy-import/groups?${query}`);
}

export const startLegacyImport = (legacyId: number) =>
  request<LegacyRun>('POST', `/api/dev/legacy-import/groups/${encodeURIComponent(String(legacyId))}/import`);

export const getLegacyRuns = (page: number, pageSize: number) =>
  request<Paged<LegacyRun>>('GET', `/api/dev/legacy-import/runs?page=${page}&pageSize=${pageSize}`);

export const getLegacyRun = (id: string) => request<LegacyRunDetails>('GET', `/api/dev/legacy-import/runs/${encodeURIComponent(id)}`);

// Groups (api-for-ui.md §7.2), for the Groups section.
export interface GroupPerson {
  userId: string;
  userName: string | null;
}

export type MembershipMode = 'Own' | 'Inherit';

export interface GroupListItem {
  id: string;
  name: string;
  communityId: string;
  communityName: string;
  membershipMode: MembershipMode;
  access: { isMember: boolean; isModerator: boolean; canManage: boolean };
}

export interface GroupDetails extends GroupListItem {
  moderators: GroupPerson[];
  members: GroupPerson[] | null;
}

export const getMyGroups = () => request<GroupListItem[]>('GET', '/api/groups');

export const getGroup = (id: string) => request<GroupDetails>('GET', `/api/groups/${encodeURIComponent(id)}`);

export const createGroup = (communityId: string, name: string, membershipMode: MembershipMode) =>
  request<GroupDetails>('POST', `/api/communities/${encodeURIComponent(communityId)}/groups`, { name, membershipMode });

