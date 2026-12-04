import { recordFailedCall } from '../feedback/recent';
import { apiUrl, transport } from './transport';

export type FieldErrors = Record<string, string[]>;

export interface ApiSuccess<T> {
  ok: true;
  status: number;
  data: T;
}

// status 0 means the request never got an answer (network down, server not running). extensions: the problem's own
// members beyond the standard ones (e.g. the proof of Account.PasswordChangeRequired), only when there are any.
export interface ApiFailure {
  ok: false;
  status: number;
  code: string | null;
  errors: FieldErrors;
  extensions?: Record<string, unknown>;
}

export type ApiResult<T> = ApiSuccess<T> | ApiFailure;

type Method = 'GET' | 'POST' | 'PUT' | 'DELETE';

// Any signed-in call may answer 403 Account.TermsRequired (api-for-ui.md §6.4); the session shows the terms gate then.
let termsRequiredListener: (() => void) | null = null;

export function onTermsRequired(listener: (() => void) | null): void {
  termsRequiredListener = listener;
}

// More listeners next to the session's (the app's connection shows its own terms screen); returns the function that removes it.
const extraTermsListeners = new Set<() => void>();

export function addTermsRequiredListener(listener: () => void): () => void {
  extraTermsListeners.add(listener);
  return () => extraTermsListeners.delete(listener);
}

function notifyTermsRequired(): void {
  termsRequiredListener?.();
  for (const listener of extraTermsListeners) listener();
}

// ADMIN2FA1: a sensitive admin function answers 403 Admin.TwoFactorStepUpRequired (this session has not shown an authenticator code) or
// Admin.TwoFactorRequired (two-factor is not set up). The app registers one handler that opens its dialog; it answers true when a code was verified,
// and then the call is repeated once. Without a handler (the phone app) the answer is returned as it is.
export type StepUpKind = 'verify' | 'setup';
let stepUpHandler: ((kind: StepUpKind) => Promise<boolean>) | null = null;

export function onStepUp(handler: ((kind: StepUpKind) => Promise<boolean>) | null): void {
  stepUpHandler = handler;
}

// Paths only, never a full address: every call goes to the same origin, and nothing secret ever goes into a URL.
export async function request<T>(method: Method, path: string, body?: unknown, repeated = false): Promise<ApiResult<T>> {
  if (!path.startsWith('/api/')) {
    throw new Error(`API paths start with /api/: ${path}`);
  }

  const headers: Record<string, string> = { Accept: 'application/json, application/problem+json', ...transport().headers() };
  const bearer = transport().bearer;
  // The app: no cookie, no redirect followed (a redirect would carry the token to another host), nothing kept in the web view's cache.
  const init: RequestInit = { method, credentials: bearer ? 'omit' : 'same-origin', headers, ...(bearer ? { redirect: 'error', cache: 'no-store' } : {}) };
  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
    init.body = JSON.stringify(body);
  }

  let response: Response;
  try {
    response = await fetch(apiUrl(path), init);
  } catch {
    recordFailedCall(method, path, 0);
    return { ok: false, status: 0, code: null, errors: {} };
  }

  const json = await readJson(response);
  if (response.ok) {
    return { ok: true, status: response.status, data: json as T };
  }

  recordFailedCall(method, path, response.status);
  const failure: ApiFailure = { ok: false, status: response.status, code: codeOf(json), errors: errorsOf(json) };
  const extensions = extensionsOf(json);
  if (extensions) {
    failure.extensions = extensions;
  }

  if (failure.status === 403 && failure.code === 'Account.TermsRequired') {
    notifyTermsRequired();
  }

  if (failure.status === 401) {
    transport().onUnauthorized?.(failure.code);
  }

  const stepUp = failure.status === 403 && !repeated && !path.startsWith('/api/account/two-factor') && stepUpHandler !== null
    ? failure.code === 'Admin.TwoFactorStepUpRequired' ? 'verify' : failure.code === 'Admin.TwoFactorRequired' ? 'setup' : null
    : null;
  if (stepUp !== null && (await stepUpHandler!(stepUp))) {
    return request<T>(method, path, body, true);
  }

  return failure;
}

// One file as multipart/form-data (api-for-ui.md §7.9), through XMLHttpRequest because fetch reports no upload
// progress. onProgress gets 0–1. Same rules as request(): a path only, same origin, the same failure shape.
export function upload<T>(path: string, file: File, onProgress: (fraction: number) => void): Promise<ApiResult<T>> {
  if (!path.startsWith('/api/')) {
    throw new Error(`API paths start with /api/: ${path}`);
  }

  return new Promise((resolve) => {
    const xhr = new XMLHttpRequest();
    xhr.open('POST', path);
    xhr.setRequestHeader('Accept', 'application/json, application/problem+json');
    xhr.upload.onprogress = (event) => {
      if (event.lengthComputable && event.total > 0) {
        onProgress(event.loaded / event.total);
      }
    };
    xhr.onerror = () => {
      recordFailedCall('POST', path, 0);
      resolve({ ok: false, status: 0, code: null, errors: {} });
    };
    xhr.onload = () => {
      let json: unknown;
      try {
        json = xhr.responseText ? JSON.parse(xhr.responseText) : undefined;
      } catch {
        json = undefined;
      }

      if (xhr.status >= 200 && xhr.status < 300) {
        resolve({ ok: true, status: xhr.status, data: json as T });
        return;
      }

      recordFailedCall('POST', path, xhr.status);
      const failure: ApiFailure = { ok: false, status: xhr.status, code: codeOf(json), errors: errorsOf(json) };
      const extensions = extensionsOf(json);
      if (extensions) {
        failure.extensions = extensions;
      }

      if (failure.status === 403 && failure.code === 'Account.TermsRequired') {
        notifyTermsRequired();
      }

      resolve(failure);
    };
    const form = new FormData();
    form.append('file', file, file.name);
    xhr.send(form);
  });
}

const standardMembers = new Set(['type', 'title', 'status', 'detail', 'instance', 'traceId', 'code', 'errors']);

function extensionsOf(json: unknown): Record<string, unknown> | undefined {
  if (!isObject(json)) {
    return undefined;
  }

  const entries = Object.entries(json).filter(([key]) => !standardMembers.has(key));
  return entries.length > 0 ? Object.fromEntries(entries) : undefined;
}

async function readJson(response: Response): Promise<unknown> {
  const type = response.headers.get('Content-Type') ?? '';
  if (response.status === 204 || !type.includes('json')) {
    return undefined;
  }

  try {
    return await response.json();
  } catch {
    return undefined;
  }
}

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function codeOf(json: unknown): string | null {
  return isObject(json) && typeof json.code === 'string' && json.code.length > 0 ? json.code : null;
}

// ProblemDetails "errors": field name → messages. Only the field names are used; the texts are the server's English.
function errorsOf(json: unknown): FieldErrors {
  if (!isObject(json) || !isObject(json.errors)) {
    return {};
  }

  const errors: FieldErrors = {};
  for (const [field, messages] of Object.entries(json.errors)) {
    errors[field] = Array.isArray(messages) ? messages.filter((m): m is string => typeof m === 'string') : [];
  }

  return errors;
}
