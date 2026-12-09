import type { GroupSummary } from '../api/types';

// UIMOB3 (R43): My groups shows, per group, a symbol without a number for "new cases" and another for "new comments" (each only when there is something new).
// The counts are the server's; a list that has no counts (a phone's older offline copy) shows no symbol.
export function groupNewSymbols(group: Pick<GroupSummary, 'newCasesCount' | 'newCommentsCount'>): { cases: boolean; comments: boolean } {
  return { cases: (group.newCasesCount ?? 0) > 0, comments: (group.newCommentsCount ?? 0) > 0 };
}
