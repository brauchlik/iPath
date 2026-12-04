import { request } from './http';
import type { GridRequest, Paged } from './admin';

const id = (value: string) => encodeURIComponent(value);

export type MemberRole = 'Member' | 'Moderator' | 'Admin' | 'Banned';
export type MembershipMode = 'Own' | 'Inherit' | 'InheritDelta';

// One row of any of the four views (api-for-ui.md 7c). The fields of the other side depend on the view; allowedRoles is what the
// caller may set on this row ("None" removes), and an empty list means read-only.
export interface MembershipRow {
  id: string;
  role: MemberRole;
  banReason: string | null;
  allowedRoles: string[];
  name?: string;
  communityId?: string;
  communityName?: string;
  membershipMode?: MembershipMode;
  // The raw user name for admins; display-safe for a moderator (null: an address and no full name, NAMES1).
  userName?: string | null;
  firstName?: string | null;
  familyName?: string | null;
  organisation?: string | null;
  email?: string | null;
  consultant?: boolean;
  canEditConsultant?: boolean;
  consultantAvailable?: boolean;
  bannedInCommunity?: boolean;
  // A member through the community (no row of their own): role is Member; only Banned and Moderator may be set, where allowed.
  inherited?: boolean;
}

export interface MembershipPage extends Paged<MembershipRow> {
  membershipMode?: MembershipMode;
  canAdd?: boolean;
  canSearchAllUsers?: boolean;
}

export interface MemberSaveItem {
  groupId?: string;
  userId?: string;
  communityId?: string;
  role: string | null;
  consultant?: boolean;
  banReason?: string | null;
  // The state the client loaded; the server refuses the whole Save (409 Membership.Stale) if a row differs now.
  expectedRole?: string | null;
  expectedConsultant?: boolean;
}

export interface Candidate {
  userId: string;
  userName: string | null;
  firstName: string | null;
  familyName: string | null;
  organisation: string | null;
  banned: boolean;
  listed: boolean;
}

export interface GroupChoice {
  groupId: string;
  name: string;
  communityId: string;
  communityName: string;
  membershipMode: MembershipMode;
  banned: boolean;
  listed: boolean;
}

export interface CommunityChoice {
  communityId: string;
  name: string;
  banned: boolean;
  listed: boolean;
}

const body = (r: GridRequest) => ({
  page: r.page,
  pageSize: r.pageSize,
  sort: r.sort || null,
  desc: r.desc,
  search: r.search || null,
  filter: r.filter && r.filter !== 'all' ? r.filter : null,
  communityId: r.extra || null,
});

export const searchUserGroups = (userId: string, r: GridRequest) =>
  request<MembershipPage>('POST', `/api/admin/users/${id(userId)}/group-memberships/search`, body(r));
export const saveUserGroups = (userId: string, items: MemberSaveItem[]) => request<void>('PUT', `/api/admin/users/${id(userId)}/group-memberships`, { items });
export const searchGroupMembers = (groupId: string, r: GridRequest) => request<MembershipPage>('POST', `/api/groups/${id(groupId)}/member-rows/search`, body(r));
export const saveGroupMembers = (groupId: string, items: MemberSaveItem[]) => request<void>('PUT', `/api/groups/${id(groupId)}/member-rows`, { items });
export const searchUserCommunities = (userId: string, r: GridRequest) =>
  request<MembershipPage>('POST', `/api/admin/users/${id(userId)}/community-memberships/search`, body(r));
export const saveUserCommunities = (userId: string, items: MemberSaveItem[]) =>
  request<void>('PUT', `/api/admin/users/${id(userId)}/community-memberships`, { items });
export const searchCommunityMembers = (communityId: string, r: GridRequest) =>
  request<MembershipPage>('POST', `/api/communities/${id(communityId)}/member-rows/search`, body(r));
export const saveCommunityMembers = (communityId: string, items: MemberSaveItem[]) =>
  request<void>('PUT', `/api/communities/${id(communityId)}/member-rows`, { items });

export const groupCandidates = (groupId: string, text: string, allUsers: boolean) =>
  request<Candidate[]>('POST', `/api/groups/${id(groupId)}/member-candidates`, { text, allUsers });
export const communityCandidates = (communityId: string, text: string) =>
  request<Candidate[]>('POST', `/api/communities/${id(communityId)}/member-candidates`, { text });
export const groupChoices = (userId: string, text: string) => request<GroupChoice[]>('POST', `/api/admin/users/${id(userId)}/group-choices`, { text });
export const communityChoices = (userId: string, text: string) => request<CommunityChoice[]>('POST', `/api/admin/users/${id(userId)}/community-choices`, { text });
