import { describe, expect, it } from 'vitest';
import { resolveActions, type ActionDeclaration } from '../../src/content/actions';
import { groupActions } from '../../src/content/groupActions';
import type { GroupDetails } from '../../src/api/types';

interface Context { may: Set<string>; ran: string[] }

const declare = (id: string, group: ActionDeclaration<Context>['group']): ActionDeclaration<Context> => ({
  id, icon: 'info', teaserKey: `t.${id}`, labelKey: `l.${id}`, group,
  required: (c) => c.may.has(id), run: (c) => c.ran.push(id),
});

describe('resolveActions', () => {
  const declarations = [declare('comment', 'write'), declare('mail', 'share'), declare('edit', 'write'), declare('unpublish', 'manage'), declare('links', 'module')];

  it('resolveActions_NotAllowed_IsNotInTheList', () => {
    const resolved = resolveActions(declarations, { may: new Set(['comment', 'edit']), ran: [] });
    expect(resolved.map((a) => a.id)).toEqual(['comment', 'edit']);
  });

  it('resolveActions_AllAllowed_GroupsInToolbarOrderThenDeclarationOrder', () => {
    const resolved = resolveActions(declarations, { may: new Set(declarations.map((d) => d.id)), ran: [] });
    expect(resolved.map((a) => a.id)).toEqual(['comment', 'edit', 'mail', 'unpublish', 'links']);
  });

  it('resolveActions_Run_CallsTheHandlerWithTheContext', () => {
    const context = { may: new Set(['edit']), ran: [] as string[] };
    resolveActions(declarations, context)[0]!.run();
    expect(context.ran).toEqual(['edit']);
  });

  it('resolveActions_NoRightAtAll_IsEmpty', () => {
    expect(resolveActions(declarations, { may: new Set<string>(), ran: [] })).toEqual([]);
  });
});

describe('groupActions', () => {
  const group = (isMember: boolean, canConfigure: boolean, canStartCase = isMember) =>
    ({ access: { isMember, isModerator: false, canManage: false, canConfigure, canStartCase } }) as GroupDetails;
  const calls: string[] = [];
  const context = (g: GroupDetails, infoOpen = false, canTasks = false) => ({
    group: g, infoOpen, canTasks, openTasks: () => calls.push('tasks'), home: () => calls.push('home'), newCase: () => calls.push('newCase'), toggleInfo: () => calls.push('info'),
    openSettings: () => calls.push('settings'), openMembers: () => calls.push('members'),
  });
  const shown = (g: GroupDetails, infoOpen = false, canTasks = false) => resolveActions(groupActions, context(g, infoOpen, canTasks));

  it.each([
    [group(true, false), ['home', 'newCase', 'info']],
    [group(false, false), ['home', 'info']],
    [group(true, true), ['home', 'newCase', 'info', 'settings', 'members']],
    [group(false, true), ['home', 'info', 'settings', 'members']],
    [group(false, true, true), ['home', 'newCase', 'info', 'settings', 'members']],
    [group(false, false, true), ['home', 'newCase', 'info']],
  ])('groupActions_%j_shows%j', (g, expected) => {
    expect(shown(g).map((a) => a.id)).toEqual(expected);
  });

  it('groupActions_Tasks_OnlyWhereTheCallerManagesTasks', () => {
    expect(shown(group(true, false), false, true).map((a) => a.id)).toEqual(['home', 'newCase', 'info', 'tasks']);
    expect(shown(group(true, true), false, false).map((a) => a.id)).not.toContain('tasks');
  });

  it('groupActions_SettingsAndMembers_AreAmber', () => {
    const actions = shown(group(true, true));
    expect(actions.filter((a) => a.admin).map((a) => a.id)).toEqual(['settings', 'members']);
  });

  it('groupActions_Home_IsFirst', () => {
    expect(shown(group(true, true))[0]).toMatchObject({ id: 'home', group: 'nav' });
  });

  it('groupActions_Info_IsPressedWhileTheInfoIsOpen', () => {
    expect(shown(group(true, false), true).find((a) => a.id === 'info')?.pressed).toBe(true);
    expect(shown(group(true, false), false).find((a) => a.id === 'info')?.pressed).toBe(false);
  });

  it('groupActions_Run_CallsTheHandler', () => {
    calls.length = 0;
    shown(group(true, true)).find((a) => a.id === 'settings')!.run();
    expect(calls).toEqual(['settings']);
  });
});
