import { request } from './http';

// STORE1: where files are kept (system admins only). A storage profile is a named place with a type (a folder on the server, Google Drive,
// later S3). The secret of a profile (e.g. a service account key) is write-only: it is sent when typed, never read back; the page only learns
// whether one is set, and since when. Every call that changes something answers the whole settings object with a new version.
export type StorageProfileSource = 'configuration' | 'settings';

export type StorageProfileStatus = 'ready' | 'SecretUnreadable' | 'SecretMissing' | 'TypeUnknown';

export interface StorageCommunityRef {
  id: string;
  name: string;
}

// Follow-up work of a type (Google Drive renames its folders after a rename in iPath): waiting, failed (retried), the last failure's code.
export interface StorageSync {
  pending: number;
  failed: number;
  lastError: string | null;
}

// STORE4: originals saved on the server first and not yet stored in the profile (the background upload): all waiting (failed ones included), when the oldest
// arrived, and those flagged after repeated failures.
export interface StorageUploads {
  pending: number;
  oldestOn: string | null;
  failed: number;
}

export interface StorageProfile {
  id: string;
  type: string;
  source: StorageProfileSource;
  fields: Record<string, string>;
  secretSet: boolean;
  secretSetOn: string | null;
  // The key ring that protected the secret is gone: it has to be entered again.
  secretUnreadable: boolean;
  status: StorageProfileStatus;
  isDefault: boolean;
  canBeDefault: boolean;
  // How many stored files use the profile.
  blobs: number;
  communities: StorageCommunityRef[];
  sync: StorageSync | null;
  uploads: StorageUploads | null;
}

export interface StorageTypeField {
  name: string;
  required: boolean;
  kind: 'Text' | 'Path' | 'Flag';
  maxLength: number;
}

export interface StorageType {
  name: string;
  fields: StorageTypeField[];
  hasSecret: boolean;
  // Such a type can serve communities but cannot be the server default (Google Drive).
  needsPlacement: boolean;
  locationFields: string[];
}

export interface StorageCommunity {
  id: string;
  name: string;
  storageProfile: string | null;
}

export interface StorageSettings {
  profiles: StorageProfile[];
  defaultProfile: string;
  defaultSource: 'configuration' | 'settings';
  types: StorageType[];
  allCommunities: StorageCommunity[];
  version: string;
}

export interface StorageProfileForm {
  version: string;
  type: string;
  fields: Record<string, string>;
  // A text replaces, null keeps the stored one.
  secret: string | null;
  clearSecret: boolean;
}

export interface StorageCheckResult {
  ok: boolean;
  reason: string;
  message: string | null;
}

export interface StorageCheckForm {
  id: string;
  type: string;
  fields: Record<string, string>;
  secret: string | null;
}

const profilePath = (id: string) => `/api/admin/storage/profiles/${encodeURIComponent(id)}`;

export const getStorageSettings = () => request<StorageSettings>('GET', '/api/admin/storage');

export const saveStorageProfile = (id: string, form: StorageProfileForm) => request<StorageSettings>('PUT', profilePath(id), form);

export const deleteStorageProfile = (id: string, version: string) =>
  request<StorageSettings>('DELETE', `${profilePath(id)}?version=${encodeURIComponent(version)}`);

// profileId null: back to the default of the server's configuration.
export const setStorageDefault = (version: string, profileId: string | null) => request<StorageSettings>('PUT', '/api/admin/storage/default', { version, profileId });

// The full list of communities that use the profile; the others go back to the server default.
export const setStorageCommunities = (id: string, communityIds: string[]) => request<StorageSettings>('PUT', `${profilePath(id)}/communities`, { communityIds });

export const checkStorageProfile = (id: string) => request<StorageCheckResult>('POST', `${profilePath(id)}/check`);

export const checkStorageForm = (form: StorageCheckForm) => request<StorageCheckResult>('POST', '/api/admin/storage/check', form);
