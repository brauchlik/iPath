import { describe, expect, it } from 'vitest';
import type { GroupSummary } from '@ui/api/types';
import { groupListChanged } from '../../src/offline/groupList';

const group = (id: string, extra: Partial<GroupSummary> = {}): GroupSummary => ({
  id, name: `Group ${id}`, communityId: 'c1', communityName: 'Community', communitySlug: 'community', membershipMode: 'Inherit',
  access: { isMember: true, isModerator: false, canManage: false, canConfigure: false, canStartCase: true },
  unreadCount: 0, totalCount: 3, ...extra,
});

describe('groupListChanged', () => {
  it('sameGroupsOnlyOtherCounts_isNotChanged', () => {
    expect(groupListChanged([group('a'), group('b')], [group('a', { unreadCount: 4, totalCount: 9 }), group('b')])).toBe(false);
  });

  it('aNewGroup_isChanged', () => {
    expect(groupListChanged([group('a')], [group('a'), group('b')])).toBe(true);
  });

  it('aGroupThatWentAway_isChanged', () => {
    expect(groupListChanged([group('a'), group('b')], [group('a')])).toBe(true);
  });

  it('aRenamedGroup_isChanged', () => {
    expect(groupListChanged([group('a')], [group('a', { name: 'Other name' })])).toBe(true);
  });

  it('aChangedRole_isChanged', () => {
    const moderator = group('a', { access: { isMember: true, isModerator: true, canManage: true, canConfigure: false, canStartCase: true } });
    expect(groupListChanged([group('a')], [moderator])).toBe(true);
  });

  it('nothingStoredYet_isChanged_andTwoEmptyListsAreNot', () => {
    expect(groupListChanged(null, [group('a')])).toBe(true);
    expect(groupListChanged(null, [])).toBe(true);
    expect(groupListChanged([], [])).toBe(false);
  });
});
