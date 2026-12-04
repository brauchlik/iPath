// MOBILE-UI3: the admin grids scroll on instead of paging on a phone. The admin API pages by page number, so the grid asks for page 1, 2, 3 ...
// as the end of the list comes into view and appends each answer. The small rules of that live here (no DOM), so they can be tested alone.

// The rows already shown, then the ones of a later answer that are not shown yet (a row that moved to the next page because the list changed
// meanwhile, or an answer that arrives twice, must not appear twice). Returns the same array when nothing is new.
export function appendUnique<Row extends { id: string }>(have: Row[], more: Row[]): Row[] {
  const seen = new Set(have.map((row) => row.id));
  const added: Row[] = [];
  for (const row of more) {
    if (!seen.has(row.id)) {
      seen.add(row.id);
      added.push(row);
    }
  }

  return added.length > 0 ? [...have, ...added] : have;
}

// Whether another page is worth asking for: fewer rows are shown than the server counts.
export const hasMoreRows = (shown: number, total: number): boolean => shown < total;

// Every load (the first page, a later page, a reload after a new sort, search or chip) takes a number when it starts; an answer counts only while
// no later load has started, so a slow answer of the old list can never be appended to the new one.
export function createLoadSequence() {
  let latest = 0;
  return {
    start: (): number => ++latest,
    isCurrent: (mine: number): boolean => mine === latest,
    cancelAll: (): void => {
      latest++;
    },
  };
}
