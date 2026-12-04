// One settings panel for every kind of setting (principle §9): a list of descriptors, each with its one-line explanation
// (§11). The group's settings are the first list; community defaults will be another list for the same component.
// 'select': one choice from a list in a plain select box (K1c: the value set of a kind).
export type SettingControl = 'text' | 'shortText' | 'longText' | 'options' | 'select';

export interface SettingOption {
  value: string;
  label: string;
  // What choosing this option does, shown while it is selected (a select has none).
  explanation?: string;
}

export interface SettingDescriptor {
  key: string;
  label: string;
  explanation: string;
  control: SettingControl;
  value: string;
  options?: readonly SettingOption[];
  maxLength?: number;
  // A validation or refusal message, shown in place under the setting.
  message?: string;
  // false: the caller sees the value but may not change it.
  editable: boolean;
  // The expandable panel the setting belongs to (SettingsPanel `sections`); a setting without a known one goes to the last panel.
  section?: string;
  // Reserved for community defaults with a group override (doc 27, later): where the value comes from. Not used yet.
  source?: { kind: 'inherited' | 'overridden'; from: string };
}

// The settings whose draft differs from the saved value; the panel's Save sends exactly these.
export function changedSettings(settings: readonly SettingDescriptor[], drafts: Readonly<Record<string, string>>): Record<string, string> {
  const changed: Record<string, string> = {};
  for (const setting of settings) {
    const draft = drafts[setting.key];
    if (setting.editable && draft !== undefined && draft.trim() !== setting.value.trim()) changed[setting.key] = draft.trim();
  }

  return changed;
}

export interface SettingSection {
  key: string;
  label: string;
}

// The panels of a long settings page (REVIEW3, R15): each section with its settings, in the order of `sections`; a panel without settings is left out.
// A setting without a known section goes to the last panel that exists. Without any section the list stays flat (an empty result).
export function groupSettings(settings: readonly SettingDescriptor[], sections: readonly SettingSection[]): { key: string; label: string; settings: SettingDescriptor[] }[] {
  if (sections.length === 0) return [];
  const known = new Set(sections.map((s) => s.key));
  const fallback = [...sections].reverse().find((s) => settings.some((x) => x.section === s.key))?.key ?? sections[sections.length - 1]!.key;
  return sections
    .map((section) => ({ ...section, settings: settings.filter((s) => (s.section && known.has(s.section) ? s.section : fallback) === section.key) }))
    .filter((section) => section.settings.length > 0);
}
