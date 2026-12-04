import { request } from './http';
import type { GroupTaskView, MyTasks, MyTaskTab, TaskCandidate, Task, TaskPage, TaskSettings, TaskStrategy, TaskType } from './types';

const id = (value: string) => encodeURIComponent(value);

// TASK1a/b (api-for-ui.md section 7r). Cookie sessions only: the phone app does not call these.

// A moderator starts a task: direct false is a proposal, true assigns at once (the assignee need not accept).
export interface StartTask {
  type: TaskType;
  assigneeId: string;
  direct: boolean;
  note?: string | null;
  deadline?: string | null;
}

export const startTask = (caseId: string, body: StartTask) => request<Task>('POST', `/api/cases/${id(caseId)}/tasks`, body);

// The ranked people a review of this case can be given to (a moderator of the group, the system admin).
export const getTaskCandidates = (caseId: string) => request<{ candidates: TaskCandidate[] }>('GET', `/api/cases/${id(caseId)}/task-candidates`);

export const takeCase = (caseId: string) => request<Task>('POST', `/api/cases/${id(caseId)}/tasks/take`);

export const requestFollowUp = (caseId: string) => request<Task>('POST', `/api/cases/${id(caseId)}/tasks/follow-up`, {});

export const acceptTask = (taskId: string) => request<Task>('POST', `/api/tasks/${id(taskId)}/accept`);

export const declineTask = (taskId: string, reason: string | null) => request<Task>('POST', `/api/tasks/${id(taskId)}/decline`, { reason });

export const returnTask = (taskId: string, reason: string) => request<Task>('POST', `/api/tasks/${id(taskId)}/return`, { reason });

export const completeTask = (taskId: string) => request<Task>('POST', `/api/tasks/${id(taskId)}/complete`);

export const cancelTask = (taskId: string, reason: string | null) => request<Task>('POST', `/api/tasks/${id(taskId)}/cancel`, { reason });

export const getMyTasks = (tab: MyTaskTab, page: number, pageSize: number) =>
  request<MyTasks>('GET', `/api/tasks/mine?tab=${tab}&page=${page}&pageSize=${pageSize}`);

export const getGroupTasks = (groupId: string, view: GroupTaskView, page: number, pageSize: number) =>
  request<TaskPage>('GET', `/api/groups/${id(groupId)}/tasks?view=${view}&page=${page}&pageSize=${pageSize}`);

// The community's own task settings (null returns a value to the default); the answer has the same shape as the group's.
export interface TaskSettingsInput {
  strategy: TaskStrategy | null;
  timeoutHours: number | null;
  maxAttempts: number | null;
}

export const saveCommunityTaskSettings = (communityId: string, body: TaskSettingsInput) =>
  request<TaskSettings>('PUT', `/api/communities/${id(communityId)}/task-settings`, body);
