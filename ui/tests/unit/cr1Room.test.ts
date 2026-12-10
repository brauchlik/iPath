import { describe, expect, it } from 'vitest';
import type { RoomSnapshot } from '../../src/api/rooms';
import { applyEnd, applySnapshot, createSyncSender, initialRoomState, roomSlideSource, type SyncTimers } from '../../src/rooms/roomState';

const snap = (version: number, over: Partial<RoomSnapshot> = {}): RoomSnapshot => ({
  roomId: 'r1', version, caseId: 'c1', imageId: null, viewport: null, pointer: null, presentationEnded: false, ownerPresent: true, timeoutMinutes: 30,
  you: { memberId: 'm', isOwner: false, isPresenter: false, isGuest: false }, participants: [], audioAvailable: false, audioFull: false, audioOn: false, ...over,
});

describe('the room state', () => {
  it('applySnapshot_FirstOne_MakesTheRoomLive', () => {
    expect(applySnapshot(initialRoomState(), snap(1)).phase).toBe('live');
  });

  it('applySnapshot_OlderVersion_IsDropped', () => {
    const live = applySnapshot(initialRoomState(), snap(5));
    expect(applySnapshot(live, snap(4))).toBe(live);
  });

  it('applySnapshot_PresentationEnded_IsTheEndedPhase', () => {
    expect(applySnapshot(initialRoomState(), snap(2, { presentationEnded: true, caseId: null })).phase).toBe('ended');
  });

  it('applySnapshot_AfterTheRoomClosed_ChangesNothing', () => {
    const closed = applyEnd(applySnapshot(initialRoomState(), snap(1)), 'closed', '{"reason":"expired"}');
    expect(applySnapshot(closed, snap(9))).toBe(closed);
    expect(closed).toMatchObject({ phase: 'closed', reason: 'expired' });
  });

  it('applyEnd_Replaced_ChangesNothing', () => {
    const live = applySnapshot(initialRoomState(), snap(1));
    expect(applyEnd(live, 'left', '{"reason":"replaced"}')).toBe(live);
  });

  it('applyEnd_Removed_IsLeft', () => {
    expect(applyEnd(applySnapshot(initialRoomState(), snap(1)), 'left', '{"reason":"removed"}').phase).toBe('left');
  });
});

describe('the room files', () => {
  it.each([
    [{ id: 'f', mode: 'image', title: null, contentType: 'image/png', available: true }, '/api/rooms/r1/media/images/f'],
    [{ id: 'f', mode: 'image', title: null, contentType: 'image/bmp', available: true }, '/api/rooms/r1/media/images/f/thumbnails/large'],
    [{ id: 'f', mode: 'dzi', title: null, contentType: 'application/zip', available: true }, '/api/rooms/r1/media/files/f/dzi'],
    [{ id: 'f', mode: 'thumbnail', title: null, contentType: 'image/tiff', available: true }, '/api/rooms/r1/media/images/f/thumbnails/large'],
  ] as const)('roomSlideSource_%j_readsThroughTheRoom', (image, url) => {
    expect(roomSlideSource('r1', { ...image })?.url).toBe(url);
    expect(roomSlideSource('r1', { ...image })?.url).not.toMatch(/^\/api\/(images|files|cases)/);
  });

  it('roomSlideSource_NotAvailable_IsNothing', () => {
    expect(roomSlideSource('r1', { id: 'f', mode: 'image', title: null, contentType: 'image/png', available: false })).toBeNull();
  });
});

describe('the sync sender', () => {
  function clock() {
    let now = 0;
    const timers: { at: number; run: () => void }[] = [];
    const t: SyncTimers = { now: () => now, setTimer: (run, ms) => { const h = { at: now + ms, run }; timers.push(h); return h; }, clearTimer: (h) => { timers.splice(timers.indexOf(h as never), 1); } };
    return { t, advance: async (ms: number) => { now += ms; for (const h of timers.filter((x) => x.at <= now)) { timers.splice(timers.indexOf(h), 1); h.run(); await Promise.resolve(); await Promise.resolve(); } } };
  }

  it('push_ManyMovesInOneInterval_AreMergedIntoOneRequest', async () => {
    const { t, advance } = clock();
    const sent: unknown[] = [];
    const sender = createSyncSender(async (b) => { sent.push(b); return 204; }, 100, t);
    sender.push({ viewport: { x: 1, y: 1, zoom: 1 } });
    await advance(0);
    sender.push({ viewport: { x: 2, y: 2, zoom: 2 } });
    sender.push({ pointer: { x: 3, y: 3, visible: true } });
    await advance(100);
    expect(sent).toEqual([{ viewport: { x: 1, y: 1, zoom: 1 } }, { viewport: { x: 2, y: 2, zoom: 2 }, pointer: { x: 3, y: 3, visible: true } }]);
  });

  it('push_A429_WaitsLongerBeforeTheNext', async () => {
    const { t, advance } = clock();
    const sent: unknown[] = [];
    const sender = createSyncSender(async (b) => { sent.push(b); return sent.length === 1 ? 429 : 204; }, 100, t);
    sender.push({ imageId: 'a' });
    await advance(0);
    sender.push({ imageId: 'b' });
    await advance(100);
    expect(sent).toHaveLength(1);
    await advance(100);
    expect(sent).toHaveLength(2);
  });

  it('cancel_DropsWhatWaits', async () => {
    const { t, advance } = clock();
    const sent: unknown[] = [];
    const sender = createSyncSender(async (b) => { sent.push(b); return 204; }, 100, t);
    sender.push({ imageId: 'a' });
    sender.cancel();
    await advance(500);
    expect(sent).toEqual([]);
  });
});
