import { describe, expect, it, vi } from 'vitest';
import { classOf, createLocalNotices, type NoticeClass } from '../../src/notices/localNotices';
import { createNoticeSettings } from '../../src/notices/settings';
import type { LocalNotice, LocalNotifier, NoticePermission } from '../../src/platform/types';
import { memorySecureStorage } from '../../src/platform/web';

const flushMicrotasks = () => new Promise((resolve) => setTimeout(resolve, 0));

async function setup(options: { permission?: NoticePermission; answer?: NoticePermission; inFront?: boolean; screen?: (cls: NoticeClass) => boolean; enabled?: boolean } = {}) {
  const shown: LocalNotice[] = [];
  const state = { permission: options.permission ?? 'prompt', requests: 0, clears: 0, inFront: options.inFront ?? true };
  const notifier: LocalNotifier = {
    permission: () => Promise.resolve(state.permission),
    requestPermission: () => {
      state.requests += 1;
      state.permission = options.answer ?? 'granted';
      return Promise.resolve(state.permission);
    },
    show: (notice) => {
      shown.push(notice);
      return Promise.resolve();
    },
    clear: () => {
      state.clears += 1;
      return Promise.resolve();
    },
    onTap: () => () => {},
  };
  const storage = memorySecureStorage();
  const settings = createNoticeSettings(storage);
  await settings.ready;
  if (options.enabled === false) settings.setEnabled(false);
  const timers: (() => void)[] = [];
  const notices = createLocalNotices({
    notifier,
    settings,
    inFront: () => state.inFront,
    onScreenFor: options.screen ?? (() => false),
    words: (cls, count) => ({ title: 'iPath', body: `${cls}:${count}` }),
    channelName: () => 'channel',
    setTimer: (handler) => timers.push(handler),
    clearTimer: () => {},
  });
  const flush = async () => {
    for (const timer of timers.splice(0)) timer();
    await new Promise((resolve) => setTimeout(resolve, 0));
  };
  return { notices, shown, state, settings, storage, flush };
}

describe('local notices: kinds', () => {
  it('classOf_MapsEveryKindToAKindOfNotice', () => {
    expect(classOf('TaskProposed')).toBe('task');
    expect(classOf('TaskAssigned')).toBe('task');
    expect(classOf('TaskDeclined')).toBe('taskUpdate');
    expect(classOf('TaskUnassigned')).toBe('taskUpdate');
    expect(classOf('CaseComment')).toBe('comment');
    expect(classOf('CaseNew')).toBe('case');
    expect(classOf('Message')).toBe('message');
  });
});

describe('local notices: permission', () => {
  it('streamUp_FirstTime_AsksOnceWithTheSwitchOn_NotAgain', async () => {
    const t = await setup();
    await t.notices.streamUp();
    await t.notices.streamUp();
    expect(t.state.requests).toBe(1);
    await flushMicrotasks();
    expect(await t.storage.get('notices.asked')).toBe('1');
    expect(t.notices.currentPermission()).toBe('granted');
  });

  it('streamUp_SwitchOff_OrAppNotInFront_DoesNotAsk', async () => {
    const off = await setup({ enabled: false });
    await off.notices.streamUp();
    const behind = await setup({ inFront: false });
    await behind.notices.streamUp();
    expect(off.state.requests + behind.state.requests).toBe(0);
  });

  it('streamUp_Denied_IsQuiet_NothingIsShownAfterwards', async () => {
    const t = await setup({ answer: 'denied' });
    await t.notices.streamUp();
    t.notices.rowArrived({ id: 'a', kind: 'TaskProposed' });
    await t.flush();
    expect(t.state.requests).toBe(1);
    expect(t.shown).toHaveLength(0);
  });

  it('streamUp_AlreadyGranted_NeverAsks', async () => {
    const t = await setup({ permission: 'granted' });
    await t.notices.streamUp();
    expect(t.state.requests).toBe(0);
  });

  it('enableFromSettings_AsksWhenNeverAsked_AndReturnsTheAnswer', async () => {
    const t = await setup({ answer: 'denied' });
    expect(await t.notices.enableFromSettings()).toBe('denied');
    expect(t.state.requests).toBe(1);
  });
});

describe('local notices: showing', () => {
  async function granted(options: Parameters<typeof setup>[0] = {}) {
    const t = await setup({ permission: 'granted', ...options });
    await t.notices.streamUp();
    return t;
  }

  it('rowArrived_ShowsKindAndCountOnly_AfterTheBurstPause', async () => {
    const t = await granted();
    t.notices.rowArrived({ id: '1', kind: 'CaseComment' });
    t.notices.rowArrived({ id: '2', kind: 'CaseComment' });
    t.notices.rowArrived({ id: '3', kind: 'TaskProposed' });
    expect(t.shown).toHaveLength(0);
    await t.flush();
    expect(t.shown.map((n) => n.body).sort()).toEqual(['comment:2', 'task:1']);
    expect(t.shown.every((n) => n.title === 'iPath' && n.channelName === 'channel')).toBe(true);
  });

  it('rowArrived_TheSameRowTwice_ShowsOnce', async () => {
    const t = await granted();
    t.notices.rowArrived({ id: 'same', kind: 'CaseNew' });
    await t.flush();
    t.notices.rowArrived({ id: 'same', kind: 'CaseNew' });
    await t.flush();
    expect(t.shown).toHaveLength(1);
  });

  it('rowArrived_LaterRows_ReplaceTheNoticeWithTheRunningCount', async () => {
    const t = await granted();
    t.notices.rowArrived({ id: 'a', kind: 'CaseComment' });
    await t.flush();
    t.notices.rowArrived({ id: 'b', kind: 'CaseComment' });
    await t.flush();
    expect(t.shown.map((n) => n.body)).toEqual(['comment:1', 'comment:2']);
    expect(new Set(t.shown.map((n) => n.id)).size).toBe(1);
    await t.notices.cameToFront();
    t.notices.rowArrived({ id: 'c', kind: 'CaseComment' });
    await t.flush();
    expect(t.shown.at(-1)?.body).toBe('comment:1');
    expect(t.state.clears).toBe(1);
  });

  it('rowArrived_InFrontOnTheListingScreen_ShowsNothing_ElsewhereItDoes', async () => {
    const t = await granted({ screen: (cls) => cls === 'task' });
    t.notices.rowArrived({ id: 'a', kind: 'TaskProposed' });
    t.notices.rowArrived({ id: 'b', kind: 'CaseNew' });
    await t.flush();
    expect(t.shown.map((n) => n.body)).toEqual(['case:1']);
    t.state.inFront = false;
    t.notices.rowArrived({ id: 'c', kind: 'TaskProposed' });
    await t.flush();
    expect(t.shown.map((n) => n.body)).toEqual(['case:1', 'task:1']);
  });

  it('rowArrived_SwitchOff_ShowsNothing', async () => {
    const t = await granted({ enabled: false });
    t.notices.rowArrived({ id: 'a', kind: 'TaskProposed' });
    await t.flush();
    expect(t.shown).toHaveLength(0);
  });

  it('forget_DropsWhatWaits', async () => {
    const t = await granted();
    t.notices.rowArrived({ id: 'a', kind: 'TaskProposed' });
    t.notices.forget();
    await t.flush();
    expect(t.shown).toHaveLength(0);
    expect(t.notices.pending).toBe(0);
  });

  it('show_ARefusalOfThePhone_IsSwallowed', async () => {
    const t = await granted();
    const failing = vi.spyOn(t.shown, 'push').mockImplementation(() => {
      throw new Error('refused');
    });
    t.notices.rowArrived({ id: 'a', kind: 'TaskProposed' });
    await expect(t.flush()).resolves.toBeUndefined();
    failing.mockRestore();
  });
});

describe('notice settings', () => {
  it('createNoticeSettings_OnByDefault_RemembersTheSwitchAndTheQuestion', async () => {
    const storage = memorySecureStorage();
    const first = createNoticeSettings(storage);
    await first.ready;
    expect(first.enabled.value).toBe(true);
    expect(first.asked()).toBe(false);
    first.setEnabled(false);
    first.markAsked();
    await flushMicrotasks();
    const second = createNoticeSettings(storage);
    await second.ready;
    expect(second.enabled.value).toBe(false);
    expect(second.asked()).toBe(true);
  });

  it('createNoticeSettings_StorageThatThrows_StillWorksForTheSession', async () => {
    const broken = { get: () => Promise.reject(new Error('no')), set: () => Promise.reject(new Error('no')), remove: () => Promise.reject(new Error('no')) };
    const settings = createNoticeSettings(broken);
    await settings.ready;
    settings.setEnabled(false);
    expect(settings.enabled.value).toBe(false);
    expect(settings.asked()).toBe(false);
  });
});
