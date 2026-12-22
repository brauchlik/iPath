// @vitest-environment jsdom
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import type { CaseImage } from '../../src/api/types';

const reorderCaseImages = vi.fn();
const uploadCaseImage = vi.fn();
const removeCaseImage = vi.fn();
const createCaseFolder = vi.fn();
const removeCaseFolder = vi.fn();
vi.mock('../../src/api/content', () => ({
  getCaseTitleSuggestion: () => Promise.resolve({ ok: true, status: 200, data: '' }),
  getBodySiteQualifiers: () => Promise.resolve({ ok: true, status: 200, data: [] }),
  reorderCaseImages: (...args: unknown[]) => reorderCaseImages(...args) as unknown,
  uploadCaseImage: (...args: unknown[]) => uploadCaseImage(...args) as unknown,
  removeCaseImage: (...args: unknown[]) => removeCaseImage(...args) as unknown,
  removeCaseImageOnLeave: () => undefined,
  createCaseFolder: (...args: unknown[]) => createCaseFolder(...args) as unknown,
  removeCaseFolder: (...args: unknown[]) => removeCaseFolder(...args) as unknown,
}));

const { default: ImageUploader } = await import('../../src/components/ImageUploader.vue');

const mounted: { app: App; root: HTMLElement }[] = [];
const image = (id: string) => ({ id, originalFileName: `${id}.png`, kind: 'Image', thumbnails: null });
const ok = { ok: true, status: 204, data: undefined };
const folder = (id: string, itemCount = 0) => ({ id, title: `Folder ${id}`, itemCount });

function mountUploader(ids: string[], props: Record<string, unknown> = {}, emits: Record<string, () => void> = {}) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: {} } });
  const app = createApp({ render: () => h(ImageUploader, { caseId: 'c-c4b', images: ids.map(image) as unknown as CaseImage[], titleLine: true, ...props, ...emits }) });
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  return root;
}

const flush = async () => {
  for (let i = 0; i < 8; i++) await nextTick();
};
const folderTiles = (root: HTMLElement) => [...root.querySelectorAll<HTMLElement>('[data-testid="folder-tile"]')];
const nameField = (root: HTMLElement) => root.querySelector<HTMLInputElement>('[data-testid="folder-name"]');
const click = async (el: Element | null) => {
  (el as HTMLElement).click();
  await flush();
};
async function typeName(root: HTMLElement, text: string, key: 'Enter' | 'Escape' | 'blur') {
  const input = nameField(root)!;
  input.value = text;
  input.dispatchEvent(new Event('input'));
  if (key === 'blur') input.dispatchEvent(new FocusEvent('blur'));
  else input.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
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

describe('+ Folder', () => {
  it('addFolder_NameAndEnter_CreatesItAtTheEndAfterTheFiles', async () => {
    createCaseFolder.mockResolvedValue({ ok: true, status: 201, data: { id: 'f-new', title: 'Slides' } });
    const root = mountUploader(['a', 'b']);
    await click(root.querySelector('[data-testid="folder-button"]'));
    expect(nameField(root)).not.toBeNull();
    await typeName(root, '  Slides  ', 'Enter');
    expect(createCaseFolder).toHaveBeenCalledExactlyOnceWith('c-c4b', 'Slides');
    expect(nameField(root)).toBeNull();
    expect(folderTiles(root)).toHaveLength(1);
    expect(folderTiles(root)[0]!.textContent).toContain('Slides');
    const kids = [...root.querySelectorAll('.sgrid > li')];
    expect(kids.map((li) => li.getAttribute('data-testid'))).toEqual(['upload-item', 'upload-item', 'folder-tile']);
    expect(root.querySelector('[data-testid="upload-line"]')!.textContent).toContain('shell.upload.folderAdded');
  });

  it('addFolder_EnterThenBlur_CreatesOnlyOnce', async () => {
    createCaseFolder.mockResolvedValue({ ok: true, status: 201, data: { id: 'f-new', title: 'Once' } });
    const root = mountUploader([]);
    await click(root.querySelector('[data-testid="folder-button"]'));
    const input = nameField(root)!;
    input.value = 'Once';
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    input.dispatchEvent(new FocusEvent('blur'));
    await flush();
    expect(createCaseFolder).toHaveBeenCalledTimes(1);
  });

  it('addFolder_EscapeOrAnEmptyName_SendsNothingAndLeavesNoTile', async () => {
    const root = mountUploader(['a']);
    await click(root.querySelector('[data-testid="folder-button"]'));
    await typeName(root, 'Draft name', 'Escape');
    expect(folderTiles(root)).toHaveLength(0);
    await click(root.querySelector('[data-testid="folder-button"]'));
    await typeName(root, '   ', 'blur');
    expect(folderTiles(root)).toHaveLength(0);
    expect(createCaseFolder).not.toHaveBeenCalled();
  });

  it('addFolder_Refused_RemovesTheTileAndShowsTheReason', async () => {
    createCaseFolder.mockResolvedValue({ ok: false, status: 403, code: 'Authorization.Forbidden', errors: {} });
    const root = mountUploader(['a']);
    await click(root.querySelector('[data-testid="folder-button"]'));
    await typeName(root, 'Nope', 'Enter');
    expect(folderTiles(root)).toHaveLength(0);
    expect(root.querySelector('.note.bad')!.textContent).toContain('error.Authorization.Forbidden');
  });

  it('addFolder_ConcurrencyConflictWithAnUpload_IsRetried', async () => {
    createCaseFolder
      .mockResolvedValueOnce({ ok: false, status: 409, code: 'Conflict.Concurrency', errors: {} })
      .mockResolvedValueOnce({ ok: true, status: 201, data: { id: 'f-new', title: 'Retry' } });
    const root = mountUploader(['a']);
    await click(root.querySelector('[data-testid="folder-button"]'));
    await typeName(root, 'Retry', 'Enter');
    expect(createCaseFolder).toHaveBeenCalledTimes(2);
    expect(folderTiles(root)).toHaveLength(1);
  });

  it('done_WhileTheFolderIsBeingCreated_WaitsForIt', async () => {
    let finishCreate: (value: unknown) => void = () => undefined;
    createCaseFolder.mockReturnValue(new Promise((resolve) => { finishCreate = resolve; }));
    const done = vi.fn();
    const root = mountUploader(['a'], {}, { onDone: done });
    await click(root.querySelector('[data-testid="folder-button"]'));
    await typeName(root, 'Slow', 'Enter');
    await click(root.querySelector('.gbtn.pri'));
    expect(done).not.toHaveBeenCalled();
    finishCreate({ ok: true, status: 201, data: { id: 'f-slow', title: 'Slow' } });
    await flush();
    expect(done).toHaveBeenCalledTimes(1);
  });

  it('reorder_WithFolderTiles_SendsOnlyTheFilesAndFoldersStayAfterThem', async () => {
    reorderCaseImages.mockResolvedValue(ok);
    const root = mountUploader(['a', 'b', 'c'], { folders: [folder('f1', 2), folder('f2')] });
    root.querySelector<HTMLElement>('[data-key="a"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true }));
    await flush();
    root.querySelector<HTMLElement>('[data-key="a"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true, cancelable: true }));
    await flush();
    root.querySelector<HTMLElement>('[data-key="a"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true }));
    await flush();
    expect(reorderCaseImages).toHaveBeenCalledExactlyOnceWith('c-c4b', ['b', 'a', 'c'], null);
    expect([...root.querySelectorAll('.sgrid > li')].map((li) => li.getAttribute('data-testid'))).toEqual(['upload-item', 'upload-item', 'upload-item', 'folder-tile', 'folder-tile']);
  });
});

describe('folder level', () => {
  it('insideAFolder_NoFolderButton_UploadAndOrderGoToThatFolder', async () => {
    reorderCaseImages.mockResolvedValue(ok);
    uploadCaseImage.mockResolvedValue({ ok: true, status: 201, data: image('n') });
    const root = mountUploader(['a', 'b'], { folderId: 'f-open' });
    expect(root.querySelector('[data-testid="folder-button"]')).toBeNull();
    const input = root.querySelector<HTMLInputElement>('[data-testid="photos-input"]')!;
    Object.defineProperty(input, 'files', { value: [new File(['x'], 'n.png')], configurable: true });
    input.dispatchEvent(new Event('change'));
    await flush();
    expect(uploadCaseImage).toHaveBeenCalledWith('c-c4b', expect.any(File), expect.any(Function), 'f-open');
    root.querySelector<HTMLElement>('[data-key="b"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true }));
    await flush();
    root.querySelector<HTMLElement>('[data-key="b"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true, cancelable: true }));
    await flush();
    root.querySelector<HTMLElement>('[data-key="b"]')!.dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true, cancelable: true }));
    await flush();
    expect(reorderCaseImages).toHaveBeenCalledWith('c-c4b', ['b', 'a', 'n'], 'f-open');
  });

  it('atTheRoot_UploadAndOrderGoToTheRoot', async () => {
    uploadCaseImage.mockResolvedValue({ ok: true, status: 201, data: image('n') });
    const root = mountUploader(['a']);
    const input = root.querySelector<HTMLInputElement>('[data-testid="photos-input"]')!;
    Object.defineProperty(input, 'files', { value: [new File(['x'], 'n.png')], configurable: true });
    input.dispatchEvent(new Event('change'));
    await flush();
    expect(uploadCaseImage).toHaveBeenCalledWith('c-c4b', expect.any(File), expect.any(Function), null);
  });
});

describe('folder delete with undo', () => {
  it('remove_FolderWithFiles_HasNoCross', async () => {
    const root = mountUploader([], { folders: [folder('f1', 3), folder('f2', 0)] });
    const tiles = folderTiles(root);
    expect(tiles[0]!.querySelector('.rm')).toBeNull();
    expect(tiles[1]!.querySelector('.rm')).not.toBeNull();
  });

  it('remove_Undo_BringsTheFolderBackAndSendsNothing', async () => {
    vi.useFakeTimers();
    const root = mountUploader([], { folders: [folder('f1'), folder('f2')] });
    await click(folderTiles(root)[0]!.querySelector('.rm'));
    expect(folderTiles(root)).toHaveLength(1);
    expect(root.querySelector('[data-testid="undo-line"]')).not.toBeNull();
    await click(root.querySelector('[data-testid="undo-delete"]'));
    expect(folderTiles(root).map((tile) => tile.textContent)).toEqual([expect.stringContaining('Folder f1'), expect.stringContaining('Folder f2')]);
    vi.advanceTimersByTime(10_000);
    expect(removeCaseFolder).not.toHaveBeenCalled();
  });

  it('remove_WithoutUndo_SendsTheDeleteWhenTheWindowEnds', async () => {
    vi.useFakeTimers();
    removeCaseFolder.mockResolvedValue(ok);
    const root = mountUploader([], { folders: [folder('f1')] });
    await click(folderTiles(root)[0]!.querySelector('.rm'));
    expect(removeCaseFolder).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(6100);
    expect(removeCaseFolder).toHaveBeenCalledExactlyOnceWith('c-c4b', 'f1');
    expect(folderTiles(root)).toHaveLength(0);
  });

  it('remove_RefusedBecauseItHoldsFiles_PutsTheTileBackWithTheReason', async () => {
    vi.useFakeTimers();
    removeCaseFolder.mockResolvedValue({ ok: false, status: 409, code: 'Folder.NotEmpty', errors: {} });
    const root = mountUploader([], { folders: [folder('f1'), folder('f2')] });
    await click(folderTiles(root)[0]!.querySelector('.rm'));
    await vi.advanceTimersByTimeAsync(6100);
    expect(folderTiles(root)).toHaveLength(2);
    expect(root.querySelector('.note.bad')!.textContent).toContain('error.Folder.NotEmpty');
  });

  it('done_WhileAFolderDeleteWaits_SendsItFirst', async () => {
    vi.useFakeTimers();
    removeCaseFolder.mockResolvedValue(ok);
    const done = vi.fn();
    const root = mountUploader([], { folders: [folder('f1')] }, { onDone: done });
    await click(folderTiles(root)[0]!.querySelector('.rm'));
    await click(root.querySelector('.gbtn.pri'));
    expect(removeCaseFolder).toHaveBeenCalledExactlyOnceWith('c-c4b', 'f1');
    expect(done).toHaveBeenCalledTimes(1);
  });
});

describe('fix round 1', () => {
  it('folderHint_ShownWithFolderTilesOnly', async () => {
    const without = mountUploader(['a']);
    expect(without.querySelector('[data-testid="folder-hint"]')).toBeNull();
    const withFolders = mountUploader(['a'], { folders: [folder('f1')] });
    expect(withFolders.querySelector('[data-testid="folder-hint"]')!.textContent).toContain('shell.upload.folderHint');
  });
});
