import type { ApiFailure } from '../api/http';
import type { PasswordRule } from '../api/types';
import { errorMessageKey } from './errorMessages';
import { brokenRules } from './passwordRules';

// ACCT1: the checks of the "change password" form and the mapping of the server's refusals to the field they belong to. The server stays the judge:
// this only saves a round trip and puts the message where the person looks.
export type PasswordFieldName = 'current' | 'new' | 'repeat' | 'form';

export interface FieldProblem {
  field: PasswordFieldName;
  key: string;
}

export function validateChange(
  input: { current: string; next: string; repeat: string },
  rules: readonly PasswordRule[] | null,
): FieldProblem | null {
  if (!input.current) return { field: 'current', key: 'security.password.currentRequired' };
  if (!input.next) return { field: 'new', key: 'error.Account.PasswordRequired' };
  if (rules && brokenRules(rules, input.next).length > 0) return { field: 'new', key: 'error.Account.WeakPassword' };
  if (input.next !== input.repeat) return { field: 'repeat', key: 'security.password.mismatch' };
  return null;
}

// A wrong current password is shown at the current-password field; a weak or missing new one at the new-password field; everything else (locked out for too
// many wrong tries, read-only site, a 429, a network failure) is one message above the form.
export function mapFailure(failure: ApiFailure): FieldProblem {
  if (failure.code === 'Account.PasswordMismatch') return { field: 'current', key: 'error.Account.PasswordMismatch' };
  if (failure.code === 'Account.WeakPassword' || failure.code === 'Account.PasswordRequired') return { field: 'new', key: errorMessageKey(failure) };
  return { field: 'form', key: errorMessageKey(failure) };
}
