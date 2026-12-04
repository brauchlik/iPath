import { dayMs, type WipeCountdown } from './policy';

export type AgeUnit = 'now' | 'minutes' | 'hours' | 'days';

export const ageKeys: Record<AgeUnit, string> = {
  now: 'mobile.offline.updatedNow',
  minutes: 'mobile.offline.updatedMinutes',
  hours: 'mobile.offline.updatedHours',
  days: 'mobile.offline.updatedDays',
};

// "updated 3 h ago": the unit and the number for the i18n text. Under a minute is "just now".
export function describeAge(now: Date, since: string | null): { unit: AgeUnit; value: number } | null {
  if (!since) return null;
  const ms = now.getTime() - Date.parse(since);
  if (Number.isNaN(ms)) return null;
  const minutes = Math.floor(ms / 60_000);
  if (minutes < 1) return { unit: 'now', value: 0 };
  if (minutes < 60) return { unit: 'minutes', value: minutes };
  const hours = Math.floor(minutes / 60);
  if (hours < 48) return { unit: 'hours', value: hours };
  return { unit: 'days', value: Math.floor(hours / 24) };
}

// "Not connected for 78 days: the local copy will be removed in 12 days unless you connect": the i18n key and its numbers. A test build with a shortened
// period counts in minutes. Whole days left are rounded up, so the last day says "within a day" and never "0 days".
export function describeWipe(countdown: WipeCountdown, inMinutes: boolean): { key: string; params: { since: number; left: number } } {
  const unit = inMinutes ? 60_000 : dayMs;
  const since = Math.floor(countdown.sinceMs / unit);
  const left = Math.max(1, Math.ceil(countdown.leftMs / unit));
  if (inMinutes) return { key: 'mobile.wipe.warningMinutes', params: { since, left } };
  return { key: left <= 1 ? 'mobile.wipe.warningLastDay' : 'mobile.wipe.warningDays', params: { since, left } };
}
