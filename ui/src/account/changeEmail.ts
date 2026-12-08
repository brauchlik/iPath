import type { ApiFailure } from '../api/http';
import { errorMessageKey } from './errorMessages';

// EMAIL3: the checks of the "change e-mail" form and the mapping of the server's refusals to the field they belong to. The server stays the judge (it also
// tells nothing about whether an address is taken): this only saves a round trip and puts the message where the person looks.
export type EmailFieldName = 'email' | 'current' | 'form';

export interface EmailFieldProblem {
  field: EmailFieldName;
  key: string;
}

// One "@" with something on both sides and no blank: the server checks the address properly.
const looksLikeAddress = /^[^\s@]+@[^\s@]+$/;

export function validateEmailChange(input: { email: string; current: string }, currentAddress: string): EmailFieldProblem | null {
  const email = input.email.trim();
  if (!looksLikeAddress.test(email)) return { field: 'email', key: 'error.Account.InvalidEmail' };
  if (email.toLowerCase() === currentAddress.trim().toLowerCase()) return { field: 'email', key: 'error.Account.EmailUnchanged' };
  if (!input.current) return { field: 'current', key: 'security.password.currentRequired' };
  return null;
}

// A wrong current password is shown at its field; an unusable address at the address field; everything else (no password, locked out for too many wrong tries,
// the admin's code, read-only site, a 429, a network failure) is one message above the form.
export function mapEmailFailure(failure: ApiFailure): EmailFieldProblem {
  if (failure.code === 'Account.PasswordMismatch') return { field: 'current', key: 'error.Account.PasswordMismatch' };
  if (failure.code === 'Account.InvalidEmail' || failure.code === 'Account.EmailUnchanged' || failure.code === 'Account.EmailIsUserName') {
    return { field: 'email', key: errorMessageKey(failure) };
  }

  return { field: 'form', key: errorMessageKey(failure) };
}
