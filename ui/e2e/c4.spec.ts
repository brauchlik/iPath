import { expect, test, type Locator, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { wizardToImages } from './helpers';
import { holdUploads } from './holdUploads';
import { dziZip } from './slides';

// C4: the gallery in edit mode (mockup 22): drag and drop, Esc, keyboard, order while uploading, ✕ with Undo, the wizard's
// uploader, the download-original footer, the Liste icon, Fullscreen in the image view and "Unpublish" in German.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });
test.setTimeout(4 * 60_000);

const note = { name: 'lab-notes.txt', mimeType: 'text/plain', buffer: Buffer.from('Synthetic notes of the lab.') };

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

const rootOrder = (page: Page, caseId: string) =>
  page.evaluate(async (id) => {
    const details = (await (await fetch(`/api/cases/${id}`)).json()) as { documents: { id: string; image: { originalFileName: string } | null; file?: { originalFileName: string } | null }[] };
    return details.documents.map((d) => (d.image ?? d.file)?.originalFileName ?? d.id);
  }, caseId);

async function drag(page: Page, from: Locator, to: Locator, release = true) {
  const a = (await from.boundingBox())!;
  const b = (await to.boundingBox())!;
  await page.mouse.move(a.x + a.width / 2, a.y + a.height / 2);
  await page.mouse.down();
  await page.mouse.move(a.x + a.width / 2 + 12, a.y + a.height / 2 + 4, { steps: 4 });
  await page.mouse.move(b.x + b.width * 0.7, b.y + b.height / 2, { steps: 12 });
  if (release) await page.mouse.up();
}

async function caseWithFiles(page: Page, groupId: string, files: { name: string; mimeType: string; buffer: Buffer }[]) {
  const caseId = await ownPublishedCase(page, groupId, `Synthetic gallery case ${Date.now()}`);
  await page.goto(`/cases/${caseId}`);
  await page.getByRole('button', { name: 'Add images' }).click();
  const uploader = page.getByTestId('add-images');
  await uploader.getByTestId('photos-input').setInputFiles(files);
  await expect(uploader.getByTestId('upload-item')).toHaveCount(files.length, { timeout: 60_000 });
  await expect(uploader.locator('progress')).toHaveCount(0, { timeout: 60_000 });
  return { caseId, uploader };
}

test('edit mode: drag, Esc, drop saves, keyboard, order while uploading', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c4a');
  const page = sender.page;
  const { caseId, uploader } = await caseWithFiles(page, groupId, [
    await png(page, 'a.png', '#c58fb0'), await png(page, 'b.png', '#8fb0c5'), await png(page, 'c.png', '#b0c58f'), note,
  ]);
  const items = uploader.getByTestId('upload-item');
  const names = () => items.evaluateAll((els) => els.map((e) => e.getAttribute('aria-label')?.replace(/^Image \d+: /, '')));
  await expect.poll(() => rootOrder(page, caseId)).toEqual(['a.png', 'b.png', 'c.png', 'lab-notes.txt']);

  // Title line (right-aligned buttons) and the hint.
  const ghead = uploader.locator('.ghead');
  await expect(ghead.getByRole('button', { name: 'Upload' })).toBeVisible();
  await expect(ghead.getByRole('button', { name: 'Done' })).toBeVisible();
  await expect(uploader.locator('[data-move]')).toHaveCount(0);
  await page.screenshot({ path: process.env.IPATH_C4_SHOTS ? `${process.env.IPATH_C4_SHOTS}/edit-mode-1280.png` : undefined });

  // Hand cursor; dragging lifts the tile, a dashed slot shows the target; Esc puts it back and saves nothing.
  await expect(items.nth(0)).toHaveCSS('cursor', 'grab');
  await drag(page, items.nth(0), items.nth(2), false);
  await expect(page.locator('.stile.slot')).toHaveCount(1);
  await expect(page.locator('.stile.lifted')).toHaveCount(1);
  await page.keyboard.press('Escape');
  await expect(page.locator('.stile.slot')).toHaveCount(0);
  await expect(page.locator('.stile.lifted')).toHaveCount(0);
  expect(await names()).toEqual(['a.png', 'b.png', 'c.png', 'lab-notes.txt']);
  expect(await rootOrder(page, caseId)).toEqual(['a.png', 'b.png', 'c.png', 'lab-notes.txt']);
  await page.mouse.up();

  // A drop outside the gallery puts it back too.
  await drag(page, items.nth(0), items.nth(2), false);
  await page.mouse.move(640, 5, { steps: 6 });
  await page.mouse.up();
  expect(await names()).toEqual(['a.png', 'b.png', 'c.png', 'lab-notes.txt']);

  // Drop saves at once: "Order saved", the cover label moves with the first place.
  await drag(page, items.nth(0), items.nth(2));
  await expect(page.getByTestId('upload-line')).toContainText('Order saved');
  await expect.poll(() => rootOrder(page, caseId)).toEqual(['b.png', 'c.png', 'a.png', 'lab-notes.txt']);
  await expect(items.nth(0).locator('.cover')).toBeVisible();
  await expect(uploader.locator('.cover')).toHaveCount(1);

  // Keyboard: Space picks up, ← moves, Space drops.
  await items.nth(2).focus();
  await page.keyboard.press('Space');
  await page.keyboard.press('ArrowLeft');
  await page.keyboard.press('ArrowLeft');
  await page.keyboard.press('Space');
  await expect.poll(() => rootOrder(page, caseId)).toEqual(['a.png', 'b.png', 'c.png', 'lab-notes.txt']);

  // Sorting while a file uploads: nothing waits, nothing is refused.
  const uploads = await holdUploads(page);
  await uploader.getByTestId('photos-input').setInputFiles([{ name: 'slide.dzi.zip', mimeType: 'application/zip', buffer: await dziZip(page, 3000, 2000) }]);
  await expect(uploader.locator('progress')).toHaveCount(1);
  await drag(page, items.nth(0), items.nth(1));
  await expect(uploader.getByRole('alert')).toHaveCount(0);
  uploads.release();
  await expect(uploader.locator('progress')).toHaveCount(0, { timeout: 60_000 });
  await expect(uploader.getByRole('alert')).toHaveCount(0);
  await expect.poll(() => rootOrder(page, caseId)).toEqual(['b.png', 'a.png', 'c.png', 'lab-notes.txt', 'slide.dzi.zip']);

  // Files dropped from the computer onto the gallery are uploaded like the picker's.
  await page.evaluate(() => {
    const data = new DataTransfer();
    data.items.add(new File(['dropped file'], 'dropped.txt', { type: 'text/plain' }));
    document.querySelector('[data-testid="uploader"]')!.dispatchEvent(new DragEvent('drop', { dataTransfer: data, bubbles: true, cancelable: true }));
  });
  await expect(items).toHaveCount(6);
  await expect(uploader.locator('progress')).toHaveCount(0, { timeout: 60_000 });
  await expect.poll(() => rootOrder(page, caseId)).toEqual(['b.png', 'a.png', 'c.png', 'lab-notes.txt', 'slide.dzi.zip', 'dropped.txt']);
  await uploader.getByRole('button', { name: 'Done' }).click();
  await expect(page.getByTestId('gallery').locator('.gtiles .th')).toHaveCount(6);
});

test('edit mode: delete with Undo, and without', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c4b');
  const page = sender.page;
  const { caseId, uploader } = await caseWithFiles(page, groupId, [await png(page, 'a.png', '#c58fb0'), await png(page, 'b.png', '#8fb0c5'), await png(page, 'c.png', '#b0c58f')]);
  const items = uploader.getByTestId('upload-item');

  await items.nth(1).getByRole('button', { name: /^Remove b\.png/ }).click();
  await expect(items).toHaveCount(2);
  await expect(uploader.getByTestId('upload-line')).toContainText('Deleted');
  await uploader.getByTestId('undo-delete').click();
  await expect(items).toHaveCount(3);
  await expect(items.nth(1)).toContainText('b.png');
  await page.waitForTimeout(7000);
  expect(await rootOrder(page, caseId)).toEqual(['a.png', 'b.png', 'c.png']);

  await items.nth(1).getByRole('button', { name: /^Remove b\.png/ }).click();
  await expect(items).toHaveCount(2);
  await expect.poll(() => rootOrder(page, caseId), { timeout: 15_000 }).toEqual(['a.png', 'c.png']);
  await expect(uploader.getByTestId('undo-delete')).toHaveCount(0);
  await expect(uploader.getByTestId('upload-line')).toContainText('removed');
});

test('wizard uploader is the same sortable component', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c4c');
  const page = sender.page;
  const caseId = await page.evaluate(async (id) => {
    const started = (await (await fetch(`/api/groups/${id}/cases`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ title: 'Synthetic wizard case' }) })).json()) as { id: string };
    return started.id;
  }, groupId);
  await page.goto(`/cases/${caseId}/wizard`);
  await wizardToImages(page);
  await page.getByTestId('photos-input').setInputFiles([await png(page, 'a.png', '#c58fb0'), await png(page, 'b.png', '#8fb0c5')]);
  const items = page.getByTestId('uploader').getByTestId('upload-item');
  await expect(items).toHaveCount(2);
  await expect(page.getByTestId('uploader').locator('progress')).toHaveCount(0, { timeout: 30_000 });
  await expect(page.getByTestId('uploader').getByTestId('sortable')).toBeVisible();
  await drag(page, items.nth(1), items.nth(0));
  await expect(items.nth(0).locator('.cover')).toBeVisible();
  await expect(page.getByTestId('upload-line')).toContainText('Order saved');
  await page.screenshot({ path: process.env.IPATH_C4_SHOTS ? `${process.env.IPATH_C4_SHOTS}/wizard-1280.png` : undefined });

});

test('image view: footer with the original download for admins only, Fullscreen, Liste icon', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c4d');
  const page = sender.page;
  const { caseId, uploader } = await caseWithFiles(page, groupId, [await png(page, 'a.png', '#c58fb0'), note]);
  await uploader.getByRole('button', { name: 'Done' }).click();
  const imageId = await page.evaluate(async (id) => {
    const details = (await (await fetch(`/api/cases/${id}`)).json()) as { documents: { id: string; kind: string }[] };
    return details.documents.find((d) => d.kind === 'Image')!.id;
  }, caseId);

  // The case owner (no admin role): name and size, no download link; the toolbar's back button has the arrow_back icon.
  await page.goto(`/cases/${caseId}/images/${imageId}`);
  const footer = page.getByTestId('file-footer');
  await expect(footer.getByTestId('footer-name')).toHaveText('a.png');
  await expect(footer.getByTestId('footer-size')).toBeVisible();
  await expect(page.getByTestId('download-original')).toHaveCount(0);
  const toolbar = page.getByTestId('block-actions').getByRole('toolbar');
  await expect(toolbar.locator('[data-action="back"] svg[data-icon="arrow_back"]')).toHaveCount(1);

  // Fullscreen in the image view opens the focus view on this image.
  await toolbar.getByRole('button', { name: 'Fullscreen' }).click();
  await expect(page).toHaveURL(/focus=1/);
  await expect(page).toHaveURL(new RegExp(`/images/${imageId}`));
  await page.keyboard.press('Escape');
  await expect(page).not.toHaveURL(/focus=1/);

  // A system admin: the link is there and the answer is an attachment.
  await admin.goto(`/cases/${caseId}/images/${imageId}`);
  const link = admin.getByTestId('download-original');
  await expect(link).toBeVisible();
  const href = (await link.getAttribute('href'))!;
  const answer = await admin.request.get(href);
  expect(answer.status()).toBe(200);
  expect(answer.headers()['content-disposition']).toMatch(/^attachment/);
  await admin.screenshot({ path: process.env.IPATH_C4_SHOTS ? `${process.env.IPATH_C4_SHOTS}/image-footer-1280.png` : undefined });

  // German: Unpublish stays "Unpublish".
  await page.evaluate(() => localStorage.setItem('ipath.locale', 'de'));
  await page.goto(`/cases/${caseId}`);
  await expect(page.getByTestId('block-actions').getByRole('toolbar').getByRole('button', { name: 'Unpublish' })).toBeVisible();
  await expect(page.getByText('Zurückziehen')).toHaveCount(0);
});
