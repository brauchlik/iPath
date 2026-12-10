// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter, RouterView } from 'vue-router';
import en from '../../src/locales/en.json';
import { neighbourImage } from '../../src/rooms/roomToolbar';

// ROOMNAV1: previous / next image buttons in the room toolbar: the same handler as the thumbnail strip, disabled at the ends and for a follower, hidden for one image.
const images = (n: number) => Array.from({ length: n }, (_, i) => ({ id: `i${i}`, mode: 'image', title: `Image ${i}`, contentType: 'image/png', available: true }));
const snapshot = ref<unknown>(null);
const you = ref<unknown>(null);
const caseView = ref<unknown>(null);
const selectImage = vi.fn();

vi.mock('../../src/rooms/useRoom', () => ({
  useRoom: () => ({
    state: ref({ phase: 'live', snapshot: null, reason: null }), snapshot, you, caseView, candidates: ref([]), reconnecting: ref(false),
    open: vi.fn(), selectImage, sendView: vi.fn(), sendPointer: vi.fn(), leave: vi.fn(), take: vi.fn(), handOver: vi.fn(), switchTo: vi.fn(), endRoom: vi.fn(), invite: vi.fn(),
  }),
}));
vi.mock('../../src/rooms/useAudio', () => ({ useAudio: () => ({ notice: ref(null), active: ref(false), busy: ref(false), full: ref(false), onSignal: vi.fn(), onSnapshot: vi.fn(), stop: vi.fn(), dismiss: vi.fn(), join: vi.fn(), leave: vi.fn() }) }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: ref(null) }) }));
vi.mock('../../src/components/SlideViewer.vue', () => ({ default: { render: () => null } }));

const { default: RoomPage } = await import('../../src/pages/RoomPage.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
async function open(shown: string, count: number, presenter: boolean) {
  snapshot.value = { roomId: 'r1', version: 1, caseId: 'c1', imageId: shown, viewport: null, pointer: null, presentationEnded: false, ownerPresent: true, timeoutMinutes: 30, participants: [], audioAvailable: false, audioFull: false };
  you.value = { memberId: 'm', isOwner: presenter, isPresenter: presenter, isGuest: false };
  caseView.value = { caseId: 'c1', title: 'A case', images: images(count), comments: [] };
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
const prev = (root: HTMLElement) => root.querySelector<HTMLButtonElement>('[data-testid="room-image-previous"]');
const next = (root: HTMLElement) => root.querySelector<HTMLButtonElement>('[data-testid="room-image-next"]');

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  selectImage.mockClear();
});

describe('neighbourImage', () => {
  const list = [{ id: 'a' }, { id: 'b' }, { id: 'c' }];
  it.each([['b', -1, 'a'], ['b', 1, 'c'], ['a', -1, null], ['c', 1, null], ['x', 1, null], [null, 1, null]] as const)('neighbourImage_%s_%i_Is_%s', (shown, step, expected) => {
    expect(neighbourImage(list, shown, step)).toBe(expected);
  });
});

describe('ROOMNAV1: the room toolbar image buttons', () => {
  it('click_Presenter_PicksTheNeighbourLikeTheThumbnail', async () => {
    const root = await open('i1', 3, true);
    expect(prev(root)!.getAttribute('aria-label')).toBe('Previous image');
    expect(next(root)!.title).toBe('Next image (→)');
    next(root)!.click();
    prev(root)!.click();
    root.querySelectorAll<HTMLButtonElement>('.roomstrip button')[2]!.click();
    expect(selectImage.mock.calls).toEqual([['i2'], ['i0'], ['i2']]);
  });

  it('buttons_AtTheEnds_AreDisabledNotHidden', async () => {
    const first = await open('i0', 3, true);
    expect(prev(first)!.disabled).toBe(true);
    expect(next(first)!.disabled).toBe(false);
    const last = await open('i2', 3, true);
    expect(next(last)!.disabled).toBe(true);
  });

  it('buttons_ForAFollower_AreDisabledLikeTheThumbnails', async () => {
    const root = await open('i1', 3, false);
    expect(prev(root)!.disabled).toBe(true);
    expect(next(root)!.disabled).toBe(true);
    expect(root.querySelector<HTMLButtonElement>('.roomstrip button')!.disabled).toBe(true);
  });

  it('buttons_OneImage_AreHidden', async () => {
    const root = await open('i0', 1, true);
    expect(prev(root)).toBeNull();
    expect(next(root)).toBeNull();
  });

  it('arrowKeys_Presenter_PageOnceThroughTheSameHandler', async () => {
    const root = await open('i1', 3, true);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight' }));
    expect(selectImage).toHaveBeenCalledExactlyOnceWith('i2');
    expect(root).toBeTruthy();
  });

  it('arrowKeys_Follower_DoNothing', async () => {
    await open('i1', 3, false);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight' }));
    expect(selectImage).not.toHaveBeenCalled();
  });
});
