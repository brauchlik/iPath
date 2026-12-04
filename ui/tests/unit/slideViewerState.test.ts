// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';

// MOB7 fix round: the state of the viewer (loading, ready, failed) with a stand-in for OpenSeadragon that raises its events by hand. A tile or an open of
// the picture before must not count, and a single failing tile must not fail a slide whose other tiles arrive.
type Handler = (event: Record<string, unknown>) => void;
interface Fake { handlers: Map<string, Handler>; item: object | null; opened: object[] }
const fake: Fake = { handlers: new Map(), item: null, opened: [] };

vi.mock('openseadragon', () => {
  const viewer = {
    addHandler: (name: string, handler: Handler) => fake.handlers.set(name, handler),
    addOnceHandler: () => undefined,
    open: () => {
      fake.item = { name: `image-${fake.opened.length + 1}`, getContentSize: () => ({ x: 100, y: 100 }) };
      fake.opened.push(fake.item);
    },
    close: () => {
      fake.item = null;
    },
    destroy: () => undefined,
    world: { getItemAt: () => fake.item },
    viewport: null,
    element: document.createElement('div'),
  };
  const OpenSeadragon = Object.assign(() => viewer, { Point: class {}, Placement: { TOP_LEFT: 0 }, DziTileSource: class {} });
  return { default: OpenSeadragon };
});

const { default: SlideViewer } = await import('../../src/components/SlideViewer.vue');

const raise = (name: string, event: Record<string, unknown> = {}) => fake.handlers.get(name)?.(event);
const flush = async () => {
  for (let i = 0; i < 6; i++) await nextTick();
};
let root: HTMLElement;
let app: App;
const source = ref({ kind: 'image' as const, url: '/api/images/a' });
const state = () => root.querySelector('[data-testid="slide-viewer"]')?.getAttribute('data-state');

beforeEach(async () => {
  fake.handlers = new Map();
  fake.item = null;
  fake.opened = [];
  source.value = { kind: 'image', url: '/api/images/a' };
  vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback) => {
    callback(0);
    return 0;
  });
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en as Record<string, string>) } });
  root = document.createElement('div');
  document.body.append(root);
  app = createApp(defineComponent({ render: () => h(SlideViewer, { source: source.value, label: 'A slide' }) }));
  app.use(i18n).mount(root);
  await flush();
});

afterEach(() => {
  app.unmount();
  root.remove();
  vi.unstubAllGlobals();
});

describe('SlideViewer state', () => {
  it('tileFailsOnceThenOthersLoad_TheSlideIsShown', async () => {
    raise('open');
    const image = fake.item;
    raise('tile-load-failed', { tiledImage: image });
    await flush();
    expect(state(), 'a failing tile before any is shown says the picture may not come').toBe('failed');
    raise('tile-loaded', { tiledImage: image });
    await flush();
    expect(state()).toBe('ready');
    expect(root.querySelector('[data-testid="viewer-failed"]')).toBeNull();
  });

  it('aTileFailsAfterTheSlideIsShown_NothingChanges', async () => {
    raise('open');
    raise('tile-loaded', { tiledImage: fake.item });
    await flush();
    raise('tile-load-failed', { tiledImage: fake.item });
    await flush();
    expect(state()).toBe('ready');
  });

  it('aLateFailureOfThePreviousPicture_DoesNotFailTheNewOne', async () => {
    raise('open');
    const previous = fake.item;
    source.value = { kind: 'image', url: '/api/images/b' };
    await flush();
    raise('open');
    expect(fake.item).not.toBe(previous);
    raise('tile-load-failed', { tiledImage: previous });
    await flush();
    expect(state(), 'the old picture\'s tile does not fail the new one').toBe('loading');
    raise('tile-loaded', { tiledImage: previous });
    await flush();
    expect(state(), 'the old picture\'s tile does not show the new one').toBe('loading');
    raise('tile-loaded', { tiledImage: fake.item });
    await flush();
    expect(state()).toBe('ready');
  });

  it('theFileThatCannotBeOpened_StaysFailedEvenWhenATileArrives', async () => {
    raise('open');
    raise('open-failed');
    raise('tile-loaded', { tiledImage: fake.item });
    await flush();
    expect(state()).toBe('failed');
  });

  it('theLoadingStatus_LivesInARegionThatWasThereBeforeTheTextChanged_AndGoesWhenShown', async () => {
    const region = () => root.querySelector<HTMLElement>('[data-testid="viewer-status"]');
    const first = region();
    expect(first, 'the live region exists').not.toBeNull();
    expect(first?.getAttribute('role')).toBe('status');
    expect(first?.getAttribute('aria-live')).toBe('polite');
    expect(first?.textContent, 'the text of the loading state is in it').toBe('Loading the picture…');
    // A step to another picture changes the text of the same element (it is not created again), and showing the picture empties it.
    raise('open');
    raise('tile-loaded', { tiledImage: fake.item });
    await flush();
    expect(region()).toBe(first);
    expect(first?.textContent).toBe('');
    source.value = { kind: 'image', url: '/api/images/b' };
    await flush();
    expect(region()).toBe(first);
    expect(first?.textContent).toBe('Loading the picture…');
    // The ring itself says nothing (no second announcement).
    expect(root.querySelector('[data-testid="viewer-loading"]')?.textContent?.trim()).toBe('');
  });
});
