import { describe, expect, it } from 'vitest';
import type { MembershipRow } from '../../src/api/memberships';
import { shouldWarn, totalPending } from '../../src/admin/unsavedChanges';
import {
  reconcile, settleStale, chooseRole, effective, missingReasons, noChanges, reasonProblem, removeRow, saveItems, setBanReason, setConsultant, undoRemove,
} from '../../src/admin/membershipChanges';

const every = ['Member', 'Moderator', 'Banned', 'None'];
const row = (patch: Partial<MembershipRow> = {}): MembershipRow => ({
  id: 'g1', name: 'Bone board', role: 'Member', banReason: null, allowedRoles: every, consultant: false, canEditConsultant: true, consultantAvailable: true, ...patch,
});

describe('choosing a role (one radio per row)', () => {
  it('chooseRole_OtherRole_ReplacesTheRoleAndCountsOneChange', () => {
    const changes = chooseRole(noChanges, row(), 'Moderator');

    expect(effective(changes, row()).role).toBe('Moderator');
    expect(changes.size).toBe(1);
  });

  it('chooseRole_SameRoleAgain_ChangesNothing', () => {
    expect(chooseRole(noChanges, row(), 'Member')).toBe(noChanges);
  });

  it('chooseRole_BackToTheOriginal_DropsTheChange', () => {
    const away = chooseRole(noChanges, row(), 'Moderator');

    expect(chooseRole(away, row(), 'Member').size).toBe(0);
  });

  it('chooseRole_RoleNotAllowed_ChangesNothing', () => {
    expect(chooseRole(noChanges, row({ allowedRoles: ['Moderator', 'None'] }), 'Banned')).toBe(noChanges);
  });

  it('chooseRole_ReadOnlyRow_ChangesNothing', () => {
    expect(chooseRole(noChanges, row({ allowedRoles: [] }), 'Moderator')).toBe(noChanges);
  });

  it('chooseRole_Banned_ClearsTheConsultantFlag', () => {
    const consultant = row({ role: 'Moderator', consultant: true });

    const changes = chooseRole(noChanges, consultant, 'Banned');

    expect(effective(changes, consultant)).toMatchObject({ role: 'Banned', consultant: false });
  });

  it('chooseRole_BannedThenBack_RestoresTheStoredConsultantFlag', () => {
    const consultant = row({ role: 'Moderator', consultant: true });
    const banned = chooseRole(noChanges, consultant, 'Banned');

    expect(chooseRole(banned, consultant, 'Moderator').size).toBe(0);
  });
});

describe('removing and undoing', () => {
  it('removeRow_AllowedNone_MarksTheRowRemoved', () => {
    const changes = removeRow(noChanges, row());

    expect(effective(changes, row()).role).toBeNull();
    expect(saveItems(changes, 'groupId', true)).toEqual([{ groupId: 'g1', role: null, consultant: false, banReason: null, expectedRole: 'Member', expectedConsultant: false }]);
  });

  it('removeRow_NoneNotAllowed_ChangesNothing', () => {
    expect(removeRow(noChanges, row({ allowedRoles: ['Member'] }))).toBe(noChanges);
  });

  it('undoRemove_AfterRemove_DropsTheChange', () => {
    expect(undoRemove(removeRow(noChanges, row()), row()).size).toBe(0);
  });

  it('chooseRole_AfterRemove_SetsTheRoleAgain', () => {
    const changes = chooseRole(removeRow(noChanges, row()), row(), 'Moderator');

    expect(effective(changes, row()).role).toBe('Moderator');
  });
});

describe('the consultant flag', () => {
  it('setConsultant_Available_IsAChange', () => {
    const changes = setConsultant(noChanges, row(), true);

    expect(effective(changes, row()).consultant).toBe(true);
    expect(changes.size).toBe(1);
  });

  it.each([
    ['the profile is not available', { consultantAvailable: false }],
    ['the caller may not edit it', { canEditConsultant: false }],
    ['the row is banned', { role: 'Banned' as const }],
  ])('setConsultant_When_%s_ChangesNothing', (_, patch) => {
    expect(setConsultant(noChanges, row(patch), true)).toBe(noChanges);
  });

  it('setConsultant_BackToTheStoredValue_DropsTheChange', () => {
    const on = row({ consultant: true });

    expect(setConsultant(setConsultant(noChanges, on, false), on, true).size).toBe(0);
  });
});

describe('the ban reason', () => {
  it('reasonProblem_BannedWithoutText_IsRequired', () => {
    expect(reasonProblem({ role: 'Banned', consultant: false, banReason: '   ' })).toBe('required');
  });

  it('reasonProblem_Over500Characters_IsTooLong', () => {
    expect(reasonProblem({ role: 'Banned', consultant: false, banReason: 'x'.repeat(501) })).toBe('length');
    expect(reasonProblem({ role: 'Banned', consultant: false, banReason: 'x'.repeat(500) })).toBeNull();
  });

  it('reasonProblem_NotBanned_IsNone', () => {
    expect(reasonProblem({ role: 'Member', consultant: false, banReason: '' })).toBeNull();
  });

  it('missingReasons_BanChosenWithoutReason_NamesTheRow', () => {
    const banned = chooseRole(noChanges, row(), 'Banned');

    expect(missingReasons(banned)).toEqual(['g1']);
    expect(missingReasons(setBanReason(banned, row(), 'Spam'))).toEqual([]);
  });

  it('setBanReason_RowNotBanned_ChangesNothing', () => {
    expect(setBanReason(noChanges, row(), 'Spam')).toBe(noChanges);
  });
});

describe('the Save payload', () => {
  it('saveItems_TwoChangedRowsOfMany_SendsOnlyThoseTwo', () => {
    let changes = chooseRole(noChanges, row({ id: 'a' }), 'Moderator');
    changes = chooseRole(changes, row({ id: 'b' }), 'Banned');
    changes = setBanReason(changes, row({ id: 'b' }), '  Spam  ');

    expect(saveItems(changes, 'groupId', true)).toEqual([
      { groupId: 'a', role: 'Moderator', consultant: false, banReason: null, expectedRole: 'Member', expectedConsultant: false },
      { groupId: 'b', role: 'Banned', consultant: false, banReason: 'Spam', expectedRole: 'Member', expectedConsultant: false },
    ]);
  });

  it('saveItems_RoleChangeOfAConsultant_StillSendsTheFlag', () => {
    const consultant = row({ consultant: true });

    expect(saveItems(chooseRole(noChanges, consultant, 'Moderator'), 'userId', true)).toEqual([{ userId: 'g1', role: 'Moderator', consultant: true, banReason: null, expectedRole: 'Member', expectedConsultant: true }]);
  });

  it('saveItems_CommunityView_HasNoConsultantField', () => {
    const [item] = saveItems(chooseRole(noChanges, row({ role: 'Member' }), 'Moderator'), 'communityId', false);

    expect(item).toEqual({ communityId: 'g1', role: 'Moderator', banReason: null, expectedRole: 'Member' });
    expect(item).not.toHaveProperty('consultant');
  });

  it('saveItems_NothingChanged_IsEmpty', () => {
    expect(saveItems(noChanges, 'groupId', true)).toEqual([]);
  });
});

describe('pending changes over several pages', () => {
  it('changes_AfterPaging_StayInTheMapWhileTheRowsAreReplaced', () => {
    const changes = chooseRole(noChanges, row({ id: 'page1' }), 'Moderator');

    expect(effective(changes, row({ id: 'page1' })).role).toBe('Moderator');
    expect(effective(changes, row({ id: 'page2' })).role).toBe('Member');
    expect(changes.size).toBe(1);
  });
});

describe('the loaded state in the payload and after a stale Save', () => {
  it('saveItems_ChangedAfterTheEdit_CarriesTheLoadedStateNotTheEditedOne', () => {
    const loaded = row({ role: 'Moderator', consultant: true });
    const changes = setConsultant(chooseRole(noChanges, loaded, 'Member'), loaded, false);

    expect(saveItems(changes, 'groupId', true)[0]).toMatchObject({ role: 'Member', consultant: false, expectedRole: 'Moderator', expectedConsultant: true });
  });

  it('reconcile_RowChangedByAnother_DropsThatPendingChangeOnly', () => {
    let changes = chooseRole(noChanges, row({ id: 'a' }), 'Moderator');
    changes = chooseRole(changes, row({ id: 'b' }), 'Moderator');

    const kept = reconcile(changes, [row({ id: 'a', role: 'Banned' }), row({ id: 'b' })]);

    expect([...kept.keys()]).toEqual(['b']);
  });

  it('reconcile_RowNotOnTheLoadedPage_StaysPending', () => {
    const changes = chooseRole(noChanges, row({ id: 'far' }), 'Moderator');

    expect(reconcile(changes, [row({ id: 'near' })]).size).toBe(1);
  });
});

describe('settling a stale Save', () => {
  const two = () => chooseRole(chooseRole(noChanges, row({ id: 'gone' }), 'Moderator'), row({ id: 'kept' }), 'Moderator');

  it('settleStale_RowGoneFromTheReloadedList_IsDroppedThroughTheReturnedId', () => {
    const settled = settleStale(two(), 'gone', [row({ id: 'kept' })]);

    expect([...settled.keys()]).toEqual(['kept']);
  });

  it('settleStale_StaleRowOnAnotherPage_IsDroppedAndTheOthersStay', () => {
    const settled = settleStale(two(), 'gone', [row({ id: 'near' })]);

    expect([...settled.keys()]).toEqual(['kept']);
  });

  it('settleStale_ReloadFailed_KeepsEverythingButTheNamedRow', () => {
    expect([...settleStale(two(), 'gone', null).keys()]).toEqual(['kept']);
    expect(settleStale(two(), null, null).size).toBe(2);
  });

  it('settleStale_ChangedRowOnThePage_IsDroppedByReconcile', () => {
    expect(settleStale(two(), null, [row({ id: 'kept', role: 'Banned' })]).size).toBe(1);
  });
});

describe('inherited members', () => {
  const inherited = () => row({ id: 'u7', role: 'Member', inherited: true, allowedRoles: ['Banned', 'Moderator'], canEditConsultant: false });

  it('saveItems_BanOfAnInheritedMember_ExpectsNoRowAtAll', () => {
    const changes = setBanReason(chooseRole(noChanges, inherited(), 'Banned'), inherited(), 'Spam');

    expect(saveItems(changes, 'userId', true)).toEqual([
      { userId: 'u7', role: 'Banned', consultant: false, banReason: 'Spam', expectedRole: null, expectedConsultant: false },
    ]);
  });

  it('chooseRole_InheritedBannedThenBackToMember_DropsTheChange', () => {
    expect(chooseRole(chooseRole(noChanges, inherited(), 'Banned'), inherited(), 'Member').size).toBe(0);
  });

  it('chooseRole_InheritedMemberToMember_IsRefusedNothingToDo', () => {
    expect(chooseRole(noChanges, inherited(), 'Member')).toBe(noChanges);
  });

  it('removeRow_InheritedMember_IsRefused', () => {
    expect(removeRow(noChanges, inherited())).toBe(noChanges);
  });

  it('reconcile_InheritedRowNowHasARowOfItsOwn_DropsThePendingChange', () => {
    const changes = chooseRole(noChanges, inherited(), 'Moderator');

    expect(reconcile(changes, [{ ...inherited(), inherited: false }]).size).toBe(0);
  });
});

describe('the unsaved-changes guard', () => {
  it.each([[0, false], [1, true], [7, true]])('shouldWarn_%i_Is_%s', (n, expected) => {
    expect(shouldWarn(n)).toBe(expected);
  });

  it('totalPending_SeveralGrids_AddsUp', () => {
    expect(totalPending([2, 0, 3])).toBe(5);
  });
});
