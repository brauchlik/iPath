import type { GridRequest } from '../api/admin';
import type { ChipCounts } from './AdminGrid.vue';

// The chip counts follow the search and the extra filter only, so paging, sorting and a chip click do not ask again; a forced
// refresh (after an edit) does. The latest request wins, and a failed load is asked again on the next refresh.
export function chipCountsRefresher(
  load: (request: GridRequest) => Promise<ChipCounts | null>,
  apply: (counts: ChipCounts) => void,
) {
  let loadedFor = '';
  let latest = 0;
  return async (request: GridRequest, force: boolean) => {
    const key = JSON.stringify([request.search, request.extra]);
    if (!force && key === loadedFor) return;
    loadedFor = key;
    const mine = ++latest;
    const result = await load({ ...request });
    if (mine !== latest) return;
    if (result === null) loadedFor = '';
    apply(result ?? {});
  };
}
