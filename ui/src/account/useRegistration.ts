import { ref } from 'vue';
import { getRegistration } from '../api/account';
import type { RegistrationPage } from '../api/types';

const page = ref<RegistrationPage | null>(null);
const failed = ref(false);
let pending: Promise<void> | null = null;

async function load(): Promise<void> {
  const result = await getRegistration();
  page.value = result.ok ? result.data : null;
  failed.value = !result.ok;
}

// One shared copy for the landing, the sign-in form and the register page; reload() fetches the terms again.
export function useRegistration() {
  pending ??= load();
  return {
    page,
    failed,
    ready: () => pending as Promise<void>,
    reload: () => (pending = load()),
    // A failed answer (a 429, the server away) is not kept for good: the register page asks again when it opens.
    retryIfFailed: () => {
      if (failed.value) {
        failed.value = false;
        pending = load();
      }
      return pending as Promise<void>;
    },
  };
}
