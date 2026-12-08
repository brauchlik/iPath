import { describe, expect, it } from 'vitest';
import { mapEmailFailure, validateEmailChange } from '../../src/account/changeEmail';
import type { ApiFailure } from '../../src/api/http';

// EMAIL3: the logic of the "change email address" form: what is refused before a round trip, and where each server refusal is shown.
const failure = (status: number, code: string | null): ApiFailure => ({ ok: false, status, code, errors: {} });
const current = 'me@example.org';

describe('validateEmailChange', () => {
  it('validateEmailChange_BadAddressSameAddressOrMissingPassword_NamesTheFieldAndTheMessage', () => {
    expect(validateEmailChange({ email: '', current: 'pw' }, current)).toEqual({ field: 'email', key: 'error.Account.InvalidEmail' });
    expect(validateEmailChange({ email: 'not an address', current: 'pw' }, current)).toEqual({ field: 'email', key: 'error.Account.InvalidEmail' });
    expect(validateEmailChange({ email: ' ME@example.org ', current: 'pw' }, current)).toEqual({ field: 'email', key: 'error.Account.EmailUnchanged' });
    expect(validateEmailChange({ email: 'new@example.org', current: '' }, current)).toEqual({ field: 'current', key: 'security.password.currentRequired' });
    expect(validateEmailChange({ email: 'new@example.org', current: 'pw' }, current)).toBeNull();
  });
});

describe('mapEmailFailure', () => {
  it('mapEmailFailure_WrongPasswordAndUnusableAddress_AreShownAtTheirFields', () => {
    expect(mapEmailFailure(failure(400, 'Account.PasswordMismatch'))).toEqual({ field: 'current', key: 'error.Account.PasswordMismatch' });
    expect(mapEmailFailure(failure(400, 'Account.InvalidEmail'))).toEqual({ field: 'email', key: 'error.Account.InvalidEmail' });
    expect(mapEmailFailure(failure(409, 'Account.EmailIsUserName'))).toEqual({ field: 'email', key: 'error.Account.EmailIsUserName' });
  });

  it('mapEmailFailure_NoPasswordLockedOutAndTheAdminsCode_AreOneMessageAboveTheForm', () => {
    expect(mapEmailFailure(failure(409, 'Account.NoPassword'))).toEqual({ field: 'form', key: 'error.Account.NoPassword' });
    expect(mapEmailFailure(failure(403, 'Account.LockedOut'))).toEqual({ field: 'form', key: 'error.Account.LockedOut' });
    expect(mapEmailFailure(failure(403, 'Admin.TwoFactorStepUpRequired'))).toEqual({ field: 'form', key: 'error.Admin.TwoFactorStepUpRequired' });
  });
});
