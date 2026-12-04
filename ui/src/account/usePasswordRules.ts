import { readonly, ref } from 'vue';
import { getPasswordRules } from '../api/account';
import type { PasswordRule } from '../api/types';
import { parseRules } from './passwordRules';

// The server's password rules, loaded once per page load. null until they arrive (or when they could not be read):
// the form then shows no list and leaves the judgement to the server.
const rules = ref<PasswordRule[] | null>(null);
let pending: Promise<void> | null = null;

function ensure(): Promise<void> {
  if (rules.value || pending) return pending ?? Promise.resolve();
  pending = getPasswordRules()
    .then((result) => {
      rules.value = result.ok ? parseRules(result.data) : null;
    })
    .finally(() => {
      pending = null;
    });
  return pending;
}

export function usePasswordRules() {
  void ensure();
  return { rules: readonly(rules), ensure };
}
