import type { GridRequest, Paged } from './admin';
import { request } from './http';

// S1 (api-for-ui.md §7g). The system settings are one object with one save: every field is sent, with the version the page was loaded with
// (409 Conflict.Concurrency when someone saved in between). Only system admins read and write them.
export interface SystemSettings {
  defaultCommunityId: string | null;
  contactAddress: string | null;
  draftRetentionDays: number;
  eventLogRetentionDays: number;
  readOnly: boolean;
  // As stored; null: the server's default sentence is shown in the band.
  readOnlyMessage: string | null;
  // null: every language the app ships; English is always in.
  activeLanguages: string[] | null;
  // PWSET1: administrators may set the password of an imported account its owner has not taken over yet. Off by default.
  adminSetsImportedPasswords: boolean;
  version: string;
  // AI1b (api-for-ui.md section 7t). All optional: a server without them leaves them out, and the PUT keeps what it has when they are left out.
  caseAssistEnabled?: boolean;
  // A provider name; null or '' takes caseAssistDefaultModel.
  caseAssistModel?: string | null;
  // One switch for every external provider. Switching it on needs a verified admin session (403 Admin.TwoFactorRequired | Admin.TwoFactorStepUpRequired).
  allowExternalAi?: boolean;
  // REG1: with no community link and no usable default community a sign-up still makes an account (without an application). Off by default.
  openSignUp?: boolean;
  // SIGNIN1: sign-in entries of the event log carry the network address while on (personal data, kept for the event-log retention). Off by default.
  recordSignInAddress?: boolean;
  // NOTIF2: one mail per new case, for every group (default on; off: only the bell rows). Left out by an older server; the PUT keeps what it has.
  mailPerNewCase?: boolean;
  // ERRLOG1: how long the developers' error log keeps its entries (7 to 365; 30 by default). Left out by an older server; the PUT keeps what it has.
  errorLogRetentionDays?: number;
  // SUMTPL1: default templates for the one-line summary (mail subject) and the automatic title.
  summaryTemplate?: string | null;
  titleTemplate?: string | null;
  // The usable providers, for the drop-down (names, never a key or an address).
  caseAssistModels?: { name: string; model: string; external: boolean }[];
  caseAssistDefaultModel?: string | null;
  // Every configured provider, read only: why one is not used is a fixed text from the server.
  caseAssistProviders?: AssistProviderStatus[];
  // Today's use against the caps of the server configuration.
  caseAssistToday?: { calls: number; tokens: number; maxCalls: number; maxTokens: number };
}

export interface AssistProviderStatus {
  name: string;
  kind: string | null;
  model: string | null;
  external: boolean;
  // Plain http to a private-network address (Ai__AllowPrivateHttp).
  unencrypted: boolean;
  usable: boolean;
  problem: string | null;
}

export const getSystemSettings = () => request<SystemSettings>('GET', '/api/admin/settings');

export const saveSystemSettings = (settings: SystemSettings) => request<SystemSettings>('PUT', '/api/admin/settings', settings);

// Anonymous: what the read-only band and the language switcher need before anyone signs in.
export interface SystemStatus {
  readOnly: boolean;
  readOnlyMessage: string | null;
  activeLanguages: string[] | null;
  // Public by design: the Help page shows it.
  contactAddress: string | null;
  // UPD1: the id of the UI build the server serves (null: none, as behind the dev server); the page compares it with its own.
  uiBuild: string | null;
  // VERSION2: the server's build (version from the assembly, short commit or "unknown", build time in UTC or null); the About page shows it.
  version: string | null;
  commit: string | null;
  builtOn: string | null;
  // ENV1: the installation's own name (App:EnvironmentName, not from the database); null or missing: none. The footer shows it with the version.
  environmentName?: string | null;
  // MANLINK1: the address of the user manual (App:ManualUrl, not from the database); null or missing: no link in the menu and on the About page.
  manualUrl?: string | null;
  // CONVURL1: the address of the Slide Converter's download page (App:ConverterUrl, not from the database); the server sends the project's own page when nothing is set; null (set to none) or missing: the pages hide the Slide Converter.
  converterUrl?: string | null;
  // SCHEME1: the installation allows the button that opens the Slide Converter straight from the browser (App:ConverterOpen, default on); missing: off.
  converterOpen?: boolean;
}

export const getSystemStatus = () => request<SystemStatus>('GET', '/api/system/status');

// The event log (system admins and developers): our own audit log, what happened and by whom, never the content.
export interface EventRow {
  id: string;
  occurredOn: string;
  objectType: string;
  objectId: string;
  action: string;
  by: string | null;
  bySystem: boolean;
  // SIGNIN1: only on a sign-in row (objectType 'SignIn'): codes and counters. address only when the system setting recorded it.
  signIn?: SignInDetail | null;
}

export interface SignInDetail {
  method: string | null;
  reason: string | null;
  address: string | null;
  // The last row of the per-minute cap: more failures of this account in that minute are not listed.
  capped: boolean;
}

export interface EventCounts {
  all: number;
  byObjectType: Record<string, number>;
}

// The period is the grid's `extra` ('' = the last 30 days); the object type chip is its `filter`.
export type EventPeriod = '' | '7d' | 'today' | 'all';

export function periodRange(period: string, now = new Date()): { from: string | null; to: string | null } {
  const day = 24 * 60 * 60 * 1000;
  if (period === 'all') return { from: null, to: null };
  if (period === 'today') return { from: new Date(now.getFullYear(), now.getMonth(), now.getDate()).toISOString(), to: null };
  return { from: new Date(now.getTime() - (period === '7d' ? 7 : 30) * day).toISOString(), to: null };
}

export const searchEvents = (r: GridRequest) =>
  request<Paged<EventRow>>('POST', '/api/admin/events/search', {
    search: r.search || null,
    objectType: r.filter && r.filter !== 'all' ? r.filter : null,
    ...periodRange(r.extra),
    page: r.page,
    pageSize: r.pageSize,
  });

export const countEvents = (r: Pick<GridRequest, 'search' | 'extra'>) =>
  request<EventCounts>('POST', '/api/admin/events/counts', { search: r.search || null, ...periodRange(r.extra) });

// The Server page (developers only): read only. A secret key is masked; a key that is not in the server's fixed list never appears.
export interface ServerConfigEntry {
  key: string;
  value: string | null;
  secret: boolean;
  isSet: boolean;
}

export interface ServerInfo {
  version: string;
  maxUploadBytes: number;
  paths: { name: string; path: string; exists: boolean }[];
  storageProfiles: string[];
  defaultStorageProfile: string;
  config: ServerConfigEntry[];
}

export const getServerInfo = () => request<ServerInfo>('GET', '/api/admin/server');

// VS1: the setting that names the value set folder and the folder's name (its last path segment, never the full path; null: not set).
export interface ValueSetFolder {
  setting: string;
  folderName: string | null;
}

export const getValueSetFolder = () => request<ValueSetFolder>('GET', '/api/admin/value-sets');

// IMG1: where the old images stand (system admins): counts per import status, whether the read-only share is configured and reachable.
// Never a path or a file name.
export type LegacyImageStatus = 'NotChecked' | 'OnShare' | 'Moved' | 'Missing' | 'NeedsConversion';

export interface LegacyImagesOverview {
  enabled: boolean;
  reachable: boolean;
  counts: { status: LegacyImageStatus; count: number }[];
  total: number;
  files: number;
}

export const getLegacyImagesOverview = () => request<LegacyImagesOverview>('GET', '/api/admin/legacy-images');
