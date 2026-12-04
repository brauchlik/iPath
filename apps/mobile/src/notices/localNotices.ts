import type { NotificationKind } from '@ui/api/types';
import { isTaskKind } from '@ui/content/taskText';
import type { LocalNotice, LocalNotifier, NoticePermission } from '../platform/types';
import type { NoticeSettings } from './settings';

// Local system notifications while the app runs (MOB8). The live stream names a new bell row by id and kind only; this module words a notification by KIND AND COUNT
// ONLY ("New task", "3 new comments"): never a case title, a name, a body site or a message text, so a locked screen shows nothing about a patient (ADR 0001).
export type NoticeClass = 'task' | 'taskUpdate' | 'comment' | 'case' | 'message';

export const noticeClasses: readonly NoticeClass[] = ['task', 'taskUpdate', 'comment', 'case', 'message'];

export function classOf(kind: NotificationKind): NoticeClass {
  if (kind === 'TaskProposed' || kind === 'TaskAssigned') return 'task';
  if (isTaskKind(kind)) return 'taskUpdate';
  if (kind === 'CaseComment') return 'comment';
  if (kind === 'CaseNew') return 'case';
  return 'message';
}

// One notification per class (a new count replaces the one on the shade).
const noticeIds: Record<NoticeClass, number> = { task: 8101, taskUpdate: 8102, comment: 8103, case: 8104, message: 8105 };

export interface NoticeDeps {
  notifier: LocalNotifier;
  settings: NoticeSettings;
  // The app is in front (the screen is on and the app is the one in use).
  inFront: () => boolean;
  // The open screen already lists rows of this class (the bell list; My tasks for the two task classes): the person sees them, no notification.
  onScreenFor: (cls: NoticeClass) => boolean;
  // The words: the title and the body of the notification for a class and a count, in the app's language now.
  words: (cls: NoticeClass, count: number) => { title: string; body: string };
  channelName: () => string;
  // A burst (a first publication, several comments) is one notification per class.
  pauseMs?: number;
  setTimer?: (handler: () => void, ms: number) => unknown;
  clearTimer?: (handle: unknown) => void;
}

const rememberedIds = 200;

export function createLocalNotices(deps: NoticeDeps) {
  const pauseMs = deps.pauseMs ?? 1500;
  const setTimer = deps.setTimer ?? ((handler, ms) => setTimeout(handler, ms));
  const clearTimer = deps.clearTimer ?? ((handle) => clearTimeout(handle as ReturnType<typeof setTimeout>));
  const shown = new Set<string>();
  let batch: NoticeClass[] = [];
  let timer: unknown = null;
  let permission: NoticePermission = 'prompt';
  // Rows counted per class since the person last came to the app: the notification says "3 new comments" and not "1" three times.
  const tally = new Map<NoticeClass, number>();

  async function refreshPermission(): Promise<NoticePermission> {
    permission = await deps.notifier.permission();
    return permission;
  }

  async function flush() {
    timer = null;
    const classes = batch;
    batch = [];
    if (!deps.settings.enabled.value || permission !== 'granted') return;
    const counts = new Map<NoticeClass, number>();
    for (const cls of classes) counts.set(cls, (counts.get(cls) ?? 0) + 1);
    for (const [cls, added] of counts) {
      // In front on the screen that lists these rows: the list and the badges are enough.
      if (deps.inFront() && deps.onScreenFor(cls)) continue;
      const total = (tally.get(cls) ?? 0) + added;
      tally.set(cls, total);
      const { title, body } = deps.words(cls, total);
      const notice: LocalNotice = { id: noticeIds[cls], title, body, channelName: deps.channelName() };
      try {
        await deps.notifier.show(notice);
      } catch {
        // The phone refused (the permission was taken away meanwhile): the in-app banner and badges stay.
      }
    }
  }

  return {
    // A new bell row came over the stream (id and kind only). The same row never shows twice.
    rowArrived(row: { id: string; kind: NotificationKind }): void {
      if (shown.has(row.id)) return;
      shown.add(row.id);
      if (shown.size > rememberedIds) shown.delete(shown.values().next().value as string);
      batch.push(classOf(row.kind));
      timer ??= setTimer(() => void flush(), pauseMs);
    },

    // The live stream is up. The first time, with the switch on and the app in front, the phone's permission question is asked (once; never at start-up, and a "no" is quiet).
    async streamUp(): Promise<void> {
      await deps.settings.ready;
      await refreshPermission();
      if (permission === 'prompt' && deps.settings.enabled.value && !deps.settings.asked() && deps.inFront()) {
        deps.settings.markAsked();
        permission = await deps.notifier.requestPermission();
      }
    },

    // The person asked for it in the settings: the question may be asked again (the phone decides whether it still shows it).
    async enableFromSettings(): Promise<NoticePermission> {
      await deps.settings.ready;
      await refreshPermission();
      if (permission === 'prompt') {
        deps.settings.markAsked();
        permission = await deps.notifier.requestPermission();
      }

      return permission;
    },

    currentPermission: () => permission,
    refreshPermission,

    // The person is back in the app: what was counted is seen, and the shade is emptied.
    async cameToFront(): Promise<void> {
      tally.clear();
      await deps.notifier.clear();
      await refreshPermission();
    },

    // Sign-out or unpair: nothing of the account stays.
    forget(): void {
      if (timer !== null) clearTimer(timer);
      timer = null;
      batch = [];
      tally.clear();
      shown.clear();
      void deps.notifier.clear();
    },

    // For tests.
    get pending() {
      return batch.length;
    },
  };
}

export type LocalNotices = ReturnType<typeof createLocalNotices>;
