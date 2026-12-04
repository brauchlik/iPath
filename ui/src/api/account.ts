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

// Finishes the external sign-in that ended on the registration page; the email and its confirmation come from the provider.
export const completeExternalRegistration = (provider: string, body: { userName: string; firstName: string | null; familyName: string | null }) =>
  request<void>('POST', `/api/account/${provider}/complete`, body);

export const getMe = () => request<Me>('GET', '/api/account/me');

// The front page registers for the default community, so "community" is left out on purpose.
export const register = (body: RegisterRequest) => request<void>('POST', '/api/account/register', body);

export const confirmEmail = (body: ConfirmEmailRequest) => request<void>('POST', '/api/account/confirm-email', body);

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
