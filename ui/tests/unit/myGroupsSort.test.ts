import { describe, expect, it } from 'vitest';
import type { GroupSummary } from '../../src/api/types';
import { defaultGroupSort, groupSortFromQuery, groupSortToQuery, sortAfterClick, sortGroups } from '../../src/content/myGroupsSort';

const group = (id: string, name: string, patch: Partial<GroupSummary> = {}) =>
  ({ id, name, communityId: 'k', communityName: 'Kappa', access: { isModerator: false, canManage: false }, unreadCount: 0, totalCount: 1, ...patch }) as unknown as GroupSummary;
const names = (list: GroupSummary[]) => list.map((g) => g.name);

describe('sorting My groups', () => {
  it('sortGroups_Default_IsNameAToZWithoutCaseAndByLocale', () => {
    const list = [group('1', 'zebra'), group('2', 'Ärzte'), group('3', 'alpha'), group('4', 'Group 10'), group('5', 'Group 9')];

    expect(names(sortGroups(list, defaultGroupSort, 'de'))).toEqual(['alpha', 'Ärzte', 'Group 9', 'Group 10', 'zebra']);
  });

  it('sortGroups_ByCasesDescending_TiesFallBackToTheName', () => {
    const list = [group('1', 'b', { totalCount: 5 }), group('2', 'a', { totalCount: 5 }), group('3', 'c', { totalCount: 9 })];

    expect(names(sortGroups(list, { sort: 'cases', desc: true }, 'en'))).toEqual(['c', 'a', 'b']);
  });

  it('address_RoundTripsAndLeavesTheDefaultOut', () => {
    expect(groupSortToQuery(defaultGroupSort)).toEqual({ sort: undefined, desc: undefined });
    expect(groupSortFromQuery('role', '1')).toEqual({ sort: 'role', desc: true });
    expect(groupSortFromQuery('nonsense', '1')).toEqual(defaultGroupSort);
    expect(sortAfterClick(defaultGroupSort, 'name')).toEqual({ sort: 'name', desc: true });
    expect(sortAfterClick(defaultGroupSort, 'cases')).toEqual({ sort: 'cases', desc: false });
  });
});
