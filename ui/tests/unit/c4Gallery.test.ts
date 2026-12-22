// @vitest-environment jsdom
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import type { CaseImage } from '../../src/api/types';

const reorderCaseImages = vi.fn();
const uploadCaseImage = vi.fn();
const removeCaseImage = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  reorderCaseImages: (...args: unknown[]) => reorderCaseImages(...args) as unknown,
  uploadCaseImage: (...args: unknown[]) => uploadCaseImage(...args) as unknown,
  removeCaseImage: (...args: unknown[]) => removeCaseImage(...args) as unknown,
}));

const { default: ImageUploader } = await import('../../src/components/ImageUploader.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const image = (id: string) => ({ id, originalFileName: `${id}.png`, kind: 'Image', thumbnails: null });
const ok = { ok: true, status: 204, data: undefined };

function mountUploader(ids: string[], props: Record<string, unknown> = {}) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } });
  const app = createApp({ render: () => h(ImageUploader, { caseId: 'c-c4', images: ids.map(image) as unknown as CaseImage[], titleLine: true, ...props }) });
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  return root;
}

const flush = async () => {
  for (let i = 0; i < 6; i++) await nextTick();
};
const tiles = (root: HTMLElement) => [...root.querySelectorAll<HTMLElement>('[data-testid="upload-item"]')];
const order = (root: HTMLElement) => tiles(root).map((tile) => tile.dataset.key);
const key = async (root: HTMLElement, id: string, name: string) => {
  root.querySelector<HTMLElement>(`[data-key="${id}"]`)!.dispatchEvent(new KeyboardEvent('keydown', { key: name, bubbles: true, cancelable: true }));
  await flush();
};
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
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  vi.useRealTimers();
  vi.resetAllMocks();
});

describe('gallery keyboard moves', () => {
  it('keyboard_PickUpMoveDrop_SavesTheNewOrderOnce', async () => {
    reorderCaseImages.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b', 'c']);
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    expect(order(root)).toEqual(['b', 'a', 'c']);
    expect(reorderCaseImages).not.toHaveBeenCalled();
    await key(root, 'a', ' ');
    expect(reorderCaseImages).toHaveBeenCalledExactlyOnceWith('c-c4', ['b', 'a', 'c'], null);
    expect(root.querySelector('[data-testid="upload-line"]')!.textContent).toContain('shell.upload.orderSaved');
  });

  it('keyboard_Escape_PutsTheImageBackAndSavesNothing', async () => {
    const root = mountUploader(['a', 'b', 'c']);
    await key(root, 'b', ' ');
    await key(root, 'b', 'ArrowLeft');
    expect(order(root)).toEqual(['b', 'a', 'c']);
    await key(root, 'b', 'Escape');
    expect(order(root)).toEqual(['a', 'b', 'c']);
    expect(reorderCaseImages).not.toHaveBeenCalled();
  });

  it('keyboard_ArrowPastTheEnd_StaysPut', async () => {
    const root = mountUploader(['a', 'b']);
    await key(root, 'b', ' ');
    await key(root, 'b', 'ArrowRight');
    expect(order(root)).toEqual(['a', 'b']);
  });

  it('coverLabel_FollowsTheFirstImage', async () => {
    reorderCaseImages.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b']);
    const cover = () => root.querySelector('.cover')!.closest('li')!.dataset.key;
    expect(cover()).toBe('a');
    await key(root, 'b', ' ');
    await key(root, 'b', 'ArrowLeft');
    await key(root, 'b', ' ');
    expect(cover()).toBe('b');
  });
});

describe('gallery order saving', () => {
  it('move_WhileASaveIsInFlight_SendsTheLatestOrderAfterwards', async () => {
    let first: (value: unknown) => void = () => undefined;
    reorderCaseImages.mockReturnValueOnce(new Promise((resolve) => { first = resolve; })).mockResolvedValue(ok);
    const root = mountUploader(['a', 'b', 'c']);
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    await key(root, 'a', ' ');
    await key(root, 'c', ' ');
    await key(root, 'c', 'ArrowLeft');
    await key(root, 'c', ' ');
    expect(reorderCaseImages).toHaveBeenCalledTimes(1);
    first(ok);
    await flush();
    expect(reorderCaseImages).toHaveBeenCalledTimes(2);
    expect(reorderCaseImages).toHaveBeenLastCalledWith('c-c4', ['b', 'c', 'a'], null);
  });

  it('move_WhileAnUploadRuns_DoesNotWaitAndNeverSendsThePlaceholder', async () => {
    reorderCaseImages.mockResolvedValue(ok);
    uploadCaseImage.mockReturnValue(new Promise(() => undefined));
    const root = mountUploader(['a', 'b']);
    await addFile(root, 'new.png');
    expect(tiles(root)).toHaveLength(3);
    expect(root.querySelector('progress')).not.toBeNull();
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    await key(root, 'a', 'ArrowRight');
    expect(order(root).slice(0, 2)).toEqual(['b', 'a']);
    await key(root, 'a', ' ');
    expect(reorderCaseImages).toHaveBeenCalledExactlyOnceWith('c-c4', ['b', 'a'], null);
  });

  it('move_ConflictBecauseAnUploadLanded_WaitsForTheUploadThenSendsAgain', async () => {
    let landed: (value: unknown) => void = () => undefined;
    uploadCaseImage.mockReturnValue(new Promise((resolve) => { landed = resolve; }));
    reorderCaseImages
      .mockResolvedValueOnce({ ok: false, status: 409, code: 'Case.ImagesChanged', errors: {} })
      .mockResolvedValue(ok);
    const root = mountUploader(['a', 'b']);
    await addFile(root, 'new.png');
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    await key(root, 'a', ' ');
    expect(reorderCaseImages).toHaveBeenCalledTimes(1);
    landed({ ok: true, status: 201, data: image('d') });
    await flush();
    expect(reorderCaseImages).toHaveBeenCalledTimes(2);
    expect(reorderCaseImages).toHaveBeenLastCalledWith('c-c4', ['b', 'a', 'd'], null);
  });

  it('move_UploadFinishesWhileTheRequestIsInFlight_ConflictIsRetriedWithTheNewSet', async () => {
    let landed: (value: unknown) => void = () => undefined;
    let answer: (value: unknown) => void = () => undefined;
    uploadCaseImage.mockReturnValue(new Promise((resolve) => { landed = resolve; }));
    reorderCaseImages.mockReturnValueOnce(new Promise((resolve) => { answer = resolve; })).mockResolvedValue(ok);
    const root = mountUploader(['a', 'b']);
    await addFile(root, 'new.png');
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    await key(root, 'a', ' ');
    landed({ ok: true, status: 201, data: image('d') });
    await flush();
    answer({ ok: false, status: 409, code: 'Case.ImagesChanged', errors: {} });
    await flush();
    expect(reorderCaseImages).toHaveBeenLastCalledWith('c-c4', ['b', 'a', 'd'], null);
    expect(root.querySelector('[role="alert"]')).toBeNull();
  });

  it('move_ConcurrencyConflictWhileNothingUploads_IsRetriedOnce', async () => {
    reorderCaseImages
      .mockResolvedValueOnce({ ok: false, status: 409, code: 'Conflict.Concurrency', errors: {} })
      .mockResolvedValue(ok);
    const root = mountUploader(['a', 'b']);
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    await key(root, 'a', ' ');
    expect(reorderCaseImages).toHaveBeenCalledTimes(2);
    expect(root.querySelector('[role="alert"]')).toBeNull();
  });

  it('move_RefusedByTheServer_RestoresTheLastConfirmedOrder', async () => {
    reorderCaseImages.mockResolvedValue({ ok: false, status: 403, code: 'Forbidden', errors: {} });
    const root = mountUploader(['a', 'b', 'c']);
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    await key(root, 'a', ' ');
    expect(order(root)).toEqual(['a', 'b', 'c']);
    expect(root.querySelector('[role="alert"]')).not.toBeNull();
  });
});

describe('gallery delete with undo', () => {
  const rm = (root: HTMLElement, id: string) => root.querySelector<HTMLElement>(`[data-key="${id}"] .rm`)!.click();

  it('remove_Undo_BringsTheTileBackAndSendsNothing', async () => {
    vi.useFakeTimers();
    const root = mountUploader(['a', 'b', 'c']);
    rm(root, 'b');
    await flush();
    expect(order(root)).toEqual(['a', 'c']);
    root.querySelector<HTMLElement>('[data-testid="undo-delete"]')!.click();
    await flush();
    expect(order(root)).toEqual(['a', 'b', 'c']);
    vi.advanceTimersByTime(10_000);
    expect(removeCaseImage).not.toHaveBeenCalled();
  });

  it('remove_WithoutUndo_SendsTheDeleteWhenTheWindowEnds', async () => {
    vi.useFakeTimers();
    removeCaseImage.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b']);
    rm(root, 'b');
    await flush();
    expect(removeCaseImage).not.toHaveBeenCalled();
    vi.advanceTimersByTime(7000);
    await flush();
    expect(removeCaseImage).toHaveBeenCalledExactlyOnceWith('c-c4', 'b');
    expect(root.querySelector('[data-testid="undo-delete"]')).toBeNull();
  });

  it('remove_SecondDelete_SendsTheFirstAtOnce', async () => {
    vi.useFakeTimers();
    removeCaseImage.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b', 'c']);
    rm(root, 'a');
    rm(root, 'b');
    await flush();
    expect(removeCaseImage).toHaveBeenCalledExactlyOnceWith('c-c4', 'a');
  });

  it('move_WhileADeleteWaits_KeepsTheDeletedFileInTheOrderSent', async () => {
    vi.useFakeTimers();
    reorderCaseImages.mockResolvedValue(ok);
    removeCaseImage.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b', 'c']);
    rm(root, 'b');
    await flush();
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    await key(root, 'a', ' ');
    expect(reorderCaseImages).toHaveBeenCalledExactlyOnceWith('c-c4', ['c', 'a', 'b'], null);
  });

  it('remove_Refused_PutsTheTileBack', async () => {
    vi.useFakeTimers();
    removeCaseImage.mockResolvedValue({ ok: false, status: 403, code: 'Forbidden', errors: {} });
    const root = mountUploader(['a', 'b']);
    rm(root, 'a');
    vi.advanceTimersByTime(7000);
    await flush();
    expect(order(root)).toEqual(['a', 'b']);
  });
});

describe('fix round 1', () => {
  const rm = (root: HTMLElement, id: string) => root.querySelector<HTMLElement>(`[data-key="${id}"] .rm`)!.click();
  const pick = async (root: HTMLElement, id: string, arrow: string) => {
    await key(root, id, ' ');
    await key(root, id, arrow);
    await key(root, id, ' ');
  };

  it('undo_AfterAnOrderWasSavedWithTheFileLast_SavesTheOrderAgainWithTheFileInPlace', async () => {
    vi.useFakeTimers();
    removeCaseImage.mockResolvedValue(ok);
    reorderCaseImages.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b', 'c']);
    rm(root, 'a');
    await flush();
    await pick(root, 'b', 'ArrowRight');
    expect(reorderCaseImages).toHaveBeenLastCalledWith('c-c4', ['c', 'b', 'a'], null);
    root.querySelector<HTMLElement>('[data-testid="undo-delete"]')!.click();
    await flush();
    expect(order(root)).toEqual(['a', 'c', 'b']);
    expect(reorderCaseImages).toHaveBeenLastCalledWith('c-c4', ['a', 'c', 'b'], null);
  });

  it('undo_WithoutAnySaveInBetween_SavesNothing', async () => {
    vi.useFakeTimers();
    removeCaseImage.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b']);
    rm(root, 'a');
    await flush();
    root.querySelector<HTMLElement>('[data-testid="undo-delete"]')!.click();
    await flush();
    expect(reorderCaseImages).not.toHaveBeenCalled();
  });

  it('remove_ConcurrencyConflictWithAnOrderSave_IsRetriedAndTheTileStaysGone', async () => {
    vi.useFakeTimers();
    removeCaseImage
      .mockResolvedValueOnce({ ok: false, status: 409, code: 'Conflict.Concurrency', errors: {} })
      .mockResolvedValue(ok);
    const root = mountUploader(['a', 'b']);
    rm(root, 'a');
    vi.advanceTimersByTime(7000);
    await flush();
    expect(removeCaseImage).toHaveBeenCalledTimes(2);
    expect(order(root)).toEqual(['b']);
    expect(root.querySelector('[role="alert"]')).toBeNull();
  });

  it('remove_RefusedAfterAnOrderSave_PutsTheTileBackAndSavesTheOrderAgain', async () => {
    vi.useFakeTimers();
    reorderCaseImages.mockResolvedValue(ok);
    removeCaseImage.mockResolvedValue({ ok: false, status: 403, code: 'Forbidden', errors: {} });
    const root = mountUploader(['a', 'b', 'c']);
    rm(root, 'a');
    await flush();
    await pick(root, 'b', 'ArrowRight');
    vi.advanceTimersByTime(7000);
    await flush();
    expect(order(root)).toEqual(['a', 'c', 'b']);
    expect(reorderCaseImages).toHaveBeenLastCalledWith('c-c4', ['a', 'c', 'b'], null);
  });

  it('unmount_WhileADeleteWaits_SendsTheDelete', async () => {
    vi.useFakeTimers();
    removeCaseImage.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b']);
    rm(root, 'a');
    const { app } = mounted.pop()!;
    app.unmount();
    root.remove();
    expect(removeCaseImage).toHaveBeenCalledExactlyOnceWith('c-c4', 'a');
  });

  it('done_WhileADeleteWaits_SendsItFirstAndThenSaysDone', async () => {
    vi.useFakeTimers();
    removeCaseImage.mockResolvedValue(ok);
    const done = vi.fn();
    const root = mountUploader(['a', 'b'], { onDone: done });
    rm(root, 'a');
    [...root.querySelectorAll<HTMLButtonElement>('.ghead button')].find((b) => b.textContent?.includes('shell.caseActions.done'))!.click();
    await flush();
    await flush();
    expect(removeCaseImage).toHaveBeenCalledExactlyOnceWith('c-c4', 'a');
    expect(done).toHaveBeenCalledTimes(1);
  });

  it('changed_WhileADeleteWaits_StillListsTheFileTheServerHolds', async () => {
    vi.useFakeTimers();
    removeCaseImage.mockResolvedValue(ok);
    reorderCaseImages.mockResolvedValue(ok);
    const changed = vi.fn();
    const root = mountUploader(['a', 'b', 'c'], { onChanged: changed });
    rm(root, 'a');
    await flush();
    await pick(root, 'b', 'ArrowRight');
    const ids = (changed.mock.lastCall![0] as { id: string }[]).map((i) => i.id).sort();
    expect(ids).toEqual(['a', 'b', 'c']);
  });

  it('keyboard_AnUploadFinishesWhilePickedUp_CancelsThePick', async () => {
    let landed: (value: unknown) => void = () => undefined;
    uploadCaseImage.mockReturnValue(new Promise((resolve) => { landed = resolve; }));
    const root = mountUploader(['a', 'b']);
    await addFile(root, 'new.png');
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    landed({ ok: true, status: 201, data: image('d') });
    await flush();
    expect(order(root).slice(0, 2)).toEqual(['a', 'b']);
    expect(tiles(root)).toHaveLength(3);
    await key(root, 'a', ' ');
    expect(reorderCaseImages).not.toHaveBeenCalled();
  });

  it('keyboard_SpaceOnAnotherTile_DropsThePickedTileWhereItIs', async () => {
    reorderCaseImages.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b', 'c']);
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    await key(root, 'c', ' ');
    expect(reorderCaseImages).toHaveBeenCalledExactlyOnceWith('c-c4', ['b', 'a', 'c'], null);
  });

  it('keyboard_FocusMovesToAnotherTile_CancelsThePick', async () => {
    const root = mountUploader(['a', 'b', 'c']);
    await key(root, 'a', ' ');
    await key(root, 'a', 'ArrowRight');
    const other = root.querySelector<HTMLElement>('[data-key="c"]')!;
    root.querySelector<HTMLElement>('[data-key="a"]')!.dispatchEvent(new FocusEvent('focusout', { relatedTarget: other, bubbles: true }));
    await flush();
    expect(order(root)).toEqual(['a', 'b', 'c']);
  });
});
