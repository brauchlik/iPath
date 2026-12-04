import type { CaseTasks } from '../api/types';

// REVIEW2 (R12): the task block of the case page is a toolbar button, for the people who manage tasks (moderators of the case's group and system admins) only,
// for now. The server's answer says who that is: Assign is true for a manager while a task type is still free, and a manager can Cancel every open task; nobody else
// has either. (Nothing is read for a case that is not published, so a draft has no tasks button.)
export const managesTasks = (tasks: CaseTasks | undefined): boolean =>
  tasks !== undefined && (tasks.can.assign || tasks.open.some((task) => task.myActions.includes('Cancel')));

// The assignee's own actions: the slim banner on the case page, for everyone who has an open task of their own, whatever their role.
export const hasOwnTask = (tasks: CaseTasks | undefined): boolean =>
  tasks !== undefined && tasks.open.some((task) => task.myActions.some((action) => action !== 'Cancel'));
