import { request } from './http';

// TOKEN1, TOKEN2 (api-for-ui.md §7o). Only system admins, only from the web session. The token comes back in the body of the create call and
// nowhere else; the caller keeps it in a component's state and drops it when the dialog closes.
export interface ApiScope {
  name: string;
  isReadOnly: boolean;
}

export interface ApiTokenPerson {
  id: string;
  displayName: string | null;
}

export type ApiTokenState = 'Active' | 'Expired' | 'Revoked' | 'Dormant';

export interface ApiTokenRow {
  id: string;
  name: string;
  displayPrefix: string;
  scopes: string[];
  createdOn: string;
  createdBy: ApiTokenPerson;
  actsAs: ApiTokenPerson;
  expiresOn: string | null;
  lastUsedOn: string | null;
  revokedOn: string | null;
  revokeReason: string | null;
  state: ApiTokenState;
}

export interface CreatedApiToken {
  id: string;
  name: string;
  displayPrefix: string;
  scopes: string[];
  expiresOn: string | null;
  token: string;
}

export interface NewApiToken {
  name: string;
  scopes: string[];
  expiresInDays: number | null;
  // TOKEN2: the account the token acts as; omitted or null is the caller.
  accountId?: string | null;
}

export const listApiScopes = () => request<ApiScope[]>('GET', '/api/admin/api-tokens/scopes');

export const listApiTokens = (includeRevoked: boolean) => request<ApiTokenRow[]>('GET', `/api/admin/api-tokens?includeRevoked=${includeRevoked}`);

export const createApiToken = (token: NewApiToken) => request<CreatedApiToken>('POST', '/api/admin/api-tokens', token);

export const revokeApiToken = (id: string) => request<void>('DELETE', `/api/admin/api-tokens/${id}`);

// TOKEN3: how the tokens are used (system admins, read only). Period: 7d, 30d or 90d. The counts are of the days in the period, today included.
export type UsagePeriod = '7d' | '30d' | '90d';

export interface ApiTokenUsageRow {
  id: string;
  name: string;
  displayPrefix: string;
  actsAs: ApiTokenPerson;
  createdBy: ApiTokenPerson;
  lastUsedOn: string | null;
  state: ApiTokenState;
  reads: number;
  writes: number;
  refused: number;
  unused: boolean;
}

export interface ApiTokenUsage {
  period: UsagePeriod;
  from: string;
  to: string;
  rows: ApiTokenUsageRow[];
  total: { reads: number; writes: number; refused: number };
}

// kind: Used (a request, sampled), Refused (reason), Change (an audit entry the token's write made: action, objectType, objectId; never content).
export interface ApiTokenLogRow {
  id: string;
  occurredOn: string;
  kind: 'Used' | 'Refused' | 'Change';
  method: string | null;
  route: string | null;
  status: number | null;
  reason: string | null;
  action: string | null;
  objectType: string | null;
  objectId: string | null;
}

export interface ApiTokenLogPage {
  items: ApiTokenLogRow[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export const getApiTokenUsage = (period: UsagePeriod) => request<ApiTokenUsage>('GET', `/api/admin/api-tokens/usage?period=${period}`);

export const getApiTokenLog = (id: string, page: number, pageSize: number) =>
  request<ApiTokenLogPage>('GET', `/api/admin/api-tokens/${id}/log?page=${page}&pageSize=${pageSize}`);

// ACCT1: the tokens that act as the signed-in person (the Security page): list and revoke only. Never the secret.
export interface OwnApiTokenRow {
  id: string;
  name: string;
  displayPrefix: string;
  scopes: string[];
  createdOn: string;
  // The admin who made it for this person; null when the person made it themself.
  createdBy: string | null;
  expiresOn: string | null;
  lastUsedOn: string | null;
  state: 'Active' | 'Expired';
}

export const listOwnApiTokens = () => request<OwnApiTokenRow[]>('GET', '/api/account/api-tokens');

export const revokeOwnApiToken = (id: string) => request<void>('DELETE', `/api/account/api-tokens/${id}`);
