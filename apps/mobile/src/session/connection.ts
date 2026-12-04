import { computed, ref } from 'vue';
import { getMe } from '@ui/api/account';
import { configureTransport, type Transport } from '@ui/api/transport';
import { addTermsRequiredListener } from '@ui/api/http';
import type { Platform } from '../platform/types';
import { isTooOld } from './appVersion';
import { clearPairing, loadPairing, savePairing, type Pairing } from './pairingStore';
import type { PairedDevice } from './redeem';

// removed and expired are final (the server ended the device): the stored token goes at once. refused is the account that cannot be used right now
// (locked, disabled) or a 401 without a reason (a proxy): the pairing stays, the person may try again or remove it from the phone.
export type ConnectionKind = 'starting' | 'unpaired' | 'ready' | 'removed' | 'expired' | 'refused' | 'tooOld' | 'terms' | 'unreachable';

export interface ConnectionDeps {
  platform: Platform;
  appVersion: string;
  fetcher?: typeof fetch;
  configure?: (transport: Partial<Transport>) => void;
  // Everything of the account that lives in memory (counts, groups, drafts, the stream) goes when the pairing ends.
  wipe?: () => void;
  // The offline copy (MOB3). onPaired opens it for this pairing; wipeData deletes it (device removed or expired, unpair); lockData makes it unreadable
  // until a sync confirms the device (the server refused it); canWorkOffline: a readable copy exists, so a server that cannot be reached is no reason
  // to stop the app.
  onPaired?: (deviceId: string) => Promise<void>;
  wipeData?: () => Promise<void>;
  lockData?: () => void;
  canWorkOffline?: () => boolean;
  now?: () => Date;
}

export type UnpairOutcome = 'done' | 'unreachable' | 'failed';

// The app's one connection to its one server: the pairing (token in memory, a copy in secure storage), and what the server last said about
// this device. Every screen reads `kind`; the status screens (removed, expired, too old, terms, unreachable) are chosen from it.
export function createConnection(deps: ConnectionDeps) {
  const fetcher = deps.fetcher ?? ((input: RequestInfo | URL, init?: RequestInit) => fetch(input, init));
  const configure = deps.configure ?? configureTransport;
  const kind = ref<ConnectionKind>('starting');
  const pairing = ref<Pairing | null>(null);
  const minimumVersion = ref<string | null>(null);
  let token: string | null = null;
  let lastRefusal: string | null = null;

  const server = computed(() => pairing.value?.server ?? null);

  function useToken(next: Pairing) {
    token = next.token;
    pairing.value = { ...next, token: '' };
    configure({
      baseUrl: next.server,
      bearer: true,
      headers: (): Record<string, string> => (token ? { Authorization: `Bearer ${token}` } : {}),
      onUnauthorized: (code) => refuse(code),
    });
  }

  const kindFor = (code: string | null): ConnectionKind => (code === 'Device.Removed' ? 'removed' : code === 'Device.Expired' ? 'expired' : 'refused');

  function dropCredentials() {
    token = null;
    void clearPairing(deps.platform.secureStorage).catch(() => undefined);
  }

  function refuse(code: string | null) {
    // A final state stays: calls still in flight when the token was dropped answer 401 without a reason.
    if (kind.value === 'removed' || kind.value === 'expired') return;
    lastRefusal = code;
    if (kind.value === 'unpaired' || kind.value === 'starting') return;
    deps.wipe?.();
    kind.value = kindFor(code);
    if (kind.value === 'removed' || kind.value === 'expired') {
      dropCredentials();
      void deps.wipeData?.();
    } else if (code === 'Device.Refused') {
      deps.lockData?.();
    }
  }

  addTermsRequiredListener(() => {
    if (kind.value === 'ready') kind.value = 'terms';
  });

  async function checkServer(): Promise<ConnectionKind> {
    const base = pairing.value?.server;
    if (!base) return 'unpaired';
    try {
      const response = await fetcher(`${base}/api/version`, { headers: { Accept: 'application/json' }, credentials: 'omit', redirect: 'error' });
      if (!response.ok) return 'unreachable';
      const body = (await response.json().catch(() => null)) as { minimumAppVersion?: unknown } | null;
      minimumVersion.value = typeof body?.minimumAppVersion === 'string' ? body.minimumAppVersion : null;
    } catch {
      return 'unreachable';
    }

    if (isTooOld(deps.appVersion, minimumVersion.value)) return 'tooOld';
    const me = await getMe();
    if (me.ok) return 'ready';
    if (me.status === 401) return kindFor(lastRefusal);
    if (me.status === 403 && me.code === 'Account.TermsRequired') return 'terms';
    return 'unreachable';
  }

  async function check(): Promise<void> {
    const result = await checkServer();
    if (result === 'removed' || result === 'expired') {
      deps.wipe?.();
      dropCredentials();
      await deps.wipeData?.();
    } else if (result === 'refused') {
      deps.wipe?.();
      if (lastRefusal === 'Device.Refused') deps.lockData?.();
    }

    kind.value = result === 'unreachable' && deps.canWorkOffline?.() ? 'ready' : result;
  }

  async function start(): Promise<void> {
    const stored = await loadPairing(deps.platform.secureStorage);
    if (!stored) {
      // A wipe the process did not finish (it died after the pairing was cleared) is made good here; it needs no open copy.
      await deps.wipeData?.();
      kind.value = 'unpaired';
      return;
    }

    useToken(stored);
    await deps.onPaired?.(stored.deviceId);
    await check();
  }

  // After the redeem: the token goes to secure storage first, then into memory. The screen shows the account and calls finishPairing().
  async function adopt(target: string, paired: PairedDevice): Promise<void> {
    const next: Pairing = { server: target, token: paired.token, deviceId: paired.deviceId, accountName: paired.displayName, pairedOn: (deps.now?.() ?? new Date()).toISOString() };
    await savePairing(deps.platform.secureStorage, next);
    useToken(next);
    await deps.onPaired?.(next.deviceId);
  }

  function finishPairing() {
    kind.value = 'ready';
  }

  async function retry(): Promise<void> {
    kind.value = 'starting';
    await check();
  }

  async function forgetLocally(): Promise<void> {
    await clearPairing(deps.platform.secureStorage);
    token = null;
    pairing.value = null;
    configure({});
    deps.wipe?.();
    await deps.wipeData?.();
    kind.value = 'unpaired';
  }

  // The app removes only itself (DELETE /api/devices/self); a dead token (401) means it is gone already.
  async function unpair(): Promise<UnpairOutcome> {
    const base = pairing.value?.server;
    if (!base || !token) {
      await forgetLocally();
      return 'done';
    }

    const abort = new AbortController();
    const timer = setTimeout(() => abort.abort(), 8000);
    try {
      const response = await fetcher(`${base}/api/devices/self`, {
        signal: abort.signal,
        method: 'DELETE',
        headers: { Authorization: `Bearer ${token}`, Accept: 'application/json' },
        credentials: 'omit',
        redirect: 'error',
      });
      if (response.status === 204 || response.status === 401) {
        await forgetLocally();
        return 'done';
      }

      return 'failed';
    } catch {
      return 'unreachable';
    } finally {
      clearTimeout(timer);
    }
  }

  // The way out of every status screen: the device is removed on the server when it can be reached (no wait for a server that is gone), and the
  // phone forgets the pairing and everything of it either way.
  async function removeFromPhone(): Promise<void> {
    if (token && kind.value !== 'removed' && kind.value !== 'expired') await unpair();
    await forgetLocally();
  }

  const authHeaders = (): Record<string, string> => (token ? { Authorization: `Bearer ${token}` } : {});

  return { kind, pairing, server, minimumVersion, authHeaders, removeFromPhone, start, adopt, finishPairing, retry, check, unpair, forgetLocally, refuse };
}

export type Connection = ReturnType<typeof createConnection>;
