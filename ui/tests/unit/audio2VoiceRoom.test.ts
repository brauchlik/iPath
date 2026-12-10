// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, RouterView } from 'vue-router';
import en from '../../src/locales/en.json';
import { audioButtonState, toolbarFlags } from '../../src/rooms/roomToolbar';

// AUDIO2: the owner's voice-room switch and a clear "I am in the audio" button; the people list marks who is in the audio. The room and the audio are fakes.
const snapshot = ref<Record<string, unknown> | null>(null);
const you = ref<unknown>(null);
const active = ref(false);
const full = ref(false);
const switchAudio = vi.fn();

vi.mock('../../src/rooms/useRoom', () => ({
  useRoom: () => ({
    state: ref({ phase: 'live', snapshot: null, reason: null }), snapshot, you, caseView: ref(null), candidates: ref([]), reconnecting: ref(false),
    open: vi.fn(), selectImage: vi.fn(), sendView: vi.fn(), sendPointer: vi.fn(), leave: vi.fn(), take: vi.fn(), handOver: vi.fn(), switchTo: vi.fn(), endRoom: vi.fn(), invite: vi.fn(),
  }),
}));
vi.mock('../../src/rooms/useAudio', () => ({ useAudio: () => ({ notice: ref(null), active, busy: ref(false), full, onSignal: vi.fn(), onSnapshot: vi.fn(), stop: vi.fn(), dismiss: vi.fn(), join: vi.fn(), leave: vi.fn() }) }));
vi.mock('../../src/api/rooms', () => ({ switchRoomAudio: (...args: unknown[]) => switchAudio(...args) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: ref(null) }) }));
vi.mock('../../src/components/SlideViewer.vue', () => ({ default: { render: () => null } }));

const { default: RoomPage } = await import('../../src/pages/RoomPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
async function open({ owner = false, audioOn = false, inAudio = false, isFull = false, participants = [] as unknown[] } = {}) {
  active.value = inAudio;
  full.value = isFull;
  snapshot.value = {
    roomId: 'r1', version: 1, caseId: 'c1', imageId: null, viewport: null, pointer: null, presentationEnded: false, ownerPresent: true, timeoutMinutes: 30,
    participants, audioAvailable: true, audioFull: false, audioOn,
  };
  you.value = { memberId: 'm', isOwner: owner, isPresenter: owner, isGuest: false };
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/room/:roomId', component: RoomPage }, { path: '/:rest(.*)', component: { render: () => null } }] });
  await router.push('/room/r1');
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp({ render: () => h(RouterView) });
  app.use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: en as never } })).use(router).mount(root);
  mounted.push({ app, root });
  await router.isReady();
  await nextTick();
  return root;
}
const q = <T extends HTMLElement = HTMLElement>(root: HTMLElement, id: string) => root.querySelector<T>(`[data-testid="${id}"]`);

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  switchAudio.mockReset();
  full.value = false;
});

describe('audioButtonState', () => {
  it.each([
    [{ active: true, audioOn: true, full: true }, 'in'],
    [{ active: false, audioOn: true, full: false }, 'out'],
    [{ active: false, audioOn: false, full: false }, 'off'],
    [{ active: false, audioOn: true, full: true }, 'full'],
  ] as const)('audioButtonState_%j_Is_%s', (input, expected) => {
    expect(audioButtonState(input)).toBe(expected);
  });

  it('toolbarFlags_theVoiceRoomSwitch_isTheOwnersOnly_andOnlyWithAudio', () => {
    const base = { phase: 'live' as const, candidates: 0, comments: 0, audioAvailable: true };
    expect(toolbarFlags({ ...base, you: { memberId: 'm', isOwner: true, isPresenter: false, isGuest: false } }).audioSwitch).toBe(true);
    expect(toolbarFlags({ ...base, you: { memberId: 'm', isOwner: false, isPresenter: true, isGuest: true } }).audioSwitch).toBe(false);
    expect(toolbarFlags({ ...base, audioAvailable: false, you: { memberId: 'm', isOwner: true, isPresenter: false, isGuest: false } }).audioSwitch).toBe(false);
  });
});

describe('the audio button', () => {
  it('out_isAnOutlinedMicrophone_labelledJoinAudio_withNoChipAndNoDot', async () => {
    const root = await open({ audioOn: true });
    const button = q<HTMLButtonElement>(root, 'room-audio')!;
    expect(button.disabled).toBe(false);
    expect(button.dataset.state).toBe('out');
    expect(button.classList.contains('live')).toBe(false);
    expect(button.getAttribute('aria-label')).toBe('Join audio');
    expect(button.getAttribute('aria-pressed')).toBe('false');
    expect(q(root, 'room-audio-chip')).toBeNull();
    expect(button.querySelector('.rtdot')).toBeNull();
  });

  it('in_isFilledWithALiveDotAndTheTextInAudio_labelledPressToLeave', async () => {
    const root = await open({ audioOn: true, inAudio: true });
    const button = q<HTMLButtonElement>(root, 'room-audio')!;
    expect(button.dataset.state).toBe('in');
    expect(button.classList.contains('live')).toBe(true);
    expect(button.getAttribute('aria-label')).toBe('In audio. Press to leave');
    expect(button.getAttribute('title')).toBe('In audio. Press to leave');
    expect(button.getAttribute('aria-pressed')).toBe('true');
    expect(q(root, 'room-audio-chip')?.textContent).toBe('In audio');
    expect(button.querySelector('.rtdot')).not.toBeNull();
  });

  it('voiceRoomOff_othersSeeItDisabled_withTheHint', async () => {
    const root = await open({ audioOn: false });
    const button = q<HTMLButtonElement>(root, 'room-audio')!;
    expect(button.disabled).toBe(true);
    expect(button.dataset.state).toBe('off');
    expect(button.getAttribute('title')).toBe('The owner has not switched on the voice room');
    expect(q(root, 'room-audio-chip')?.textContent).toBe('Voice room off');
    expect(q(root, 'room-audio-off-band')?.textContent).toBe('The owner has not switched on the voice room');
    expect(q(root, 'room-audio-switch')).toBeNull();
  });

  it('full_isDisabled_withTheVisibleTextAudioIsFull', async () => {
    const root = await open({ audioOn: true, isFull: true });
    const button = q<HTMLButtonElement>(root, 'room-audio')!;
    expect(button.disabled).toBe(true);
    expect(button.dataset.state).toBe('full');
    expect(q(root, 'room-audio-chip')?.textContent).toBe('Audio is full');
    expect(q(root, 'room-audio-off-band')).toBeNull();
  });
});

describe('the owner switch', () => {
  it('owner_seesAnOffSwitch_andPressingItSwitchesTheVoiceRoomOn', async () => {
    switchAudio.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await open({ owner: true, audioOn: false });
    const toggle = q<HTMLButtonElement>(root, 'room-audio-switch')!;
    expect(toggle.getAttribute('role')).toBe('switch');
    expect(toggle.getAttribute('aria-checked')).toBe('false');
    expect(q(root, 'room-audio-switch-text')?.textContent).toBe('Voice room off');
    expect(toggle.classList.contains('live')).toBe(false);

    toggle.click();
    expect(switchAudio).toHaveBeenCalledWith('r1', true);
  });

  it('owner_withTheVoiceRoomOn_seesItOn_andPressingItSwitchesItOff', async () => {
    switchAudio.mockResolvedValue({ ok: true, status: 204, data: undefined });
    const root = await open({ owner: true, audioOn: true });
    const toggle = q<HTMLButtonElement>(root, 'room-audio-switch')!;
    expect(toggle.getAttribute('aria-checked')).toBe('true');
    expect(q(root, 'room-audio-switch-text')?.textContent).toBe('Voice room on');
    expect(q<HTMLButtonElement>(root, 'room-audio')!.disabled).toBe(false);

    toggle.click();
    expect(switchAudio).toHaveBeenCalledWith('r1', false);
  });
});

describe('the owner switch failing', () => {
  it('aRefusedSwitch_showsTheOwnerANotice', async () => {
    switchAudio.mockResolvedValue({ ok: false, status: 429, code: null, errors: {} });
    const root = await open({ owner: true, audioOn: false });
    expect(q(root, 'room-audio-switch-failed')).toBeNull();
    q<HTMLButtonElement>(root, 'room-audio-switch')!.click();
    await Promise.resolve();
    await nextTick();
    await nextTick();
    expect(q(root, 'room-audio-switch-failed')?.textContent).toContain('The voice room could not be switched');
  });
});

describe('the people list', () => {
  it('marksEachPersonInTheAudio_withAMicrophone', async () => {
    const people = [
      { id: 'm', name: 'Me', guestNo: null, isOwner: false, isPresenter: false, inAudio: true },
      { id: 'a', name: 'Ann', guestNo: null, isOwner: true, isPresenter: true, inAudio: false },
      { id: 'g', name: null, guestNo: 1, isOwner: false, isPresenter: false, inAudio: true },
    ];
    const root = await open({ audioOn: true, inAudio: true, participants: people });
    q<HTMLButtonElement>(root, 'room-members')!.click();
    await nextTick();
    const rows = [...q(root, 'room-participants')!.querySelectorAll('li')];
    expect(rows.map((r) => r.querySelector('[data-testid="room-in-audio"]') !== null)).toEqual([true, false, true]);
    expect(rows[0]?.querySelector('[data-testid="room-in-audio"]')?.getAttribute('aria-label')).toBe('In audio');
  });
});
