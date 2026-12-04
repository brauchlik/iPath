import type { ApiFailure } from '../api/http';
import { errorMessageKey } from '../account/errorMessages';

export type LoadOutcome = { kind: 'notFound' } | { kind: 'signedOut' } | { kind: 'error'; messageKey: string };

// What a content page shows for a refused read: anything the caller may not see is a 404 (api-for-ui.md §7.1), shown
// as the ordinary "page not found"; a lost session goes back to sign-in; the rest is a message in our words.
export function loadOutcome(failure: Pick<ApiFailure, 'status' | 'code'>): LoadOutcome {
  if (failure.status === 404) {
    return { kind: 'notFound' };
  }

  if (failure.status === 401) {
    return { kind: 'signedOut' };
  }

  return { kind: 'error', messageKey: errorMessageKey(failure) };
}
