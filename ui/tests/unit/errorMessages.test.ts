import { describe, expect, it } from 'vitest';
import en from '../../src/locales/en.json';
import { errorMessageKey, handledErrorCodes } from '../../src/account/errorMessages';

describe('errorMessageKey', () => {
  it.each([
    [401, 'Account.InvalidCredentials', 'error.Account.InvalidCredentials'],
    [403, 'Account.EmailNotConfirmed', 'error.Account.EmailNotConfirmed'],
    [403, 'Account.Disabled', 'error.Account.Disabled'],
    [403, 'Account.Banned', 'error.Account.Banned'],
    [403, 'Account.LockedByAdmin', 'error.Account.LockedByAdmin'],
    [403, 'Account.PasswordChangeRequired', 'error.Account.PasswordChangeRequired'],
    [403, 'Account.TermsRequired', 'error.Account.TermsRequired'],
    [409, 'Account.UserNameTaken', 'error.Account.UserNameTaken'],
    [400, 'Account.UserNameContainsAt', 'error.Account.UserNameContainsAt'],
    [409, 'Account.EmailIsUserName', 'error.Account.EmailIsUserName'],
    [400, 'Account.WeakPassword', 'error.Account.WeakPassword'],
    [400, 'Account.InvalidEmail', 'error.Account.InvalidEmail'],
    [400, 'Account.InvalidToken', 'error.Account.InvalidToken'],
    [409, 'Terms.Outdated', 'error.Terms.Outdated'],
    [409, 'Community.RegistrationClosed', 'error.Community.RegistrationClosed'],
    [404, 'Case.NotFound', 'error.Case.NotFound'],
    [409, 'Case.NotPublished', 'error.Case.NotPublished'],
    [403, 'Slides.NotEnabled', 'error.Slides.NotEnabled'],
    [400, 'Comment.TextRequired', 'error.Comment.TextRequired'],
    [400, 'Comment.TextLength', 'error.Comment.TextLength'],
  ])('errorMessageKey_%i %s_ReturnsItsOwnKey', (status, code, key) => {
    expect(errorMessageKey({ status, code })).toBe(key);
  });

  it.each([
    [403, 'Request.CrossOrigin'],
    [500, null],
    [400, null],
    [404, 'Something.New'],
    [401, null],
  ])('errorMessageKey_UnknownOrNoCode_Generic (%i %s)', (status, code) => {
    expect(errorMessageKey({ status, code })).toBe('common.error.generic');
  });

  it('errorMessageKey_429_TooManyRequests', () => {
    expect(errorMessageKey({ status: 429, code: null })).toBe('common.error.tooManyRequests');
  });

  it('errorMessageKey_429AddressBlocked_ItsOwnMessage', () => {
    expect(errorMessageKey({ status: 429, code: 'SignIn.AddressBlocked' })).toBe('error.SignIn.AddressBlocked');
  });

  it('errorMessageKey_NoAnswer_Network', () => {
    expect(errorMessageKey({ status: 0, code: null })).toBe('common.error.network');
  });

  it('handledErrorCodes_Every_HasAnEnglishText', () => {
    const missing = handledErrorCodes.filter((code) => !(`error.${code}` in en));
    expect(missing).toEqual([]);
  });
});
