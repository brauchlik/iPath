import { pageFromQuery } from './paging';

// The text columns sort ascending, or descending as `<column>-desc` (cases without a value come last either way, on the server).
export type CaseColumn = 'sender' | 'type' | 'accession' | 'bodysite';
export type CaseSort = 'newest' | 'oldest' | 'activity' | 'title' | CaseColumn | `${CaseColumn}-desc`;

export const caseColumns: readonly CaseColumn[] = ['sender', 'type', 'accession', 'bodysite'];
export const caseSorts: readonly CaseSort[] = ['newest', 'oldest', 'activity', 'title', ...caseColumns, ...caseColumns.map((c) => `${c}-desc` as const)];

export type HeaderColumn = CaseColumn | 'date';

// What a click on a column header sorts by: a sorted column flips its direction, any other starts ascending; the date column toggles
// newest and oldest (from any other sort it starts with the newest, the default).
export function sortAfterHeaderClick(current: CaseSort, column: HeaderColumn): CaseSort {
  if (column === 'date') return current === 'newest' ? 'oldest' : 'newest';
  return current === column ? `${column}-desc` : column;
}

// aria-sort of a header: the date is descending while newest is first.
export function ariaSortOf(current: CaseSort, column: HeaderColumn): 'ascending' | 'descending' | 'none' {
  if (column === 'date') return current === 'newest' ? 'descending' : current === 'oldest' ? 'ascending' : 'none';
  return current === column ? 'ascending' : current === `${column}-desc` ? 'descending' : 'none';
}
export const searchMinLength = 2;
export const searchMaxLength = 100;

// The four lists that use the one CaseList component. `group` is the cases of one group; the others run over all of the
// caller's groups and each has a fixed base filter: My cases (own cases), New cases (never opened), New comments (new comments).
export type ListKind = 'group' | 'mine' | 'newCases' | 'newComments';
export type ChipKey = 'mine' | 'unread' | 'drafts';

// Which quick-filter chips a list offers: none that its base filter already says (no "my cases" chip inside My cases, no
// Unread in New cases), and Drafts everywhere.
export const chipsFor: Record<ListKind, readonly ChipKey[]> = {
  group: ['mine', 'unread', 'drafts'],
  mine: ['unread', 'drafts'],
  newCases: ['drafts'],
  newComments: ['mine', 'drafts'],
};

// The whole state of the case list lives in the address (?q=&mine=1&unread=1&drafts=1&sort=&page=), so Back, links and the
// case page's Up restore it. Defaults are left out of the address.
export interface ListState {
  search: string;
  mine: boolean;
  unread: boolean;
  drafts: boolean;
  sort: CaseSort;
  page: number;
}

export const emptyListState: ListState = { search: '', mine: false, unread: false, drafts: false, sort: 'newest', page: 1 };

// UIMOB1: what filters the list right now: the search (when it is long enough to count) and each offered chip that is on. The phone shows the number of chips on the filter icon and one
// removable chip per active filter, so the list is never filtered without the user seeing it.
export type ActiveFilter = 'search' | ChipKey;
export function activeFilters(state: Pick<ListState, 'search' | 'mine' | 'unread' | 'drafts'>, offered: readonly ChipKey[]): ActiveFilter[] {
  const active: ActiveFilter[] = [];
  if (state.search.trim().length >= searchMinLength) active.push('search');
  for (const chip of offered) if (state[chip]) active.push(chip);
  return active;
}

// The chips among the active filters (the badge of the filter icon; the search has its own icon).
export const activeChipCount = (active: readonly ActiveFilter[]): number => active.filter((f) => f !== 'search').length;

const first = (value: unknown): string | null => {
  const raw = Array.isArray(value) ? value[0] : value;
  return typeof raw === 'string' ? raw : null;
};

// A chip the list does not offer is dropped from a hand-made address; Drafts excludes the other chips (a draft is always
// the caller's own and never unread).
export function listStateFromQuery(query: Record<string, unknown>, kind: ListKind = 'group'): ListState {
  const sort = first(query.sort);
  const offered = chipsFor[kind];
  const drafts = offered.includes('drafts') && first(query.drafts) === '1';
  return {
    search: (first(query.q) ?? '').slice(0, searchMaxLength),
    mine: !drafts && offered.includes('mine') && first(query.mine) === '1',
    unread: !drafts && offered.includes('unread') && first(query.unread) === '1',
    drafts,
    sort: caseSorts.find((s) => s === sort) ?? 'newest',
    page: pageFromQuery(query.page),
  };
}

export function listStateToQuery(state: ListState): Record<string, string> {
  const query: Record<string, string> = {};
  if (state.search.trim()) query.q = state.search.trim();
  if (state.mine) query.mine = '1';
  if (state.unread) query.unread = '1';
  if (state.drafts) query.drafts = '1';
  if (state.sort !== 'newest') query.sort = state.sort;
  if (state.page > 1) query.page = String(state.page);
  return query;
}

// What the server is asked: a search shorter than the minimum is not sent. `after` (endless scroll) replaces the page.
// Drafts asks for the caller's own drafts alone (the server ignores the other filters then; they are not sent). Otherwise
// the list's base filter and the chips it offers. `lang`: the language of the body-site names in the answer.
export function listApiQuery(state: ListState, pageSize: number, after: string | null = null, kind: ListKind = 'group', lang: string | null = null): URLSearchParams {
  const params = new URLSearchParams();
  const search = state.search.trim();
  if (search.length >= searchMinLength) params.set('search', search);
  const offered = chipsFor[kind];
  if (offered.includes('drafts') && state.drafts) {
    params.set('drafts', 'true');
  } else {
    if (kind === 'mine' || (offered.includes('mine') && state.mine)) params.set('mine', 'true');
    if (kind === 'newCases') params.set('new', 'true');
    if (kind === 'newComments') params.set('newComments', 'true');
    if (offered.includes('unread') && state.unread) params.set('unread', 'true');
  }

  params.set('sort', state.sort);
  params.set('pageSize', String(pageSize));
  if (after) params.set('after', after);
  else params.set('page', String(state.page));
  if (lang) params.set('lang', lang);
  return params;
}

// The case page's Up returns to the list as the user left it: the last state seen for the group, else the page that holds the case.
const remembered = new Map<string, ListState>();

// The app's wipe: search texts and filters of the old account.
export function forgetListStates(): void {
  remembered.clear();
}

export function rememberListState(groupId: string, state: ListState): void {
  remembered.set(groupId, state);
}

export function rememberedListQuery(groupId: string): Record<string, string> | null {
  const state = remembered.get(groupId);
  return state ? listStateToQuery(state) : null;
}
