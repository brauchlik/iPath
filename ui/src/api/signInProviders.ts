import { request } from './http';

// GOOGLE1: the sign-in providers of Admin > System (system admins only). The client secret is write-only: it is sent when typed, never read back;
// the page only learns whether one is saved, and since when. Saving is a sensitive admin function (the shared request() handles the code dialog).
export type SignInSource = 'None' | 'Settings' | 'Configuration';

export interface SignInProvider {
  id: 'google' | 'oidc';
  enabled: boolean;
  clientId: string | null;
  authority: string | null;
  displayName: string | null;
  secretSet: boolean;
  secretSetOn: string | null;
  // The key ring that protected the secret is gone: it has to be entered again.
  secretUnreadable: boolean;
  source: SignInSource;
  active: boolean;
  // The address to register at the provider.
  redirectUri: string;
  // SETSRC1: what the sign-in uses right now (same resolver as the live sign-in); the secret is only "set".
  effective: SignInEffective;
}

export interface SignInEffective {
  source: SignInSource;
  active: boolean;
  clientId: string | null;
  authority: string | null;
  displayName: string | null;
  secretSet: boolean;
}

export interface SignInProviders {
  google: SignInProvider;
  oidc: SignInProvider;
  version: string;
}

// clientSecret: a text replaces, null keeps, clearSecret drops. authority and displayName are the OpenID Connect ones.
export interface SignInProviderForm {
  version: string;
  enabled: boolean;
  clientId: string | null;
  authority?: string | null;
  displayName?: string | null;
  clientSecret: string | null;
  clearSecret: boolean;
}

export interface SignInCheck {
  ok: boolean;
  code: string;
  message: string;
}

export const getSignInProviders = () => request<SignInProviders>('GET', '/api/admin/sign-in-providers');

export const saveSignInProvider = (id: SignInProvider['id'], form: SignInProviderForm) =>
  request<SignInProviders>('PUT', `/api/admin/sign-in-providers/${id}`, form);

export const checkSignInProvider = (id: SignInProvider['id']) => request<SignInCheck>('POST', `/api/admin/sign-in-providers/${id}/check`);
