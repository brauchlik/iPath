import type { PushSettings } from '../api/push';
import type { SignInEffective } from '../api/signInProviders';
import type { SettingSource } from './SettingSourceLine.vue';

type Translate = (key: string, params?: Record<string, unknown>) => string;

// SETSRC1: the lines of the "in use" box of the sign-in providers and of push. Only values the server reports as in force; a secret is "set" or "not set".
export function signInLines(t: Translate, id: string, e: SignInEffective): string[] {
  if (e.source === 'None') return [];
  return [
    ...(id === 'oidc' && e.authority ? [t('admin.source.authority', { value: e.authority })] : []),
    ...(id === 'oidc' && e.displayName ? [t('admin.source.displayName', { value: e.displayName })] : []),
    ...(e.clientId ? [t('admin.source.clientId', { value: e.clientId })] : []),
    t(e.secretSet ? 'admin.source.secretSet' : 'admin.source.secretNotSet'),
    ...(e.active ? [] : [t('admin.source.switchedOff')]),
  ];
}

// The project id and the key file each come from the page or from the server configuration: one source, or "mixed", or none.
export function pushSource(s: PushSettings): SettingSource {
  const sources = new Set([s.projectIdSource, s.keySource].filter((x) => x !== 'None'));
  return sources.size === 0 ? 'None' : sources.size === 2 ? 'Mixed' : (sources.values().next().value as SettingSource);
}

// The state is the status line's own (the server's decision): only "On" is in use; off, incomplete or unreadable values are not.
export const pushIdle = (s: PushSettings) => s.state !== 'On';

export function pushLines(t: Translate, s: PushSettings): string[] {
  if (pushSource(s) === 'None') return [];
  const key = s.state === 'KeyUnreadable' ? 'admin.source.keyUnreadable' : s.keySource === 'None' ? 'admin.source.keyNotSet' : 'admin.source.keySet';
  return [
    ...(s.projectId ? [t('admin.source.project', { value: s.projectId })] : []),
    t(key),
    ...(s.state === 'Off' ? [t('admin.source.switchedOff')] : []),
  ];
}
