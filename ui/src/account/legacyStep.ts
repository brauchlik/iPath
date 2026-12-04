import { shallowRef } from 'vue';
import type { ApiFailure } from '../api/http';
import type { PasswordRule } from '../api/types';
import { parseRules } from './passwordRules';

// The weak legacy password step (api-for-ui.md §2). The proof lives in this module's memory only: never in the address,
// never in localStorage or sessionStorage. A reload loses it, and the step's page sends the user back to sign-in.
export interface LegacyStep {
  userId: string;
  proof: string;
  rules: PasswordRule[];
  account: string;
  rememberMe: boolean;
  // D1: 'PasswordReset' when an administrator set the password from the server; the page words it differently.
  reason: 'LegacyPassword' | 'PasswordReset';
}

const step = shallowRef<LegacyStep | null>(null);
// One message for the sign-in page after the step ended without success (expired or used proof); memory only, too.
const signInNotice = shallowRef<string | null>(null);

export function legacyStepFrom(failure: ApiFailure, account: string, rememberMe: boolean): LegacyStep | null {
  const extensions = failure.extensions ?? {};
  const { userId, proof } = extensions;
  const rules = parseRules(extensions.passwordRules);
  if (typeof userId !== 'string' || typeof proof !== 'string' || proof.length === 0 || rules === null) {
    return null;
  }

  const reason = extensions.reason === 'PasswordReset' ? 'PasswordReset' : 'LegacyPassword';
  return { userId, proof, rules, account, rememberMe, reason };
}

export function startLegacyStep(value: LegacyStep): void {
  step.value = value;
}

export function currentLegacyStep(): LegacyStep | null {
  return step.value;
}

export function endLegacyStep(noticeKey: string | null = null): void {
  step.value = null;
  signInNotice.value = noticeKey;
}

export function takeSignInNotice(): string | null {
  const key = signInNotice.value;
  signInNotice.value = null;
  return key;
}
