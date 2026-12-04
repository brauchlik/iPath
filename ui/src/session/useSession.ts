import { computed, readonly, ref } from 'vue';
import { getMe, logout } from '../api/account';
import { onTermsRequired } from '../api/http';
import type { Me } from '../api/types';
import { clearDrafts, setDraftOwner } from '../content/commentDrafts';
import { forgetNotifications } from '../notifications/useNotifications';

const me = ref<Me | null>(null);
const loaded = ref(false);
// Set when any call answered 403 Account.TermsRequired, until /me is read again.
const termsRefused = ref(false);

// The terms gate (api-for-ui.md §6.4): shown before anything else while the signed-in account must accept the terms.
const termsGate = computed(() => me.value !== null && (me.value.account.termsRequired || termsRefused.value));

onTermsRequired(() => {
  termsRefused.value = true;
});

// After the user's own password change a call still carrying the old cookie answers 401 before the browser holds the
// refreshed one, so a 401 is asked once more after a short wait before it counts as a lost session.
let reprobeDelayMs = 400;

export function setReprobeDelay(ms: number): void {
  reprobeDelayMs = ms;
}

async function probe() {
  const first = await getMe();
  if (first.ok || first.status !== 401) return first;
  await new Promise((resolve) => setTimeout(resolve, reprobeDelayMs));
  return getMe();
}

async function refresh(): Promise<void> {
  const result = await probe();
  me.value = result.ok ? result.data : null;
  // A session that has ended (401) drops the drafts like a sign-out; a network failure keeps them (N1b rule D4).
  if (!result.ok && result.status === 401) clearDrafts();
  setDraftOwner(result.ok ? result.data.account.id : null);
  termsRefused.value = false;
  loaded.value = true;
}

async function signOut(): Promise<boolean> {
  const result = await logout();
  if (result.ok) {
    me.value = null;
    clearDrafts();
    setDraftOwner(null);
    forgetNotifications();
    termsRefused.value = false;
  }

  return result.ok;
}

// The app offline: the account as the phone last saw it, in place of the answer it cannot fetch.
function seed(stored: Me): void {
  me.value = stored;
  loaded.value = true;
  setDraftOwner(stored.account.id);
}

// The app's wipe (unpair, removed, expired): nothing of the account stays in memory.
function forget(): void {
  me.value = null;
  loaded.value = false;
  termsRefused.value = false;
}

export function useSession() {
  return { me: readonly(me), loaded: readonly(loaded), termsGate, refresh, seed, signOut, forget };
}
