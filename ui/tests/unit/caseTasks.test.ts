import { describe, expect, it } from 'vitest';
import type { CaseTask, CaseTasks, TaskAction } from '../../src/api/types';
import { hasOwnTask, managesTasks } from '../../src/content/caseTasks';

const task = (myActions: TaskAction[]): CaseTask => ({
  id: 't1', type: 'DiagnosticReview', mode: 'Moderator', state: 'Proposed', assignee: { userId: 'u', userName: 'u', city: null }, attempt: 1, createdOn: '2026-11-30T10:00:00Z', deadline: null, myActions,
}) as CaseTask;
const tasks = (open: CaseTask[], assign = false): CaseTasks => ({ open, can: { assign, take: false, requestFollowUp: false } });

describe('managesTasks', () => {
  it('managesTasks_AssignIsAllowed_True', () => expect(managesTasks(tasks([], true))).toBe(true));
  it('managesTasks_OnlyCancelOnAnOpenTask_True', () => expect(managesTasks(tasks([task(['Cancel'])]))).toBe(true));
  it('managesTasks_AssigneeWithoutCancel_False', () => expect(managesTasks(tasks([task(['Accept', 'Decline'])]))).toBe(false));
  it('managesTasks_ConsultantMayTakeOrOwnerMayAsk_False', () => expect(managesTasks({ open: [], can: { assign: false, take: true, requestFollowUp: true } })).toBe(false));
  it('managesTasks_NoTaskBlock_False', () => expect(managesTasks(undefined)).toBe(false));
});

describe('hasOwnTask', () => {
  it('hasOwnTask_AssigneeActions_True', () => expect(hasOwnTask(tasks([task(['Accept', 'Decline'])]))).toBe(true));
  it('hasOwnTask_OnlyCancel_False', () => expect(hasOwnTask(tasks([task(['Cancel'])]))).toBe(false));
  it('hasOwnTask_NoTasks_False', () => expect(hasOwnTask(tasks([]))).toBe(false));
});
