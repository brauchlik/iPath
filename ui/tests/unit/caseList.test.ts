import { describe, expect, it } from 'vitest';
import { backDestination, levelNav, type LevelInput } from '../../src/content/caseLevel';
import { chipsFor, emptyListState, listApiQuery, listStateFromQuery, listStateToQuery, rememberListState, rememberedListQuery, type ListKind, type ListState } from '../../src/content/caseList';
import { formatShortDate } from '../../src/i18n/formatDate';

describe('the list state in the address', () => {
  it('listState_DefaultsLeftOut_AddressIsEmpty', () => {
    expect(listStateToQuery(emptyListState)).toEqual({});
    expect(listStateFromQuery({})).toEqual(emptyListState);
  });

  it.each<ListState>([
    { search: 'femur', mine: false, unread: false, drafts: false, sort: 'newest', page: 1 },
    { search: '', mine: true, unread: true, drafts: false, sort: 'title', page: 3 },
    { search: 'rib', mine: true, unread: false, drafts: false, sort: 'activity', page: 2 },
    { search: 'x y', mine: false, unread: true, drafts: false, sort: 'oldest', page: 12 },
    { search: '', mine: false, unread: false, drafts: true, sort: 'newest', page: 2 },
  ])('listState_RoundTrip_%j', (state) => {
    expect(listStateFromQuery(listStateToQuery(state))).toEqual(state);
  });

  it('listStateFromQuery_Garbage_FallsBackToTheDefaults', () => {
    const parsed = listStateFromQuery({ sort: 'sideways', page: '-4', mine: 'yes', unread: ['1', '0'], q: ['a', 'b'] });
    expect(parsed).toEqual({ search: 'a', mine: false, unread: true, drafts: false, sort: 'newest', page: 1 });
  });

  it('listApiQuery_ShortSearch_IsNotSent', () => {
    expect(listApiQuery({ ...emptyListState, search: 'a' }, 25).has('search')).toBe(false);
    expect(listApiQuery({ ...emptyListState, search: ' ab ' }, 25).get('search')).toBe('ab');
  });

  it('listApiQuery_AfterCursor_ReplacesThePage', () => {
    const next = listApiQuery({ ...emptyListState, page: 4, mine: true }, 25, 'cursor');
    expect(next.get('after')).toBe('cursor');
    expect(next.has('page')).toBe(false);
    expect(next.get('mine')).toBe('true');
    expect(listApiQuery({ ...emptyListState, page: 4 }, 25).get('page')).toBe('4');
  });

  it('listApiQuery_GroupList_SendsOnlyTheChipsThatAreOn', () => {
    expect(listApiQuery({ ...emptyListState, mine: true, unread: true }, 25).toString()).toBe('mine=true&unread=true&sort=newest&pageSize=25&page=1');
    expect(listApiQuery(emptyListState, 25).toString()).toBe('sort=newest&pageSize=25&page=1');
  });

  it('rememberedListQuery_AfterTheListWasSeen_GivesTheStateBack', () => {
    expect(rememberedListQuery('g-none')).toBeNull();
    rememberListState('g-1', { ...emptyListState, search: 'femur', page: 2 });
    expect(rememberedListQuery('g-1')).toEqual({ q: 'femur', page: '2' });
  });
});

describe('Up from the case page returns to the list as it was', () => {
  const base: LevelInput = {
    caseId: 'case-1', groupId: 'group-1', folderId: null, parentFolderId: null, listQuery: null, imageId: null,
    caseNeighbours: { previousId: null, nextId: null, listPage: 3 }, imageNeighbours: null,
  };

  it('levelNav_WithARememberedList_UpKeepsItsQueryAndHighlightsTheCase', () => {
    expect(levelNav({ ...base, listQuery: { q: 'femur', sort: 'title' } }).up).toEqual({ path: '/groups/group-1', query: { q: 'femur', sort: 'title', case: 'case-1' } });
  });

  it('levelNav_NothingRemembered_UpGoesToThePageThatHoldsTheCase', () => {
    expect(levelNav(base).up).toEqual({ path: '/groups/group-1', query: { page: '3', case: 'case-1' } });
  });
});

describe('the back button', () => {
  it.each([
    ['image', null, 'case'],
    ['folder', null, 'images'],
    ['folder', 'Stains', { folder: 'Stains' }],
    ['case', null, 'list'],
  ] as const)('backDestination_%s_%s_Is%j', (level, parent, expected) => {
    expect(backDestination(level, parent)).toEqual(expected);
  });
});

describe('formatShortDate', () => {
  it.each([
    ['de', '1.11.2026'],
    ['en', '01/11/2026'],
    ['fr', '01/11/2026'],
  ] as const)('formatShortDate_%s_IsTheLanguagesShortDate', (locale, expected) => {
    expect(formatShortDate('2026-11-01T10:00:00Z', locale)).toBe(expected);
  });
});

// CL1: the chips each list offers, and what each list asks the server (one component, four lists).
describe('the quick-filter chips per list', () => {
  it.each<[ListKind, string[]]>([
    ['group', ['mine', 'unread', 'drafts']],
    ['mine', ['unread', 'drafts']],
    ['newCases', ['drafts']],
    ['newComments', ['mine', 'drafts']],
  ])('chipsFor_%s_Offers%j', (kind, expected) => {
    expect(chipsFor[kind]).toEqual(expected);
  });

  it.each<ListKind>(['group', 'mine', 'newCases', 'newComments'])('chipsFor_%s_AlwaysOffersDrafts', (kind) => {
    expect(chipsFor[kind]).toContain('drafts');
  });

  it('chipsFor_MyCases_HasNoMineChip', () => {
    expect(chipsFor.mine).not.toContain('mine');
  });

  it.each<[ListKind, string]>([
    ['group', 'sort=newest&pageSize=25&page=1'],
    ['mine', 'mine=true&sort=newest&pageSize=25&page=1'],
    ['newCases', 'new=true&sort=newest&pageSize=25&page=1'],
    ['newComments', 'newComments=true&sort=newest&pageSize=25&page=1'],
  ])('listApiQuery_%s_AsksItsBaseFilter', (kind, expected) => {
    expect(listApiQuery(emptyListState, 25, null, kind).toString()).toBe(expected);
  });

  it.each<ListKind>(['group', 'mine', 'newCases', 'newComments'])('listApiQuery_%s_DraftsAsksOnlyForDrafts', (kind) => {
    const query = listApiQuery({ ...emptyListState, drafts: true, mine: true, unread: true, search: 'rib' }, 25, null, kind);
    expect(query.get('drafts')).toBe('true');
    for (const other of ['mine', 'unread', 'new', 'newComments']) expect(query.has(other)).toBe(false);
    expect(query.get('search')).toBe('rib');
  });

  it.each<ListKind>(['newCases', 'newComments'])('listApiQuery_%s_NeverSendsAChipItDoesNotOffer', (kind) => {
    const query = listApiQuery({ ...emptyListState, unread: true, mine: kind === 'newCases' }, 25, null, kind);
    expect(query.has('unread')).toBe(false);
    if (kind === 'newCases') expect(query.has('mine')).toBe(false);
  });

  it('listApiQuery_NewComments_MineChipNarrowsToTheOwnCases', () => {
    const query = listApiQuery({ ...emptyListState, mine: true }, 25, null, 'newComments');
    expect([query.get('mine'), query.get('newComments')]).toEqual(['true', 'true']);
  });

  it('listStateFromQuery_AChipTheListDoesNotOffer_IsDroppedFromTheAddress', () => {
    const address = { mine: '1', unread: '1' };
    expect(listStateFromQuery(address, 'mine')).toMatchObject({ mine: false, unread: true });
    expect(listStateFromQuery(address, 'newCases')).toMatchObject({ mine: false, unread: false });
    expect(listStateFromQuery(address, 'newComments')).toMatchObject({ mine: true, unread: false });
  });

  it('listStateFromQuery_Drafts_ExcludesTheOtherChips', () => {
    expect(listStateFromQuery({ drafts: '1', mine: '1', unread: '1' })).toMatchObject({ drafts: true, mine: false, unread: false });
  });

  it('listStateToQuery_Drafts_IsInTheAddressOnlyWhenOn', () => {
    expect(listStateToQuery({ ...emptyListState, drafts: true })).toEqual({ drafts: '1' });
    expect(listStateToQuery(emptyListState)).toEqual({});
  });
});
