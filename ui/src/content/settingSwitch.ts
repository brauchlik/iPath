import type { SettingOption } from './settings';

// UIMOB1: a setting whose choice is exactly "on" and "off" (and whose value is one of them) is shown as a switch; every other list of options stays a segment.
// Returns the two options, or null for any other list or value.
export function switchOptions(options: readonly SettingOption[] | undefined, value: string): { on: SettingOption; off: SettingOption } | null {
  if (options?.length !== 2) return null;
  const on = options.find((o) => o.value === 'on');
  const off = options.find((o) => o.value === 'off');
  return on && off && (value === 'on' || value === 'off') ? { on, off } : null;
}
