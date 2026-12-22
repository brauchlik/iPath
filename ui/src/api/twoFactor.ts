import { request } from './http';

// ADMIN2FA1 (docs/api-for-ui.md, "Two-factor authentication for system admins"): a system admin's authenticator app and the code that unlocks the
// sensitive admin functions for the session.
export interface TwoFactorStatus {
  enabled: boolean;
  enabledOn: string | null;
  recoveryCodesLeft: number;
  setupPending: boolean;
  // This session has shown a code (and until when).
  verified: boolean;
  verifiedUntil: string | null;
}

export interface TwoFactorSetup {
  secret: string;
  uri: string;
  expiresOn: string;
}

export interface RecoveryCodes {
  recoveryCodes: string[];
}

export const getTwoFactor = () => request<TwoFactorStatus>('GET', '/api/account/two-factor');

// password: the current password (null for an account without one: a recent external sign-in is the re-authentication); code: needed when two-factor is already on.
export const startTwoFactorSetup = (password: string | null, code?: string) =>
  request<TwoFactorSetup>('POST', '/api/account/two-factor/setup', { password, code: code ?? null });

export const confirmTwoFactor = (code: string) => request<RecoveryCodes>('POST', '/api/account/two-factor/confirm', { code });

// A code from the app, or a recovery code.
export const verifyTwoFactor = (code: string) => request<{ verifiedUntil: string }>('POST', '/api/account/two-factor/verify', { code });

export const disableTwoFactor = (password: string | null, code: string) => request<void>('POST', '/api/account/two-factor/disable', { password, code });

export const newRecoveryCodes = (code: string) => request<RecoveryCodes>('POST', '/api/account/two-factor/recovery-codes', { code });
