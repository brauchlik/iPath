import type { NotificationKind, TaskAction, TaskAutoStatus, TaskNotificationKind, TaskState, TaskStrategy, TaskType } from '../api/types';

// TASK1c: the words of the task screens, one key per value of the API (written out literally so the key check sees every one).

export const typeKeys: Readonly<Record<TaskType, string>> = {
  DiagnosticReview: 'shell.tasks.type.DiagnosticReview',
  FollowUp: 'shell.tasks.type.FollowUp',
};

export const stateKeys: Readonly<Record<TaskState, string>> = {
  Proposed: 'shell.tasks.state.Proposed',
  Accepted: 'shell.tasks.state.Accepted',
  Completed: 'shell.tasks.state.Completed',
  Declined: 'shell.tasks.state.Declined',
  Expired: 'shell.tasks.state.Expired',
  Returned: 'shell.tasks.state.Returned',
  Cancelled: 'shell.tasks.state.Cancelled',
};

export const actionKeys: Readonly<Record<TaskAction, string>> = {
  Accept: 'shell.tasks.action.Accept',
  Decline: 'shell.tasks.action.Decline',
  Return: 'shell.tasks.action.Return',
  Complete: 'shell.tasks.action.Complete',
  Cancel: 'shell.tasks.action.Cancel',
};

// The group desk's short status of a row. An unassigned case that has had no automatic try (or the group does not assign automatically) reads "Unassigned".
export const autoStatusKeys: Readonly<Record<TaskAutoStatus, string>> = {
  None: 'shell.tasks.auto.None',
  Waiting: 'shell.tasks.auto.Waiting',
  Exhausted: 'shell.tasks.auto.Exhausted',
  NoCandidate: 'shell.tasks.auto.NoCandidate',
};

export const strategies: readonly TaskStrategy[] = ['None', 'SelfService', 'AutoAssign', 'Moderated', 'SelfOrModerated'];

export const strategyKeys: Readonly<Record<TaskStrategy, [string, string]>> = {
  None: ['shell.tasks.strategy.None', 'shell.tasks.strategy.hint.None'],
  SelfService: ['shell.tasks.strategy.SelfService', 'shell.tasks.strategy.hint.SelfService'],
  AutoAssign: ['shell.tasks.strategy.AutoAssign', 'shell.tasks.strategy.hint.AutoAssign'],
  Moderated: ['shell.tasks.strategy.Moderated', 'shell.tasks.strategy.hint.Moderated'],
  SelfOrModerated: ['shell.tasks.strategy.SelfOrModerated', 'shell.tasks.strategy.hint.SelfOrModerated'],
};

// A moderator may propose (not only assign directly) under these strategies (api-for-ui.md section 7r).
export const allowsProposal = (strategy: TaskStrategy | undefined): boolean =>
  strategy === 'Moderated' || strategy === 'SelfOrModerated' || strategy === 'AutoAssign';

// The bell's eight task kinds, each with the text of its line. Ids and a kind only come live; the line is worded here.
export const taskNotificationKeys: Readonly<Record<TaskNotificationKind, string>> = {
  TaskProposed: 'shell.notifications.task.TaskProposed',
  TaskAssigned: 'shell.notifications.task.TaskAssigned',
  TaskDeclined: 'shell.notifications.task.TaskDeclined',
  TaskReturned: 'shell.notifications.task.TaskReturned',
  TaskExpired: 'shell.notifications.task.TaskExpired',
  TaskCompleted: 'shell.notifications.task.TaskCompleted',
  TaskCancelled: 'shell.notifications.task.TaskCancelled',
  TaskUnassigned: 'shell.notifications.task.TaskUnassigned',
};

export const isTaskKind = (kind: NotificationKind): kind is TaskNotificationKind => kind in taskNotificationKeys;

// Whoever acts in a task line is named only where the server sends an actor; these kinds are sent without one, so their text names nobody.
export const taskKindHasActor = (kind: TaskNotificationKind): boolean =>
  kind === 'TaskAssigned' || kind === 'TaskDeclined' || kind === 'TaskReturned' || kind === 'TaskCompleted' || kind === 'TaskCancelled';

// Every Task.* error of api-for-ui.md section 7r has its own message (error.Task.*); listed here so the error table can take them in.
export const taskErrorCodes = [
  'Task.NotFound', 'Task.NotInThisState', 'Task.AlreadyOpen', 'Task.StrategyDoesNotAllow', 'Task.CaseNotPublished', 'Task.AssigneeNotEligible',
  'Task.NotAllowed', 'Task.TypeInvalid', 'Task.AssigneeRequired', 'Task.ReasonRequired', 'Task.ReasonInvalid', 'Task.NoteInvalid', 'Task.DeadlineInvalid',
  'Task.StrategyInvalid', 'Task.TimeoutInvalid', 'Task.MaxAttemptsInvalid', 'Task.ViewInvalid',
] as const;

// A refusal that means the case's task state has moved on (someone else took it first, the state is not what the page showed, the case is gone or
// not published): the page shows the message and loads the state again.
export const staleTaskCodes: ReadonlySet<string> = new Set(['Task.AlreadyOpen', 'Task.NotInThisState', 'Task.NotFound', 'Task.StrategyDoesNotAllow', 'Task.CaseNotPublished', 'Task.NotAllowed']);
