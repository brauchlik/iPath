import { cleanMessage, cleanPath, maxRecent, type RecordedCall, type RecordedError } from './context';

// The last failed API calls (method, path, status; never a body or a query string) and client errors (message only), kept in memory
// for the feedback dialog; nothing is sent anywhere until the user sends feedback.
const calls: RecordedCall[] = [];
const errors: RecordedError[] = [];

const push = <T>(list: T[], item: T) => {
  list.push(item);
  if (list.length > maxRecent) list.shift();
};

export function recordFailedCall(method: string, path: string, status: number): void {
  push(calls, { method, path: cleanPath(path), status, time: new Date().toISOString() });
}

export function recordClientError(message: string): void {
  const cleaned = cleanMessage(message);
  if (cleaned) push(errors, { message: cleaned, time: new Date().toISOString() });
}

export const recentFailedCalls = (): readonly RecordedCall[] => [...calls];

export const recentErrors = (): readonly RecordedError[] => [...errors];

export function clearRecent(): void {
  calls.length = 0;
  errors.length = 0;
}

export function installClientErrorListeners(target: Pick<Window, 'addEventListener'>): void {
  target.addEventListener('error', (event) => recordClientError(event.message));
  target.addEventListener('unhandledrejection', (event) => recordClientError(event.reason instanceof Error ? event.reason.message : 'Unhandled promise rejection'));
}
