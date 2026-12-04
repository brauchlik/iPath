export const casePageSize = 25;

// ?page= from the address: a positive whole number, anything else is page 1.
export function pageFromQuery(value: unknown): number {
  const raw = Array.isArray(value) ? value[0] : value;
  if (typeof raw !== 'string' || !/^\d{1,6}$/.test(raw)) {
    return 1;
  }

  return Math.max(1, Number(raw));
}

export interface PageRange {
  from: number;
  to: number;
  pages: number;
}

export function pageRange(page: number, pageSize: number, total: number): PageRange {
  const pages = Math.max(1, Math.ceil(total / pageSize));
  if (total === 0) {
    return { from: 0, to: 0, pages };
  }

  const from = Math.min((page - 1) * pageSize + 1, total);
  return { from, to: Math.min(page * pageSize, total), pages };
}
