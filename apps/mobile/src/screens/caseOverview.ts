import type { Router } from 'vue-router';

// MOB7 fix round: where the case overview is in the browser history, kept IN the history entries of the open file and of full screen (history.state), not in the
// memory of the case screen. The screen is mounted again after the app lock or a curtain, and a reload of the web view starts it from nothing; the entries survive both.
// "‹ Case" can then still go back to the overview's own entry and leave no file or full-screen entry behind. An entry cannot point at a wrong place: entries before
// the current one only change when the current one is cut off, and vue-router keeps a replace's state (paging replaces the address) on the same entry.
export interface OverviewMark {
  caseId: string;
  position: number;
}

const key = 'caseOverview';

export function readMark(state: unknown): OverviewMark | null {
  const found = (state as Record<string, unknown> | null | undefined)?.[key] as Partial<OverviewMark> | undefined;
  return found && typeof found.caseId === 'string' && Number.isFinite(found.position) ? { caseId: found.caseId, position: Number(found.position) } : null;
}

export const entryPosition = (router: Router): number => Number((router.options.history.state as { position?: number }).position);

// The mark of the entry the person is on.
export const currentMark = (router: Router): OverviewMark | null => readMark(router.options.history.state);

// The entry that was pushed from the overview (a tile opened the file) gets the overview's position written into its own history state.
export function stampEntry(router: Router, overview: OverviewMark | null): void {
  const here = entryPosition(router);
  if (!overview || !Number.isFinite(here) || here !== overview.position + 1 || readMark(router.options.history.state)?.caseId === overview.caseId) return;
  router.options.history.replace(router.options.history.location, { [key]: { caseId: overview.caseId, position: overview.position } });
}

// The state to push with an entry that follows the current one (full screen), so the mark travels on to it.
export function markState(router: Router): Record<string, { caseId: string; position: number }> | undefined {
  const mark = currentMark(router);
  return mark ? { [key]: { caseId: mark.caseId, position: mark.position } } : undefined;
}

// How far back the overview is for this case, or null when this entry knows of none (opened by a link: the caller replaces instead).
export function stepsToOverview(router: Router, caseId: string): number | null {
  const mark = currentMark(router);
  const here = entryPosition(router);
  return mark && mark.caseId === caseId && Number.isFinite(here) && mark.position < here ? mark.position - here : null;
}
