import { expect, test, type Locator, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { holdUploads } from './holdUploads';
import { dziZip } from './slides';

// C3: reordering in the case gallery (a case with a slide and a file, and while another file uploads), the toolbar words,
// the comment drawer (Cancel keeps the text, Sent closes it, Comment focuses the box) and the folding description.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });
test.setTimeout(4 * 60_000);

const note = { name: 'lab-notes.txt', mimeType: 'text/plain', buffer: Buffer.from('Synthetic notes of the lab.') };

// A small picture drawn in the browser, so no image file is committed.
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

// Space picks the tile up, an arrow moves it, Space puts it down (mockup 22).
async function keyboardMove(page: Page, tile: Locator, arrow: 'ArrowLeft' | 'ArrowRight') {
  await tile.focus();
  await page.keyboard.press('Space');
  await page.keyboard.press(arrow);
  await page.keyboard.press('Space');
}

const rootOrder = (page: Page, caseId: string) =>
  page.evaluate(async (id) => {
    const details = (await (await fetch(`/api/cases/${id}`)).json()) as { documents: { id: string; image: { originalFileName: string } | null; file?: { originalFileName: string } | null }[] };
    return details.documents.map((d) => (d.image ?? d.file)?.originalFileName ?? d.id);
  }, caseId);

async function newCase(page: Page, groupId: string, title: string, description?: string) {
  const caseId = await ownPublishedCase(page, groupId, title);
  if (description) {
    await page.evaluate(async ({ caseId, title, description }) => {
      const current = (await (await fetch(`/api/cases/${caseId}`)).json()) as { version: number };
      const saved = await fetch(`/api/cases/${caseId}`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ version: current.version, title, accessionNo: null, caseType: null, description }),
      });
      if (!saved.ok) throw new Error(`edit answered ${saved.status}`);
    }, { caseId, title, description });
  }

  await page.goto(`/cases/${caseId}`);
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
  return caseId;
}

test('reorder: a case with a slide and a file reorders every time, also while another file uploads', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c3a');
  const page = sender.page;
  const caseId = await newCase(page, groupId, `Synthetic order case ${Date.now()}`);

  await page.getByRole('button', { name: 'Add images' }).click();
  const uploader = page.getByTestId('add-images');
  await uploader.getByTestId('photos-input').setInputFiles([
    await png(page, 'a.png', '#c58fb0'),
    { name: 'slide.dzi.zip', mimeType: 'application/zip', buffer: await dziZip(page) },
    note,
    await png(page, 'b.png', '#8fb0c5'),
  ]);
  await expect(uploader.getByTestId('upload-item')).toHaveCount(4, { timeout: 60_000 });
  await expect(uploader.locator('progress')).toHaveCount(0, { timeout: 60_000 });
  await uploader.getByRole('button', { name: 'Done' }).click();
  // Done reloads the case; the uploader lists what the page holds when it opens, so it is reopened only after the reload.
  await expect(page.getByTestId('gallery').locator('[data-tile]')).toHaveCount(4);

  // Reopened, as the maintainer did: the case has a slide and a file at the root, and "later" on the first tile must work.
  await page.getByRole('button', { name: 'Add images' }).click();
  const items = uploader.getByTestId('upload-item');
  await expect(items).toHaveCount(4);
  await keyboardMove(page, items.nth(0), 'ArrowRight');
  await expect(uploader.getByRole('alert')).toHaveCount(0);
  await expect.poll(() => rootOrder(page, caseId)).toEqual(['slide.dzi.zip', 'a.png', 'lab-notes.txt', 'b.png']);
  await expect(items.nth(1)).toContainText('a.png');
  await expect(uploader.locator('.cover')).toHaveCount(1);
  await expect(items.nth(1).locator('.cover')).toBeVisible();

  // While a file uploads: the move is made at once and saved; nothing is refused. The upload is held until the move is saved.
  const slide2 = { name: 'slide2.dzi.zip', mimeType: 'application/zip', buffer: await dziZip(page, 3000, 2000) };
  const uploads = await holdUploads(page);
  try {
    await uploader.getByTestId('photos-input').setInputFiles([slide2]);
    await expect(uploader.locator('progress')).toHaveCount(1);
    await expect(items).toHaveCount(5);
    await keyboardMove(page, items.nth(3), 'ArrowLeft');
    await expect.poll(() => rootOrder(page, caseId)).toEqual(['slide.dzi.zip', 'a.png', 'b.png', 'lab-notes.txt']);
  } finally {
    uploads.release();
  }

  await expect(uploader.locator('progress')).toHaveCount(0, { timeout: 60_000 });
  await expect(uploader.getByRole('alert')).toHaveCount(0);
  await expect.poll(() => rootOrder(page, caseId)).toEqual(['slide.dzi.zip', 'a.png', 'b.png', 'lab-notes.txt', 'slide2.dzi.zip']);
  await expect(items).toHaveCount(5);
});

test('toolbar words, comment drawer and the folding description', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'c3b');
  const page = sender.page;
  const title = `Synthetic drawer case ${Date.now()}`;
  const caseId = await newCase(page, groupId, title, 'First line of the story.\nSecond line, only seen when open.');
  await page.getByRole('button', { name: 'Add images' }).click();
  await page.getByTestId('add-images').getByTestId('photos-input').setInputFiles([await png(page, 'a.png', '#c58fb0')]);
  await expect(page.getByTestId('add-images').getByTestId('upload-item')).toHaveCount(1, { timeout: 60_000 });
  await expect(page.getByTestId('add-images').locator('progress')).toHaveCount(0, { timeout: 60_000 });
  await page.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();

  // Description: open at the case, folds to one line, opens again.
  const description = page.getByTestId('description');
  await expect(description).toContainText('Second line');
  await page.getByTestId('show-description').click();
  await expect(description).toHaveCount(0);
  await expect(page.getByTestId('show-description')).toContainText('First line of the story.');
  await expect(page.getByTestId('show-description')).toHaveAttribute('aria-expanded', 'false');
  await page.getByTestId('show-description').click();
  await expect(description).toContainText('Second line');

  // Toolbar words: Fullscreen and Unpublish (eye icon, no arrow) at the case; no Unpublish on an image.
  const toolbar = page.getByTestId('block-actions').getByRole('toolbar');
  await expect(toolbar.getByRole('button', { name: 'Fullscreen' })).toBeVisible();
  await expect(toolbar.getByRole('button', { name: 'Slide show' })).toHaveCount(0);
  await expect(toolbar.getByRole('button', { name: 'Unpublish' })).toBeVisible();
  await expect(toolbar.getByRole('button', { name: 'Unpublish' }).locator('svg')).toBeVisible();

  // Comment at the case: scrolls to the box and focuses it.
  await toolbar.getByRole('button', { name: 'Comment' }).click();
  await expect(page.locator('#case-comment-text')).toBeFocused();

  await page.getByTestId('gallery').locator('[data-kind="image"]').first().click();
  await expect(page).toHaveURL(new RegExp(`/cases/${caseId}/images/`));
  await expect(toolbar.getByRole('button', { name: 'Unpublish' })).toHaveCount(0);

  // On an image: Comment opens the drawer and focuses the box; Cancel closes it and keeps the text.
  const panel = page.getByTestId('image-comments-panel');
  const box = page.locator('#iv-comment-text');
  await expect(panel).toBeHidden();
  await toolbar.getByRole('button', { name: 'Comment' }).click();
  await expect(panel).toBeVisible();
  await expect(box).toBeFocused();
  await box.fill('u f c keys stay in the box');
  await box.press('ArrowRight');
  await expect(page).toHaveURL(new RegExp(`/cases/${caseId}/images/`));
  await panel.getByTestId('comment-cancel').click();
  await expect(panel).toBeHidden();
  await toolbar.getByRole('button', { name: 'Comment' }).click();
  await expect(panel).toBeVisible();
  await expect(box).toHaveValue('u f c keys stay in the box');

  // Send: "✓ Sent", then the drawer closes by itself and the box is empty.
  await box.fill('A synthetic comment.');
  await panel.getByTestId('comment-send').click();
  await expect(panel.getByTestId('comment-send')).toContainText('✓ Sent');
  await expect(panel).toBeHidden();
  await toolbar.getByRole('button', { name: 'Comment' }).click();
  await expect(panel).toBeVisible();
  await expect(box).toHaveValue('');
  await expect(panel).toContainText('A synthetic comment.');
});
