import type { GroupDetails } from '../api/types';
import type { ActionDeclaration } from './actions';

export interface GroupActionContext {
  group: GroupDetails;
  infoOpen: boolean;
  home: () => void;
  newCase: () => void;
  toggleInfo: () => void;
  openSettings: () => void;
  openMembers: () => void;
  // TASK1c: the group's task desk, for the group's moderators and the system admin (the server's rule; a community admin gets 403 there).
  canTasks: boolean;
  openTasks: () => void;
}

// Mockup 01 v2: Home (the back button of the group level), New case (the server's canStartCase: members, and the admins who manage the group), Info; Settings and Members (amber, principle 10) for
// those who may change the group's settings: its moderators, the home community's admins and the system admin. No More menu.
export const groupActions: readonly ActionDeclaration<GroupActionContext>[] = [
  {
    id: 'home', icon: 'home', teaserKey: 'shell.groupActions.teaser.home', labelKey: 'shell.groupActions.home',
    group: 'nav', required: () => true, run: (c) => c.home(),
  },
  {
    id: 'newCase', icon: 'add', teaserKey: 'shell.groupActions.teaser.newCase', labelKey: 'shell.wizard.newCase',
    group: 'write', primary: true, required: (c) => c.group.access.canStartCase, run: (c) => c.newCase(),
  },
  {
    id: 'info', icon: 'info', teaserKey: 'shell.groupActions.teaser.info', labelKey: 'shell.groupActions.info',
    group: 'view', pressed: (c) => c.infoOpen, required: () => true, run: (c) => c.toggleInfo(),
  },
  {
    id: 'settings', icon: 'settings', teaserKey: 'shell.groupActions.teaser.settings', labelKey: 'shell.groupActions.settings',
    group: 'manage', admin: true, required: (c) => c.group.access.canConfigure, run: (c) => c.openSettings(),
  },
  {
    id: 'members', icon: 'group', teaserKey: 'shell.groupActions.teaser.members', labelKey: 'shell.groupActions.members',
    group: 'manage', admin: true, required: (c) => c.group.access.canConfigure, run: (c) => c.openMembers(),
  },
  {
    id: 'tasks', icon: 'list', teaserKey: 'shell.groupActions.teaser.tasks', labelKey: 'shell.groupActions.tasks',
    group: 'manage', admin: true, required: (c) => c.canTasks, run: (c) => c.openTasks(),
  },
];
