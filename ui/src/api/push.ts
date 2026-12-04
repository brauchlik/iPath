import { request } from './http';

// PUSH1: the "Push notifications (Firebase)" settings of Admin > System (system admins only). The service-account key is write-only: it is sent when entered, never read
// back; the page only learns whether one is saved, and since when. Saving is a sensitive admin function (the shared request() handles the code dialog).
export type PushSource = 'None' | 'Settings' | 'Configuration';

// Off: the switch is off (the default). KeyMissing: on, but the project id or the key is not there. KeyUnreadable: a key is there but cannot be used.
export type PushState = 'Off' | 'KeyMissing' | 'KeyUnreadable' | 'On';

export interface PushSettings {
  enabled: boolean;
  projectId: string | null;
  projectIdSource: PushSource;
  keySet: boolean;
  keySetOn: string | null;
  keySource: PushSource;
  state: PushState;
  version: string;
}

// serviceAccountKey: a text (the JSON file) replaces, null keeps; clearKey drops the saved key.
export interface PushSettingsForm {
  version: string;
  enabled: boolean;
  projectId: string | null;
  serviceAccountKey: string | null;
  clearKey: boolean;
}

export const getPushSettings = () => request<PushSettings>('GET', '/api/admin/push');

export const savePushSettings = (form: PushSettingsForm) => request<PushSettings>('PUT', '/api/admin/push', form);
