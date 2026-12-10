// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, ref } from 'vue';
import type { RoomSnapshot } from '../../src/api/rooms';

// AUDIO1 fix round (S1): joining the audio takes several steps (microphone, credentials, the server). If the page goes away, or the room ends, in the
// middle, whatever the join made so far must be let go and nothing may be announced. The real browser is not here: the microphone and the
// connection class are fakes; what is shown is the order of the steps and that the tracks are stopped.
const gate = <T>() => {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => { resolve = r; });
  return { promise, resolve };
};

const credentials = vi.fn();
const joinAudio = vi.fn();
const leaveAudio = vi.fn();
vi.mock('../../src/api/rooms', () => ({
  roomAudioCredentials: () => credentials(),
  joinRoomAudio: () => joinAudio(),
  leaveRoomAudio: () => leaveAudio(),
  sendRoomSignal: () => Promise.resolve({ ok: true, status: 204, data: undefined }),
}));

const { useAudio } = await import('../../src/rooms/useAudio');

const snapshot = ref({ audioAvailable: true, audioFull: false, audioOn: true, you: { memberId: 'me' }, participants: [] } as unknown as RoomSnapshot);
const ok = <T>(data: T) => ({ ok: true as const, status: 200, data });
let track: { stop: ReturnType<typeof vi.fn> };
let userMedia: ReturnType<typeof gate<MediaStream>>;

function mount() {
  let audio!: ReturnType<typeof useAudio>;
  const app = createApp(defineComponent({ setup() { audio = useAudio('room', snapshot); return () => h('div'); } }));
  app.mount(document.createElement('div'));
  return { audio, unmount: () => app.unmount() };
}

beforeEach(() => {
  credentials.mockReset();
  joinAudio.mockReset();
  leaveAudio.mockReset().mockResolvedValue({ ok: true, status: 204, data: undefined });
  track = { stop: vi.fn() };
  userMedia = gate<MediaStream>();
  const stream = { getTracks: () => [track], getAudioTracks: () => [track] } as unknown as MediaStream;
  vi.stubGlobal('RTCPeerConnection', class {});
  Object.defineProperty(navigator, 'mediaDevices', { configurable: true, value: { getUserMedia: () => userMedia.promise.then(() => stream) } });
});

afterEach(() => vi.unstubAllGlobals());

const settle = () => new Promise((r) => setTimeout(r, 0));

describe('useAudio join', () => {
  it('join_pageGoesWhileTheMicrophoneIsPending_stopsTheTracksAndAsksForNothingMore', async () => {
    const page = mount();
    const joining = page.audio.join();
    page.unmount();
    userMedia.resolve({} as MediaStream);
    await joining;

    expect(track.stop).toHaveBeenCalled();
    expect(credentials).not.toHaveBeenCalled();
    expect(joinAudio).not.toHaveBeenCalled();
    expect(page.audio.active.value).toBe(false);
  });

  it('join_pageGoesWhileTheCredentialsArePending_stopsTheTracksAndNeverAnnounces', async () => {
    const pending = gate<unknown>();
    credentials.mockReturnValue(pending.promise);
    const page = mount();
    const joining = page.audio.join();
    userMedia.resolve({} as MediaStream);
    await settle();
    page.unmount();
    pending.resolve(ok({ iceServers: [{ urls: ['stun:stun.example.org:3478'], username: null, credential: null }], expiresAt: null }));
    await joining;

    expect(track.stop).toHaveBeenCalled();
    expect(joinAudio).not.toHaveBeenCalled();
    expect(page.audio.active.value).toBe(false);
  });

  it('join_pageGoesWhileTheServerAnswers_stopsTheTracks_AndLeavesTheAudioAgain', async () => {
    const pending = gate<unknown>();
    credentials.mockResolvedValue(ok({ iceServers: [{ urls: ['stun:stun.example.org:3478'], username: null, credential: null }], expiresAt: null }));
    joinAudio.mockReturnValue(pending.promise);
    const page = mount();
    const joining = page.audio.join();
    userMedia.resolve({} as MediaStream);
    await settle();
    page.unmount();
    pending.resolve(ok({ peers: ['someone'] }));
    await joining;

    expect(track.stop).toHaveBeenCalled();
    expect(leaveAudio).toHaveBeenCalledTimes(1);
    expect(page.audio.active.value).toBe(false);
  });

  it('join_roomEndsWhileJoining_stop_letsGoOfWhatWasMade', async () => {
    const pending = gate<unknown>();
    credentials.mockReturnValue(pending.promise);
    const page = mount();
    const joining = page.audio.join();
    userMedia.resolve({} as MediaStream);
    await settle();
    page.audio.stop();
    pending.resolve(ok({ iceServers: [], expiresAt: null }));
    await joining;

    expect(track.stop).toHaveBeenCalled();
    expect(joinAudio).not.toHaveBeenCalled();
    expect(page.audio.busy.value).toBe(false);
  });

  it('join_undisturbed_isActive_andTheTracksStopOnUnmount', async () => {
    credentials.mockResolvedValue(ok({ iceServers: [{ urls: ['stun:stun.example.org:3478'], username: null, credential: null }], expiresAt: null }));
    joinAudio.mockResolvedValue(ok({ peers: [] }));
    const page = mount();
    const joining = page.audio.join();
    userMedia.resolve({} as MediaStream);
    await joining;

    expect(page.audio.active.value).toBe(true);
    expect(track.stop).not.toHaveBeenCalled();
    page.unmount();
    expect(track.stop).toHaveBeenCalled();
  });

  // AUDIO2: the owner switches the voice room off: my audio ends (microphone released) and the notice says why, not "connection lost".
  it('snapshot_voiceRoomSwitchedOff_endsMyAudio_withItsOwnNotice', async () => {
    credentials.mockResolvedValue(ok({ iceServers: [], expiresAt: null }));
    joinAudio.mockResolvedValue(ok({ peers: [] }));
    const page = mount();
    const joining = page.audio.join();
    userMedia.resolve({} as MediaStream);
    await joining;
    expect(page.audio.active.value).toBe(true);

    page.audio.onSnapshot({ ...snapshot.value, audioOn: false, participants: [{ id: 'me', inAudio: false }] } as unknown as RoomSnapshot);

    expect(page.audio.active.value).toBe(false);
    expect(track.stop).toHaveBeenCalled();
    expect(page.audio.notice.value).toEqual({ key: 'switchedOff' });
    page.unmount();
  });

  it('join_voiceRoomOff_asksForNoMicrophone', async () => {
    const page = mount();
    snapshot.value = { ...snapshot.value, audioOn: false };
    await page.audio.join();
    snapshot.value = { ...snapshot.value, audioOn: true };

    expect(credentials).not.toHaveBeenCalled();
    expect(track.stop).not.toHaveBeenCalled();
    expect(page.audio.active.value).toBe(false);
    page.unmount();
  });

  // AUDIO2 review U1: the owner switches the voice room off while the server answers our join. That snapshot came while we were not active yet,
  // so the join itself must see it: the microphone goes, nothing is connected, the notice says why.
  it('join_voiceRoomSwitchedOffWhileTheServerAnswers_stopsTheMicrophone_andConnectsNothing', async () => {
    const pending = gate<unknown>();
    credentials.mockResolvedValue(ok({ iceServers: [], expiresAt: null }));
    joinAudio.mockReturnValue(pending.promise);
    const page = mount();
    const joining = page.audio.join();
    userMedia.resolve({} as MediaStream);
    await settle();
    const off = { ...snapshot.value, audioOn: false };
    snapshot.value = off;
    page.audio.onSnapshot(off);
    pending.resolve(ok({ peers: ['someone'] }));
    await joining;
    snapshot.value = { ...snapshot.value, audioOn: true };

    expect(page.audio.active.value).toBe(false);
    expect(track.stop).toHaveBeenCalled();
    expect(page.audio.notice.value).toEqual({ key: 'switchedOff' });
    expect(page.audio.busy.value).toBe(false);
    page.unmount();
  });
});
