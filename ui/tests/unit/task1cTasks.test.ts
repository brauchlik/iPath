import { describe, expect, it } from 'vitest';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';
import { handledErrorCodes } from '../../src/account/errorMessages';
import { allowsProposal, autoStatusKeys, isTaskKind, stateKeys, taskErrorCodes, taskNotificationKeys, typeKeys } from '../../src/content/taskText';
import { taskBlock } from '../../src/content/taskSettings';
import type { TaskSettings } from '../../src/api/types';

const ours = (key: string) => key.startsWith('shell.tasks.') || key.startsWith('shell.notifications.task') || key.startsWith('error.Task.') || key.startsWith('shell.groupActions.') && key.endsWith('tasks');
const placeholders = (text: string) => [...text.matchAll(/\{(\w+)\}/g)].map((m) => m[1]).sort().join(',');

describe('the task texts', () => {
  it('everyTaskKey_HasAGermanAndAFrenchText_WithTheSamePlaceholders', () => {
    const keys = Object.keys(en).filter(ours);
    expect(keys.length).toBeGreaterThan(100);
    const lacking = keys.filter((key) => !(key in de) || !(key in fr));
    expect(lacking).toEqual([]);
    const other = keys.filter((key) => placeholders(de[key as keyof typeof de]) !== placeholders(en[key as keyof typeof en]) || placeholders(fr[key as keyof typeof fr]) !== placeholders(en[key as keyof typeof en]));
    expect(other).toEqual([]);
  });

  it('everyTaskErrorOfSection7r_HasAnErrorKeyInAllThreeLanguages', () => {
    for (const code of taskErrorCodes) {
      expect(handledErrorCodes).toContain(code);
      for (const language of [en, de, fr]) expect(`error.${code}` in language).toBe(true);
    }
  });

  it('everyStateTypeAutoStatusAndBellKind_HasAnEnglishText', () => {
    const keys = [...Object.values(stateKeys), ...Object.values(typeKeys), ...Object.values(autoStatusKeys), ...Object.values(taskNotificationKeys)];
    expect(keys.filter((key) => !(key in en))).toEqual([]);
    expect(Object.keys(taskNotificationKeys)).toHaveLength(8);
  });

  it('isTaskKind_OnlyTheEightTaskKinds', () => {
    expect(isTaskKind('TaskUnassigned')).toBe(true);
    expect(isTaskKind('CaseNew')).toBe(false);
    expect(isTaskKind('Message')).toBe(false);
  });

  it('allowsProposal_OnlyWhereSection7rAllowsIt', () => {
    expect(['None', 'SelfService', 'AutoAssign', 'Moderated', 'SelfOrModerated'].map((s) => allowsProposal(s as never))).toEqual([false, false, true, true, true]);
    expect(allowsProposal(undefined)).toBe(false);
  });
});

describe('taskBlock', () => {
  const own: TaskSettings = { strategy: 'Moderated', effectiveStrategy: 'Moderated', timeoutHours: null, effectiveTimeoutHours: 24, maxAttempts: 5, effectiveMaxAttempts: 5 };

  it('nothingChanged_NoBlock', () => {
    expect(taskBlock({ name: 'x' }, own).block).toBeUndefined();
  });

  it('oneChanged_SendsAllThree_TheOthersAsTheyAre', () => {
    expect(taskBlock({ taskTimeout: '48' }, own).block).toEqual({ strategy: 'Moderated', timeoutHours: 48, maxAttempts: 5 });
  });

  it('inheritAndEmpty_ReturnToTheLevelAbove', () => {
    expect(taskBlock({ taskStrategy: 'inherit', taskMaxAttempts: '' }, own).block).toEqual({ strategy: null, timeoutHours: null, maxAttempts: null });
  });

  it.each([['abc', 'taskTimeout'], ['0', 'taskTimeout'], ['721', 'taskTimeout']])('timeout_%s_IsRefusedBeforeSending', (text, field) => {
    const result = taskBlock({ [field]: text }, own);
    expect(result.block).toBeUndefined();
    expect(result.messages[field]).toBe('error.Task.TimeoutInvalid');
  });

  it('attemptsOutOfRange_IsRefusedBeforeSending', () => {
    expect(taskBlock({ taskMaxAttempts: '21' }, undefined).messages.taskMaxAttempts).toBe('error.Task.MaxAttemptsInvalid');
  });
});
