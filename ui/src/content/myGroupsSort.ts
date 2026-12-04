import type { GroupSummary } from '../api/types';

// "My groups" sorts by the main columns; the state lives in the address (?sort=&desc=1) like the other lists, and the default (name, A to Z) is left out.
export type GroupSort = 'name' | 'community' | 'role' | 'cases';
export const groupSorts: readonly GroupSort[] = ['name', 'community', 'role', 'cases'];
export interface GroupSortState {
  sort: GroupSort;
  desc: boolean;
}

export const defaultGroupSort: GroupSortState = { sort: 'name', desc: false };

export function groupSortFromQuery(sort: unknown, desc: unknown): GroupSortState {
  const column = groupSorts.find((s) => s === sort);
  return column ? { sort: column, desc: desc === '1' } : defaultGroupSort;
}

export function groupSortToQuery(state: GroupSortState): Record<string, string | undefined> {
  const isDefault = state.sort === defaultGroupSort.sort && !state.desc;
  return { sort: isDefault ? undefined : state.sort, desc: isDefault || !state.desc ? undefined : '1' };
}

// A click on a header: the sorted column flips its direction, another one starts ascending.
export const sortAfterClick = (current: GroupSortState, column: GroupSort): GroupSortState =>
  current.sort === column ? { sort: column, desc: !current.desc } : { sort: column, desc: false };

const roleRank = (g: GroupSummary) => (g.access.isModerator ? 2 : g.access.canManage ? 1 : 0);

// Names compare without case and by the language's own order (ä with a, numbers by value); a tie falls back to the name, then the id.
export function sortGroups(groups: readonly GroupSummary[], state: GroupSortState, locale: string): GroupSummary[] {
  const collator = new Intl.Collator(locale, { sensitivity: 'base', numeric: true });
  const byName = (a: GroupSummary, b: GroupSummary) => collator.compare(a.name, b.name);
  const main = (a: GroupSummary, b: GroupSummary) => {
    if (state.sort === 'community') return collator.compare(a.communityName, b.communityName);
    if (state.sort === 'role') return roleRank(a) - roleRank(b);
    if (state.sort === 'cases') return a.totalCount - b.totalCount;
    return byName(a, b);
  };

  const direction = state.desc ? -1 : 1;
  return [...groups].sort((a, b) => direction * main(a, b) || byName(a, b) || a.id.localeCompare(b.id));
}
