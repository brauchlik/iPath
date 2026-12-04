import { describe, expect, it } from 'vitest';
import { ariaSortOf, caseSorts, listApiQuery, listStateFromQuery, emptyListState, sortAfterHeaderClick, type CaseSort } from '../../src/content/caseList';
import { rowColumns } from '../../src/content/caseListColumns';

describe('the columns of a case list row (mockup 24)', () => {
  it('rowColumns_AllImportedList_LeavesOutTheAccessionBodySiteAndTypeColumns', () => {
    expect(rowColumns({ hasAccessionNo: false, hasBodySite: false, hasCaseType: false })).toEqual({ accession: false, bodySite: false, type: false, detail: false });
  });

  it('rowColumns_AllNewList_ShowsEveryColumn', () => {
    expect(rowColumns({ hasAccessionNo: true, hasBodySite: true, hasCaseType: true })).toEqual({ accession: true, bodySite: true, type: true, detail: true });
  });

  it.each([
    [{ hasAccessionNo: true, hasBodySite: false, hasCaseType: false }, { accession: true, bodySite: false, type: false, detail: true }],
    [{ hasAccessionNo: false, hasBodySite: true, hasCaseType: false }, { accession: false, bodySite: true, type: false, detail: true }],
    [{ hasAccessionNo: false, hasBodySite: false, hasCaseType: true }, { accession: false, bodySite: false, type: true, detail: false }],
  ])('rowColumns_MixedList_%j_KeepsOnlyTheColumnsSomeCaseHas', (flags, expected) => {
    expect(rowColumns(flags)).toEqual(expected);
  });

  it('rowColumns_NoAnswerYetOrAnOldServer_HasNoOptionalColumn', () => {
    expect(rowColumns(null)).toEqual({ accession: false, bodySite: false, type: false, detail: false });
    expect(rowColumns({})).toEqual({ accession: false, bodySite: false, type: false, detail: false });
  });
});

describe('the sort of the column headers', () => {
  it.each<[CaseSort, 'sender' | 'type' | 'accession' | 'bodysite', CaseSort]>([
    ['newest', 'sender', 'sender'],
    ['sender', 'sender', 'sender-desc'],
    ['sender-desc', 'sender', 'sender'],
    ['title', 'type', 'type'],
    ['accession', 'bodysite', 'bodysite'],
    ['bodysite-desc', 'accession', 'accession'],
  ])('sortAfterHeaderClick_%s_Column_%s_Gives_%s', (current, column, expected) => {
    expect(sortAfterHeaderClick(current, column)).toBe(expected);
  });

  it.each<[CaseSort, CaseSort]>([
    ['newest', 'oldest'],
    ['oldest', 'newest'],
    ['sender', 'newest'],
    ['activity', 'newest'],
  ])('sortAfterHeaderClick_%s_DateColumn_TogglesNewestAndOldest_Gives_%s', (current, expected) => {
    expect(sortAfterHeaderClick(current, 'date')).toBe(expected);
  });

  it('ariaSortOf_OnlyTheSortedColumnIsSorted', () => {
    expect(ariaSortOf('sender', 'sender')).toBe('ascending');
    expect(ariaSortOf('sender-desc', 'sender')).toBe('descending');
    expect(ariaSortOf('sender', 'type')).toBe('none');
    expect(ariaSortOf('newest', 'date')).toBe('descending');
    expect(ariaSortOf('oldest', 'date')).toBe('ascending');
    expect(ariaSortOf('title', 'date')).toBe('none');
  });

  it('listState_NewSorts_RoundTripAndGarbageFallsBack', () => {
    for (const sort of caseSorts) expect(listStateFromQuery({ sort }).sort).toBe(sort);
    expect(listStateFromQuery({ sort: 'sender-up' }).sort).toBe('newest');
  });

  it('listApiQuery_SortAndLanguage_AreSent', () => {
    expect(listApiQuery({ ...emptyListState, sort: 'bodysite-desc' }, 25, null, 'group', 'de').toString()).toBe('sort=bodysite-desc&pageSize=25&page=1&lang=de');
  });
});
