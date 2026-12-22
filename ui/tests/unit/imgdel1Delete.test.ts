// @vitest-environment jsdom
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import type { CaseImage } from '../../src/api/types';

// IMGDEL1: several images removed in a row on the "Add images" page. Each delete saves the case, so the server answers
// Conflict.Concurrency when two overlap: the mock does the same, and keeps the server's list.
let serverIds: string[] = [];
let running = 0;
const calls: string[] = [];
let refuse: Record<string, { status: number; code: string }> = {};
const removeCaseImage = vi.fn(async (_caseId: string, id: string) => {
  calls.push(id);
  if (running > 0) return { ok: false, status: 409, code: 'Conflict.Concurrency', errors: {} };
  running++;
  for (let i = 0; i < 3; i++) await Promise.resolve();
  running--;
  const no = refuse[id];
  if (no) return { ok: false, status: no.status, code: no.code, errors: {} };
  serverIds = serverIds.filter((other) => other !== id);
  return { ok: true, status: 204, data: undefined };
});
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  reorderCaseImages: vi.fn(),
  uploadCaseImage: vi.fn(),
  removeCaseImage: (...args: [string, string]) => removeCaseImage(...args),
  createCaseFolder: vi.fn(),
  removeCaseFolder: vi.fn(),
  removeCaseImageOnLeave: vi.fn(),
}));

const { default: ImageUploader } = await import('../../src/components/ImageUploader.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const image = (id: string) => ({ id, originalFileName: `${id}.png`, kind: 'Image', thumbnails: null }) as unknown as CaseImage;
const images = ref<CaseImage[]>([]);

function mountParent(ids: string[]) {
  serverIds = [...ids];
  images.value = ids.map(image);
  const root = document.createElement('div');
  document.body.append(root);
  const parent = defineComponent({ render: () => h(ImageUploader, { caseId: 'c-del', images: images.value, titleLine: true, onChanged: (changed: CaseImage[]) => { images.value = changed; } }) });
  const app = createApp(parent).use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } }));
  app.mount(root);
  mounted.push({ app, root });
  return root;
}

const flush = async () => {
  for (let i = 0; i < 30; i++) await nextTick();
};
const keys = (root: HTMLElement) => [...root.querySelectorAll<HTMLElement>('[data-testid="upload-item"]')].map((tile) => tile.dataset.key);
const rm = (root: HTMLElement, id: string) => root.querySelector<HTMLElement>(`[data-key="${id}"] .rm`)!.click();

beforeAll(() => {
  URL.createObjectURL = () => 'blob:test';
  URL.revokeObjectURL = () => undefined;
});

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  vi.useRealTimers();
  running = 0;
  calls.length = 0;
  refuse = {};
  removeCaseImage.mockClear();
});

describe('IMGDEL1: several deletes in a row', () => {
  it('threeInARow_AreSentOneAfterTheOther_AndTheScreenEqualsTheServer', async () => {
    vi.useFakeTimers();
    const root = mountParent(['a', 'b', 'c', 'd']);
    rm(root, 'a');
    rm(root, 'b');
    rm(root, 'c');
    await flush();
    vi.advanceTimersByTime(7000);
    await flush();
    expect(serverIds).toEqual(['d']);
    expect(keys(root)).toEqual(['d']);
    expect(calls).toEqual(['a', 'b', 'c']);
    expect(root.querySelector('[role="alert"]')).toBeNull();
  });

  it('removeEveryImage_TheLastOneKeepsItsUndoWindow', async () => {
    vi.useFakeTimers();
    const root = mountParent(['a', 'b']);
    rm(root, 'a');
    rm(root, 'b');
    await flush();
    expect(calls).toEqual(['a']);
    expect(root.querySelector('[data-testid="undo-delete"]')).not.toBeNull();
    vi.advanceTimersByTime(7000);
    await flush();
    expect(serverIds).toEqual([]);
    expect(keys(root)).toEqual([]);
  });

  it('aFailedDelete_StaysShown_WhenTheNextImageIsRemoved', async () => {
    vi.useFakeTimers();
    refuse = { b: { status: 403, code: 'Forbidden' } };
    const root = mountParent(['a', 'b', 'c']);
    rm(root, 'b');
    rm(root, 'a');
    await flush();
    rm(root, 'c');
    await flush();
    vi.advanceTimersByTime(7000);
    await flush();
    expect(keys(root).sort()).toEqual(['b']);
    expect(serverIds).toEqual(['b']);
    expect(root.querySelector('[data-testid="delete-failures"]')).not.toBeNull();
  });

  it('aReadThatWasTakenBeforeTheDelete_DoesNotBringTheTileBack', async () => {
    vi.useFakeTimers();
    const root = mountParent(['a', 'b']);
    rm(root, 'a');
    rm(root, 'b');
    await flush();
    vi.advanceTimersByTime(7000);
    await flush();
    images.value = [image('a'), image('b')]; // the case page reads the case again; the answer is older than the deletes
    await flush();
    expect(keys(root)).toEqual([]);
  });
});
