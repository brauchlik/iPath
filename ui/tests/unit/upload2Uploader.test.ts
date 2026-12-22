// @vitest-environment jsdom
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import type { CaseImage } from '../../src/api/types';

const uploadCaseImage = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  reorderCaseImages: vi.fn(),
  uploadCaseImage: (...args: unknown[]) => uploadCaseImage(...args) as unknown,
  removeCaseImage: vi.fn(),
  createCaseFolder: vi.fn(),
  removeCaseFolder: vi.fn(),
  removeCaseImageOnLeave: vi.fn(),
}));

const { default: ImageUploader } = await import('../../src/components/ImageUploader.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const image = (id: string) => ({ id, originalFileName: `${id}.png`, kind: 'Image', thumbnails: null }) as unknown as CaseImage;
const images = ref<CaseImage[]>([]);

// A parent like the wizard: what the uploader reports through `changed` comes back to it as the `images` prop; like the case page, a re-read replaces the list.
function mountParent(ids: string[]) {
  images.value = ids.map(image);
  const root = document.createElement('div');
  document.body.append(root);
  const parent = defineComponent({ render: () => h(ImageUploader, { caseId: 'c-up2', images: images.value, onChanged: (changed: CaseImage[]) => { images.value = changed; } }) });
  createApp(parent).use(createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } })).mount(root);
  mounted.push({ app: undefined as unknown as App, root });
  return root;
}

const flush = async () => {
  for (let i = 0; i < 6; i++) await nextTick();
};
const count = (root: HTMLElement) => root.querySelectorAll('[data-testid="upload-item"]').length;

async function addFile(root: HTMLElement, name: string) {
  const input = root.querySelector<HTMLInputElement>('[data-testid="photos-input"]')!;
  Object.defineProperty(input, 'files', { value: [new File(['x'], name)], configurable: true });
  input.dispatchEvent(new Event('change'));
  await flush();
}

beforeAll(() => {
  URL.createObjectURL = () => 'blob:test';
  URL.revokeObjectURL = () => undefined;
});

afterEach(() => {
  for (const { root } of mounted.splice(0)) root.remove();
  vi.resetAllMocks();
});

describe('ImageUploader: the list that comes back as props', () => {
  it('ownUpload_ComesBackAsProps_OneTile_AndAStaleReadDoesNotDropIt', async () => {
    uploadCaseImage.mockResolvedValue({ ok: true, status: 201, data: image('x') });
    const root = mountParent(['a']);
    expect(count(root)).toBe(1);

    await addFile(root, 'x.png');
    expect(images.value.map((i) => i.id)).toEqual(['a', 'x']);
    expect(count(root)).toBe(2);

    images.value = [image('a'), image('x')]; // a re-read that includes it (the case page after its own live event)
    await flush();
    expect(count(root)).toBe(2);

    images.value = [image('a')]; // a re-read that was taken before the upload finished and arrives late
    await flush();
    expect(count(root)).toBe(2);
  });

  it('fileFromElsewhere_JoinsOnce_AndGoesWhenTheServerListDropsIt', async () => {
    const root = mountParent(['a']);

    images.value = [image('a'), image('z')];
    await flush();
    expect(count(root)).toBe(2);
    images.value = [image('a'), image('z')];
    await flush();
    expect(count(root)).toBe(2);

    images.value = [image('a')];
    await flush();
    expect(count(root)).toBe(1);
  });
});
