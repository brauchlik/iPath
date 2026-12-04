import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { holdUploads } from './holdUploads';
import { dziZip } from './slides';

// C4b: "+ Folder" in the gallery's edit mode (mockup 22, items 7, 8 and 10): add a folder while a slide uploads, name it, Done,
// open it, upload into it, reorder inside it, remove an empty one; and the two small extras of CL1 (the New comments count in the
// New comments list, the link from the empty Drafts text to /drafts).
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });
test.setTimeout(4 * 60_000);

const png = (page: Page, name: string, color: string) =>
  page.evaluate(async ({ name, color }) => {
    const canvas = document.createElement('canvas');
    canvas.width = 64;
    canvas.height = 48;
    const g = canvas.getContext('2d')!;
    g.fillStyle = color;
    g.fillRect(0, 0, 64, 48);
    const blob = await new Promise<Blob>((resolve) => canvas.toBlob((b) => resolve(b!), 'image/png'));
    const bytes = new Uint8Array(await blob.arrayBuffer());
    return { name, mimeType: 'image/png', base64: btoa(String.fromCharCode(...bytes)) };
  }, { name, color }).then((file) => ({ name: file.name, mimeType: file.mimeType, buffer: Buffer.from(file.base64, 'base64') }));

interface Node { id: string; kind: string; title: string | null; image: { originalFileName: string } | null; file: { originalFileName: string } | null; children: Node[] }
const tree = (page: Page, caseId: string) =>
  page.evaluate(async (id) => ((await (await fetch(`/api/cases/${id}`)).json()) as { documents: Node[] }).documents, caseId);
const label = (node: Node) => node.title ?? node.image?.originalFileName ?? node.file?.originalFileName ?? node.id;

test('+ Folder: add while a slide uploads, name it, Done, open it, upload into it, reorder inside it', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c4b');
  const page = sender.page;
  const caseId = await ownPublishedCase(page, groupId, `Synthetic folder case ${Date.now()}`);
  await page.goto(`/cases/${caseId}`);
  await page.getByRole('button', { name: 'Add images' }).click();
  let uploader = page.getByTestId('add-images');
  await uploader.getByTestId('photos-input').setInputFiles([await png(page, 'a.png', '#c58fb0'), await png(page, 'b.png', '#8fb0c5')]);
  await expect(uploader.getByTestId('upload-item')).toHaveCount(2, { timeout: 60_000 });
  await expect(uploader.locator('progress')).toHaveCount(0, { timeout: 60_000 });

  // The title line has Upload, Folder and Done; a folder is added while a big slide is still going up (checklist item 8).
  const ghead = uploader.locator('.ghead');
  await expect(ghead.getByRole('button', { name: 'Folder' })).toBeVisible();
  const uploads = await holdUploads(page);
  await uploader.getByTestId('photos-input').setInputFiles([{ name: 'slide.dzi.zip', mimeType: 'application/zip', buffer: await dziZip(page, 3000, 2000) }]);
  await expect(uploader.locator('progress')).toHaveCount(1);
  await ghead.getByRole('button', { name: 'Folder' }).click();
  const name = uploader.getByTestId('folder-name');
  await expect(name).toBeFocused();
  await name.fill('Slides');
  await name.press('Enter');
  const tile = uploader.getByTestId('folder-tile').filter({ hasText: 'Slides' });
  await expect(tile).toBeVisible();
  await expect(uploader.getByTestId('upload-line')).toContainText('Folder "Slides" added');
  await expect(uploader.getByTestId('upload-item')).toHaveCount(3);
  // The folder tile sits after the files and is no drag handle.
  await expect(tile).not.toHaveClass(/movable/);
  await expect(tile.locator('.rm')).toHaveCount(1);
  if (process.env.IPATH_C4B_SHOTS) await page.screenshot({ path: `${process.env.IPATH_C4B_SHOTS}/edit-folder-1280.png` });

  // An empty second folder: Esc cancels the name, Enter keeps it, ✕ removes it with Undo.
  await ghead.getByRole('button', { name: 'Folder' }).click();
  await uploader.getByTestId('folder-name').fill('Cancelled');
  await uploader.getByTestId('folder-name').press('Escape');
  await expect(uploader.getByTestId('folder-tile')).toHaveCount(1);
  await ghead.getByRole('button', { name: 'Folder' }).click();
  await uploader.getByTestId('folder-name').fill('Temporary');
  await uploader.getByTestId('folder-name').press('Enter');
  const temporary = uploader.getByTestId('folder-tile').filter({ hasText: 'Temporary' });
  await expect(temporary).toBeVisible();
  await temporary.locator('.rm').click();
  await expect(uploader.getByTestId('undo-line')).toContainText('Temporary');
  await uploader.getByTestId('undo-delete').click();
  await expect(temporary).toBeVisible();
  await temporary.locator('.rm').click();

  // Done waits for the slide, the folder and the delete.
  await ghead.getByRole('button', { name: 'Done' }).click();
  uploads.release();
  await expect(page.getByTestId('add-images')).toHaveCount(0, { timeout: 60_000 });
  const root = await tree(page, caseId);
  expect(root.filter((n) => n.kind === 'Folder').map(label)).toEqual(['Slides']);
  expect(root.filter((n) => n.kind !== 'Folder')).toHaveLength(3);

  // Open the folder (after Done), upload into it, reorder inside it.
  await page.locator('a.ft', { hasText: 'Slides' }).click();
  await expect(page).toHaveURL(/folder=/);
  await page.getByRole('button', { name: 'Add images' }).click();
  uploader = page.getByTestId('add-images');
  await expect(uploader.getByRole('button', { name: 'Folder' })).toHaveCount(0);
  await uploader.getByTestId('photos-input').setInputFiles([await png(page, 'c.png', '#b0c58f'), await png(page, 'd.png', '#c5b08f')]);
  await expect(uploader.getByTestId('upload-item')).toHaveCount(2, { timeout: 60_000 });
  await expect(uploader.locator('progress')).toHaveCount(0, { timeout: 60_000 });
  const folderNode = async () => (await tree(page, caseId)).find((n) => n.kind === 'Folder')!;
  await expect.poll(async () => (await folderNode()).children.map(label)).toEqual(['c.png', 'd.png']);
  const first = uploader.getByTestId('upload-item').first();
  await first.focus();
  await page.keyboard.press('Space');
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('Space');
  await expect(uploader.getByTestId('upload-line')).toContainText('Order saved');
  await expect.poll(async () => (await folderNode()).children.map(label)).toEqual(['d.png', 'c.png']);
  await uploader.locator('.ghead').getByRole('button', { name: 'Done' }).click();
  await expect(page.getByTestId('add-images')).toHaveCount(0);
  expect((await tree(page, caseId)).filter((n) => n.kind !== 'Folder').map(label).slice(0, 2)).toEqual(['a.png', 'b.png']);

  // At the root again: a folder with files has no ✕.
  await page.goto(`/cases/${caseId}`);
  await page.getByRole('button', { name: 'Add images' }).click();
  const full = page.getByTestId('add-images').getByTestId('folder-tile').filter({ hasText: 'Slides' });
  await expect(full).toBeVisible();
  await expect(full.locator('.rm')).toHaveCount(0);
});

test('a non-editor cannot create a folder, upload into one or reorder in one (the API refuses)', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c4bo');
  const other = await newMember(browser, admin, 'c4bx');
  const caseId = await ownPublishedCase(sender.page, groupId, `Synthetic closed case ${Date.now()}`);
  const made = await sender.page.evaluate(async (id) => {
    const response = await fetch(`/api/cases/${id}/folders`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ title: 'Mine' }) });
    return { status: response.status, folder: (await response.json()) as { id: string } };
  }, caseId);
  expect(made.status).toBe(201);

  await other.page.goto(`/cases/${caseId}`);
  const answers = await other.page.evaluate(async ({ id, folder }) => {
    const json = { 'Content-Type': 'application/json' };
    const create = await fetch(`/api/cases/${id}/folders`, { method: 'POST', headers: json, body: JSON.stringify({ title: 'Theirs' }) });
    const reorder = await fetch(`/api/cases/${id}/folders/${folder}/order`, { method: 'PUT', headers: json, body: JSON.stringify({ imageIds: [] }) });
    const remove = await fetch(`/api/cases/${id}/folders/${folder}`, { method: 'DELETE' });
    return [create.status, reorder.status, remove.status];
  }, { id: caseId, folder: made.folder.id });
  expect(answers).toEqual([403, 403, 403]);
  await expect(other.page.getByRole('button', { name: 'Add images' })).toHaveCount(0);
  expect((await tree(sender.page, caseId)).map(label)).toEqual(['Mine']);
});

test('extras: the New comments list shows the count of new comments; the empty Drafts text links to /drafts', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c4bn');
  const reader = await newMember(browser, admin, 'c4br');
  const title = `Synthetic count case ${Date.now()}`;
  const caseId = await ownPublishedCase(sender.page, groupId, title);
  // The comments must come after the sender's recorded visit: wait for its answer, or a slow visit lands after the first comment.
  const visited = sender.page.waitForResponse((r) => r.url().endsWith(`/api/cases/${caseId}/visit`) && r.request().method() === 'POST');
  await sender.page.goto(`/cases/${caseId}`);
  expect((await visited).status()).toBe(204);
  await reader.page.goto(`/cases/${caseId}`);
  for (const text of ['First remark of the reader.', 'Second remark of the reader.']) {
    const status = await reader.page.evaluate(async ({ id, text }) => (await fetch(`/api/cases/${id}/comments`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text }) })).status, { id: caseId, text });
    expect(status).toBe(201);
  }

  await sender.page.goto('/my/new-comments');
  const row = sender.page.getByTestId('case-list').locator('.crow').filter({ hasText: title });
  await expect(row).toHaveCount(1);
  await expect(row.getByTestId('icon-comments')).toHaveAttribute('aria-label', '2 new comments since your last visit');
  await expect(row.locator('time.date')).toBeVisible();
  if (process.env.IPATH_C4B_SHOTS) await sender.page.screenshot({ path: `${process.env.IPATH_C4B_SHOTS}/new-comments-1280.png` });

  await sender.page.getByTestId('chip-drafts').click();
  await expect(sender.page.getByTestId('case-empty')).toBeVisible();
  await sender.page.getByTestId('drafts-link').click();
  await expect(sender.page).toHaveURL(/\/drafts$/);
  await expect(sender.page.getByRole('heading', { level: 1, name: 'My drafts & unpublished' })).toBeVisible();
});

test('review S6: Back while the uploader is open shows the level the uploads go to', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c4bk');
  const page = sender.page;
  const caseId = await ownPublishedCase(page, groupId, `Synthetic level case ${Date.now()}`);
  const status = await page.evaluate(async (id) => (await fetch(`/api/cases/${id}/folders`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ title: 'Inside' }) })).status, caseId);
  expect(status).toBe(201);
  await page.goto(`/cases/${caseId}`);
  await page.locator('a.ft', { hasText: 'Inside' }).click();
  await expect(page).toHaveURL(/folder=/);
  await page.getByRole('button', { name: 'Add images' }).click();
  const uploader = page.getByTestId('add-images');
  await expect(uploader).toBeVisible();
  await expect(uploader.getByTestId('folder-button')).toHaveCount(0);
  await page.goBack();
  await expect(page).not.toHaveURL(/folder=/);
  await expect(uploader.getByTestId('folder-button')).toBeVisible();
  await expect(uploader.getByTestId('folder-tile').filter({ hasText: 'Inside' })).toBeVisible();
});
