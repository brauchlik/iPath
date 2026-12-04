import { onBeforeUnmount, onMounted, ref } from 'vue';
import { getSystemStatus, type SystemStatus } from '../api/system';

// What anyone may know before signing in: the read-only band and the languages that are offered. One shared state; the app asks the
// server now and then (a switch of read-only mode shows within a minute), and the system page asks again after its own save.
const status = ref<SystemStatus>({ readOnly: false, readOnlyMessage: null, activeLanguages: null, contactAddress: null, uiBuild: null, version: null, commit: null, builtOn: null });
const pollEvery = 60_000;

export async function refreshSystemStatus(): Promise<void> {
  const result = await getSystemStatus();
  if (result.ok) status.value = result.data;
}

// The server names the build of the UI it serves (null: it serves none, as behind the dev server). A different one than the page was built
// with means the server was updated since this page was loaded (UPD1).
export const newVersionAvailable = (served: string | null | undefined, own: string) => !!served && served !== own;

export const useSystemStatus = () => status;

// The app root calls this once: it asks at start and then every minute while the app is open.
export function usePollSystemStatus(): void {
  let timer: ReturnType<typeof setInterval> | undefined;
  onMounted(() => {
    void refreshSystemStatus();
    timer = setInterval(() => void refreshSystemStatus(), pollEvery);
  });
  onBeforeUnmount(() => clearInterval(timer));
}

// The languages the switcher offers: the active ones (null: all the app ships), English always, and the one in use.
export function offeredLocales<T extends string>(shipped: readonly T[], active: readonly string[] | null, current: string): T[] {
  return shipped.filter((code) => code === 'en' || code === current || active === null || active.includes(code));
}
