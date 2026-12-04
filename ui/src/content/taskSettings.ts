import type { TaskSettings, TaskStrategy } from '../api/types';
import type { SettingDescriptor } from './settings';
import { strategies, strategyKeys } from './taskText';

// TASK1c: the three task settings (strategy, timeout hours, max attempts) as descriptors for the one settings panel, for a group (its own value or "as the
// community") and for a community (its own value or "default"). The numbers are text fields: empty returns the value to the one above. The strategy's
// "inherit" is the first option. The three are saved together (api-for-ui.md section 7r), so a change to one sends all three.
export const taskKeys = { strategy: 'taskStrategy', timeout: 'taskTimeout', attempts: 'taskMaxAttempts' } as const;
export const timeoutRange = { min: 1, max: 720 } as const;
export const attemptsRange = { min: 1, max: 20 } as const;

type Translate = (key: string, params?: Record<string, unknown>) => string;

export interface TaskSettingsLabels {
  // The word of the "inherit" option: "As the community" (a group) or "Default" (a community).
  inheritKey: string;
  inheritHintKey: string;
  // The hint under a number: "empty: as the community" or "empty: the default".
  emptyHintKey: string;
}

export function taskDescriptors(t: Translate, own: TaskSettings | undefined, editable: boolean, messages: Readonly<Record<string, string>>, labels: TaskSettingsLabels): SettingDescriptor[] {
  const options = [
    { value: 'inherit', label: t(labels.inheritKey), explanation: t(labels.inheritHintKey, { strategy: own ? t(strategyKeys[own.effectiveStrategy][0]) : '' }) },
    ...strategies.map((strategy) => ({ value: strategy, label: t(strategyKeys[strategy][0]), explanation: t(strategyKeys[strategy][1]) })),
  ];
  return [
    {
      key: taskKeys.strategy, label: t('shell.tasks.settings.strategy'), explanation: t('shell.tasks.settings.strategyHint'), control: 'options',
      value: own?.strategy ?? 'inherit', options, message: messages[taskKeys.strategy], editable,
    },
    {
      key: taskKeys.timeout, label: t('shell.tasks.settings.timeout'), explanation: t(labels.emptyHintKey, { n: own?.effectiveTimeoutHours ?? '' }) + ' ' + t('shell.tasks.settings.timeoutHint', timeoutRange),
      control: 'text', value: own?.timeoutHours === null || own?.timeoutHours === undefined ? '' : String(own.timeoutHours), maxLength: 3, message: messages[taskKeys.timeout], editable,
    },
    {
      key: taskKeys.attempts, label: t('shell.tasks.settings.attempts'), explanation: t(labels.emptyHintKey, { n: own?.effectiveMaxAttempts ?? '' }) + ' ' + t('shell.tasks.settings.attemptsHint', attemptsRange),
      control: 'text', value: own?.maxAttempts === null || own?.maxAttempts === undefined ? '' : String(own.maxAttempts), maxLength: 2, message: messages[taskKeys.attempts], editable,
    },
  ];
}

export interface TaskSettingsBlock {
  strategy: TaskStrategy | null;
  timeoutHours: number | null;
  maxAttempts: number | null;
}

// The block to send when one of the three changed (else undefined: the request leaves the tasks alone). The unchanged ones are sent as they are, since the
// server sets all three together. A number that is no whole number in its range is not sent: the field's own message says why.
export function taskBlock(changes: Readonly<Record<string, string>>, own: TaskSettings | undefined): { block?: TaskSettingsBlock; messages: Record<string, string> } {
  const messages: Record<string, string> = {};
  if (!(taskKeys.strategy in changes) && !(taskKeys.timeout in changes) && !(taskKeys.attempts in changes)) return { messages };
  const strategyText = changes[taskKeys.strategy] ?? own?.strategy ?? 'inherit';
  const number = (text: string | undefined, current: number | null | undefined, key: string, error: string, range: { min: number; max: number }): number | null => {
    if (text === undefined) return current ?? null;
    if (text === '') return null;
    const value = /^\d+$/.test(text) ? Number(text) : Number.NaN;
    if (!(value >= range.min && value <= range.max)) messages[key] = error;
    return value;
  };

  const timeoutHours = number(changes[taskKeys.timeout], own?.timeoutHours, taskKeys.timeout, 'error.Task.TimeoutInvalid', timeoutRange);
  const maxAttempts = number(changes[taskKeys.attempts], own?.maxAttempts, taskKeys.attempts, 'error.Task.MaxAttemptsInvalid', attemptsRange);
  if (Object.keys(messages).length > 0) return { messages };
  return { block: { strategy: strategyText === 'inherit' ? null : (strategyText as TaskStrategy), timeoutHours, maxAttempts }, messages };
}
