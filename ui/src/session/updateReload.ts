import { ref } from 'vue';
import { hasPendingChanges } from '../admin/unsavedChanges';

// A page that stayed open over a server update still runs the old program. The new server has other file names, so loading a page
// part fails. That is answered with one reload (same address); a second failure within a minute is a real problem, and then the
// page says so instead of reloading in a loop. The time of the last reload is kept in sessionStorage.
export const reloadStorageKey = 'ipath.updateReloadAt';
export const reloadWindowMs = 60_000;

export type ReloadOutcome = 'reloaded' | 'message' | 'ignored';

// True: the page shows "The application was updated. Reload this page." with a Reload button (App.vue).
export const updateNotice = ref(false);

export interface Reloader {
  storage: Pick<Storage, 'getItem' | 'setItem'>;
  now: () => number;
  reload: () => void;
  isDirty: () => boolean;
}

export function createReloader(deps: Reloader) {
  let reloading = false;

  return function onLoadFailure(): ReloadOutcome {
    // The reload is under way: further failures of the same page (the preload event and the router report one loss twice) count once.
    if (reloading) return 'ignored';
    const now = deps.now();
    let last = NaN;
    try {
      last = Number(deps.storage.getItem(reloadStorageKey));
    } catch {
      // Storage refused (private mode): treat as never reloaded; the one-minute rule cannot be kept, so be safe and show the message.
      return show();
    }
    // A form with typed input is not thrown away silently.
    if (deps.isDirty() || (Number.isFinite(last) && last > 0 && now - last < reloadWindowMs)) return show();
    try {
      deps.storage.setItem(reloadStorageKey, String(now));
    } catch {
      return show();
    }
    reloading = true;
    deps.reload();
    return 'reloaded';
  };

  function show(): ReloadOutcome {
    updateNotice.value = true;
    return 'message';
  }
}

export const isLoadFailure = (error: unknown) =>
  error instanceof Error && /dynamically imported module|Importing a module script failed|Unable to preload CSS/i.test(error.message);

// main.ts: the Vite preload event and the router's failed navigation (a route's import()).
export function installUpdateReload(target: Window, router: { onError: (handler: (error: unknown) => void) => unknown }) {
  const onLoadFailure = createReloader({
    storage: target.sessionStorage,
    now: () => Date.now(),
    reload: () => target.location.reload(),
    isDirty: hasPendingChanges,
  });
  target.addEventListener('vite:preloadError', (event) => {
    event.preventDefault();
    onLoadFailure();
  });
  router.onError((error) => {
    if (isLoadFailure(error)) onLoadFailure();
  });
}
