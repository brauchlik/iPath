import type { CaseState } from '../api/types';

// Written out, so the key check sees every key.
export const stateKeys: Readonly<Record<CaseState, string>> = {
  Draft: 'shell.state.Draft',
  Published: 'shell.state.Published',
  Unpublished: 'shell.state.Unpublished',
  Removed: 'shell.state.Removed',
};
