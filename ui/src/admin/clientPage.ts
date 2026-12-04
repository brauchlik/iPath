import type { GridRequest } from '../api/admin';

// For the small lists that arrive whole (communities, questionnaires): the same search, sort and paging as the server gives the
// big ones, so AdminGrid has one way to be fed.
export function clientPage<Row>(
  all: Row[],
  request: GridRequest,
  searchText: (row: Row) => string,
  sorts: Record<string, (row: Row) => string | number>,
): { ok: true; items: Row[]; total: number } {
  const needle = request.search.trim().toLowerCase();
  const found = needle ? all.filter((row) => searchText(row).toLowerCase().includes(needle)) : [...all];
  const key = sorts[request.sort] ?? Object.values(sorts)[0];
  if (key) {
    found.sort((a, b) => {
      const x = key(a);
      const y = key(b);
      const order = typeof x === 'number' && typeof y === 'number' ? x - y : String(x).localeCompare(String(y), undefined, { sensitivity: 'base' });
      return request.desc ? -order : order;
    });
  }

  const start = (request.page - 1) * request.pageSize;
  return { ok: true, items: found.slice(start, start + request.pageSize), total: found.length };
}
