// The rules of the offline copy in one place (mobile plan section 6). Times are injected by the caller; nothing here reads a clock.
export const policy = {
  // Opened cases kept as "recently viewed" and sent as `viewed`: at most this many, opened within this many days.
  viewedMax: 200,
  viewedKeepDays: 30,
  pageLimit: 25,
  fetchBatch: 50,
  // A full image is kept after it was opened for about a week; the whole store of images is capped, the least recently used goes first.
  fullImageDays: 7,
  imageCapBytes: 150 * 1024 * 1024,
  // The copy is locked after this long without a successful sync, until a sync confirms the device.
  lockDays: 30,
  // The whole copy removes itself after this long without a successful sync (OFFLINE_SELF_WIPE_DAYS), and warns this many days before.
  selfWipeDays: 90,
  selfWipeWarnDays: 14,
  // The optional app lock asks again after this long in the background.
  appLockAfterMs: 3 * 60_000,
  // Waiting before the next sync after a 429 without a Retry-After.
  rateLimitedMs: 60_000,
  // No Retry-After makes the phone wait longer than this (a huge value would fire the timer at once and loop).
  retryAfterCapMs: 15 * 60_000,
  // A "counts-reset" (the person's memberships changed, or only their read state: marking a group read raises it too) makes the copy take the group list and sync once;
  // events that arrive within this wait are one run.
  membershipFollowMs: 1500,
  // A random 0 to this much is added to that wait, so that the phones of a big community do not all fetch at the same instant.
  membershipJitterMs: 3000,
  // Two syncs that "counts-reset" starts are at least this far apart; events inside the interval make one more sync when it ends, so the last event is never lost.
  membershipSyncMinMs: 60_000,
  // An outbox comment the server answers with an error (5xx, 408) this many times is marked failed, so the rest of the outbox goes out.
  outboxAttempts: 8,
  // A picture larger than this is shown from the network and not kept (it crosses the bridge as one string).
  imageMaxBytes: 20 * 1024 * 1024,
  // The longest lock-after setting of a test build: it can only shorten the 30 days.
  maxLockMinutes: 30 * 24 * 60,
  // Likewise for the self-wipe setting of a test build: it can only shorten the 90 days.
  maxSelfWipeMinutes: 90 * 24 * 60,
} as const;

export const dayMs = 24 * 60 * 60 * 1000;

export const isoMinus = (now: Date, ms: number) => new Date(now.getTime() - ms).toISOString();

// The lock after a long time without a sync. It rests on the phone's clock: a person who sets the clock back gets more time. The real controls are
// the server's (a removed device, a refused account) and the encryption; this rule only limits how long a lost phone stays readable.
export function syncLockDue(now: Date, lastSyncOn: string | null, lockMs: number): boolean {
  if (!lastSyncOn) return false;
  const last = Date.parse(lastSyncOn);
  if (Number.isNaN(last)) return true;
  // A last sync more than a day ahead of the clock (the clock was moved forward and back) cannot be trusted either.
  if (last - now.getTime() > dayMs) return true;
  return now.getTime() - last > lockMs;
}

// The self-wipe is stricter about being sure than the lock: the caller passes the guarded clock (the highest time seen), so a clock set back does not delay it,
// but a last sync that is in the future or cannot be read never wipes (that only locks, see syncLockDue): a clock that jumps must not destroy the copy.
export function selfWipeDue(now: Date, lastSyncOn: string | null, wipeMs: number): boolean {
  if (!lastSyncOn) return false;
  const last = Date.parse(lastSyncOn);
  if (Number.isNaN(last)) return false;
  return now.getTime() - last > wipeMs;
}

export interface WipeCountdown {
  sinceMs: number;
  leftMs: number;
  warn: boolean;
}

// How long since the last sync, how long until the copy removes itself, and whether the warning window has begun. The caller passes the guarded clock.
export function wipeCountdown(now: Date, lastSyncOn: string | null, wipeMs: number, warnMs: number): WipeCountdown | null {
  if (!lastSyncOn) return null;
  const last = Date.parse(lastSyncOn);
  if (Number.isNaN(last)) return null;
  const sinceMs = Math.max(0, now.getTime() - last);
  const leftMs = Math.max(0, wipeMs - sinceMs);
  return { sinceMs, leftMs, warn: leftMs <= warnMs };
}
