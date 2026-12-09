import { request } from './http';
import type {
  ConfirmEmailRequest, CurrentTerms, LegacyPasswordRequest, LoginRequest, Me, PasswordRule, RegisterRequest, RegistrationPage,
} from './types';

export const getRegistration = () => request<RegistrationPage>('GET', '/api/registration');

export const login = (body: LoginRequest) => request<void>('POST', '/api/account/login', body);

export const logout = () => request<void>('POST', '/api/account/logout');

// One per configured provider; the sign-in page offers a button for each.
export interface ExternalProvider {
  id: string;
  displayName: string;
}

export const getExternalProviders = () => request<ExternalProvider[]>('GET', '/api/account/external-providers');

// GOOG2: what the provider verified about the person whose external sign-in is waiting in this browser (401 when there is none).
export interface PendingExternalSignIn {
  email: string;
  givenName: string | null;
  familyName: string | null;
  providerDisplayName: string;
}

export const getPendingExternalSignIn = (provider: string) =>
  request<PendingExternalSignIn>('GET', `/api/account/${provider}/pending`);

// Finishes the external sign-in that ended on the registration page; the email and its confirmation come from the provider.
// GOOG3: the terms versions are sent only when a default community takes the application (the versions the page showed).
export const completeExternalRegistration = (
  provider: string,
  body: { userName: string; firstName: string | null; familyName: string | null; generalTermsVersion?: number | null; communityTermsVersion?: number | null },
) =>
  request<void>('POST', `/api/account/${provider}/complete`, body);

export const getMe = () => request<Me>('GET', '/api/account/me');

// The front page registers for the default community, so "community" is left out on purpose.
export const register = (body: RegisterRequest) => request<void>('POST', '/api/account/register', body);

export const confirmEmail = (body: ConfirmEmailRequest) => request<void>('POST', '/api/account/confirm-email', body);

// EMAIL3: the link to a new address (the address travels in the link with the token).
export const confirmEmailChange = (body: ConfirmEmailRequest & { email: string }) => request<void>('POST', '/api/account/email/confirm', body);

export const resendConfirmation = (email: string) =>
  request<void>('POST', '/api/account/confirm-email/resend', { email });

// Always 202 for a well-formed address, whether or not an account can use it (no account enumeration).
export const forgotPassword = (email: string) => request<void>('POST', '/api/account/password/forgot', { email });

export const resetPassword = (body: ConfirmEmailRequest & { newPassword: string }) =>
  request<void>('POST', '/api/account/password/reset', body);

export const getPasswordRules = () => request<PasswordRule[]>('GET', '/api/account/password-rules');

export const completeLegacyPassword = (body: LegacyPasswordRequest) => request<void>('POST', '/api/account/password/legacy', body);

export const getCurrentTerms = () => request<CurrentTerms>('GET', '/api/terms/current');

export const acceptTerms = (version: number) => request<void>('POST', '/api/account/terms', { version });

// ACCT1: the signed-in person changes their own password. 204; a wrong current password counts towards the sign-in lockout.
export const changePassword = (currentPassword: string, newPassword: string) =>
  request<void>('POST', '/api/account/password/change', { currentPassword, newPassword });

// EMAIL3: the signed-in person asks for a new address. 202 whether or not the address is free: a link goes to it only when it can be used; the account keeps its
// address until the link is used. A system admin also needs a verified code (the step-up dialog opens on its own).
export const requestEmailChange = (newEmail: string, currentPassword: string) =>
  request<void>('POST', '/api/account/email/change', { newEmail, currentPassword });
