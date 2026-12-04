import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { dziZip, pyramidTiff } from './slides';

// V1a in the browser: every file in the gallery, the one OpenSeadragon viewer for an image, a .dzi.zip (tiles by byte range)
// and a pyramid TIFF (GeoTIFF source, HTTP range requests), the focus view, the comments over the image, "Edit image".
// All files are generated in the test; the browser encodes the JPEG tiles.
test.use({ locale: 'en-GB' });
test.setTimeout(4 * 60_000);

const note = { name: 'lab-notes.txt', mimeType: 'text/plain', buffer: Buffer.from('Synthetic notes of the lab.') };

async function caseWithFiles(page: Page, groupId: string, title: string) {
  const caseId = await ownPublishedCase(page, groupId, title);
  await page.goto(`/cases/${caseId}`);
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
  const files = [
    { name: 'slide.dzi.zip', mimeType: 'application/zip', buffer: await dziZip(page) },
    { name: 'slide.svs', mimeType: 'application/octet-stream', buffer: await pyramidTiff(page) },
    note,
  ];
  await page.getByRole('button', { name: 'Add images' }).click();
  await page.getByTestId('add-images').getByTestId('photos-input').setInputFiles(files);
  await expect(page.getByTestId('add-images').getByTestId('upload-item')).toHaveCount(3, { timeout: 60_000 });
  await expect(page.getByTestId('add-images').locator('progress')).toHaveCount(0, { timeout: 60_000 });
  await page.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();
  return caseId;
}

test('files: every kind is a tile, a click opens it in place and the viewers work', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'v1a');
  const page = sender.page;
  const caseId = await caseWithFiles(page, groupId, `Synthetic slide case ${Date.now()}`);

  // The gallery: both slides with their thumbnail and a WSI badge, the text file with an icon, name and size; all counted.
  const gallery = page.getByTestId('gallery');
  await expect(gallery.getByRole('heading', { name: /Images\s*3/ })).toBeVisible();
  await expect(gallery.getByTestId('wsi-badge')).toHaveCount(2);
  await expect(gallery.locator('[data-kind="wsi"] img')).toHaveCount(2);
  const textTile = gallery.locator('[data-kind="file"]');
  await expect(textTile.getByTestId('file-icon')).toBeVisible();
  await expect(textTile).toContainText('lab-notes.txt');
  await expect(textTile.locator('img')).toHaveCount(0);

  // A .dzi.zip: the descriptor and tiles are requested and answered 200; the tiles are the zip's own bytes.
  const descriptor = page.waitForResponse((r) => /\/api\/files\/[^/]+\/dzi$/.test(r.url()));
  const tile = page.waitForResponse((r) => /\/dzi_files\/\d+\/\d+_\d+\.jpeg$/.test(r.url()));
  await gallery.locator('[data-kind="wsi"]').first().click();
  expect((await descriptor).status()).toBe(200);
  const tileResponse = await tile;
  expect(tileResponse.status()).toBe(200);
  expect(tileResponse.headers()['content-type']).toBe('image/jpeg');
  expect(tileResponse.headers()['cache-control']).toBe('private, max-age=86400');
  const viewer = page.getByTestId('image-viewer');
  await expect(viewer).toHaveAttribute('data-kind', 'dzi');
  await expect(page.getByTestId('image-position')).toContainText('1 / 3 · slide.dzi.zip');
  // The comments are not a column: they slide in over the image only when asked for.
  await expect(page.getByTestId('image-comments-panel')).toBeHidden();

  // Zoom: double-click, then the fit button.
  const stage = page.getByTestId('slide-viewer');
  await expect(stage).toHaveAttribute('data-opened', 'true');
  await expect(stage).toHaveAttribute('data-zoomed', 'false');
  await stage.dblclick({ position: { x: 300, y: 200 } });
  await expect(stage).toHaveAttribute('data-zoomed', 'true');
  await page.getByTestId('zoom-fit').click();
  await expect(stage).toHaveAttribute('data-zoomed', 'false');

  // Comment (c): the panel slides in over the image; Esc closes it first.
  await page.keyboard.press('c');
  await expect(page.getByTestId('image-comments-panel')).toBeVisible();
  await expect(page.getByLabel('Add a note on this image')).toBeFocused();
  await page.getByLabel('Add a note on this image').press('Escape');
  await page.locator('body').click({ position: { x: 5, y: 5 } });
  await page.keyboard.press('Escape');
  await expect(page.getByTestId('image-comments-panel')).toBeHidden();
  await expect(viewer).toBeVisible();

  // The focus view (f), a stable address, Esc back to the case view.
  await page.keyboard.press('f');
  await expect(page.getByTestId('focus-view')).toBeVisible();
  await expect(page).toHaveURL(/\/images\/[^/?]+\?focus=1$/);
  await expect(page.getByTestId('focus-bar')).toContainText('slide.dzi.zip');
  await page.keyboard.press('ArrowRight');
  await expect(page.getByTestId('focus-bar')).toContainText('slide.svs');
  await page.keyboard.press('Escape');
  await expect(page.getByTestId('focus-view')).toHaveCount(0);
  await expect(page).toHaveURL(/\/images\/[^/?]+$/);

  // The browser's Back button closes the focus view too.
  await page.getByTestId('focus-open').click();
  await expect(page.getByTestId('focus-view')).toBeVisible();
  await page.goBack();
  await expect(page.getByTestId('focus-view')).toHaveCount(0);

  // The pyramid TIFF as stored: the browser reads it by range requests (206).
  const ranged = page.waitForResponse((r) => /\/api\/files\/[^/]+$/.test(r.url()) && r.status() === 206);
  await page.keyboard.press('ArrowRight');
  await expect(viewer).toHaveAttribute('data-kind', 'tiff');
  const range = await ranged;
  expect(range.headers()['accept-ranges']).toBe('bytes');
  await expect(page.getByTestId('image-position')).toContainText('2 / 3 · slide.svs');
  await expect(page.getByTestId('slide-viewer').locator('canvas').first()).toBeVisible();
  await expect(page.getByText('could not be opened in the viewer')).toHaveCount(0);

  // ‹ › run across every file; the plain file shows its icon, name, size, a note and Download (never a download by itself).
  await page.keyboard.press('ArrowRight');
  await expect(viewer).toHaveAttribute('data-kind', 'download');
  const box = page.getByTestId('file-box');
  await expect(box).toContainText('lab-notes.txt');
  await expect(box).toContainText('No viewer for this file type yet.');
  await expect(box.getByTestId('file-download')).toHaveAttribute('href', new RegExp(`/api/files/[0-9a-f-]+$`));
  await expect(page.getByTestId('focus-open')).toHaveCount(0);
  await expect(page.getByTestId('image-strip').getByRole('link')).toHaveCount(3);
  await expect(page).toHaveURL(new RegExp(`/cases/${caseId}/images/`));

  // Edit image: the title replaces the file name in the breadcrumb, the position line and the tile; the description shows.
  await page.getByRole('button', { name: 'Edit image' }).click();
  await page.getByLabel('Title', { exact: true }).fill('Lab notes, block A');
  await page.getByLabel('Description').fill('Synthetic description of the notes.');
  await page.getByTestId('file-edit').getByRole('button', { name: 'Save' }).click();
  await expect(page.getByTestId('crumb-image')).toHaveText('Lab notes, block A');
  await expect(page.getByTestId('file-description')).toHaveText('Synthetic description of the notes.');
  await expect(page.getByTestId('image-position')).toContainText('Lab notes, block A');
  await page.keyboard.press('u');
  await expect(gallery.locator('[data-kind="file"]')).toContainText('Lab notes, block A');
});

test('a real photo opens in the viewer, zooms and its comments open from the toolbar', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'v1aphoto');
  const page = sender.page;
  const caseId = await ownPublishedCase(page, groupId, `Synthetic photo case ${Date.now()}`);
  await page.goto(`/cases/${caseId}`);
  const photo = await page.evaluate(async () => {
    const canvas = document.createElement('canvas');
    canvas.width = 1600;
    canvas.height = 1000;
    const g = canvas.getContext('2d')!;
    g.fillStyle = '#6a8';
    g.fillRect(0, 0, 1600, 1000);
    return canvas.toDataURL('image/jpeg', 0.8).split(',')[1]!;
  });
  await page.getByRole('button', { name: 'Add images' }).click();
  await page.getByTestId('add-images').getByTestId('photos-input').setInputFiles([{ name: 'field.jpg', mimeType: 'image/jpeg', buffer: Buffer.from(photo, 'base64') }]);
  await expect(page.getByTestId('add-images').getByTestId('upload-item').locator('img')).toBeVisible({ timeout: 30_000 });
  await page.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();
  await page.getByTestId('gallery').locator('[data-kind="image"]').click();

  const stage = page.getByTestId('slide-viewer');
  await expect(stage).toHaveAttribute('data-opened', 'true');
  await stage.dblclick();
  await expect(stage).toHaveAttribute('data-zoomed', 'true');
  await page.getByTestId('block-actions').getByRole('button', { name: 'Comment' }).click();
  await expect(page.getByTestId('image-comments-panel')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Edit image' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Edit', exact: true })).toHaveCount(0);
});

// The maintainer (principle §12): on the phone every toolbar button is icon-only, the primary one too; the full name stays as
// tooltip and accessible name.
test('phone: every toolbar button is icon only, with its name as tooltip and accessible name', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'v1aphone');
  const caseId = await ownPublishedCase(sender.page, groupId, `Synthetic phone case ${Date.now()}`);
  await sender.page.setViewportSize({ width: 390, height: 844 });
  await sender.page.goto(`/cases/${caseId}`);
  const buttons = sender.page.getByTestId('block-actions').getByRole('toolbar').getByRole('button');
  await expect(buttons.first()).toBeVisible();
  const state = await buttons.evaluateAll((all) => all.map((b) => ({
    name: b.getAttribute('aria-label'), title: b.getAttribute('title'),
    labelShown: [...b.querySelectorAll('.lbl')].some((l) => (l as HTMLElement).offsetWidth > 0 && getComputedStyle(l).display !== 'none'),
  })));
  expect(state.length).toBeGreaterThanOrEqual(3);
  expect(state.every((b) => !b.labelShown && b.name && b.title === b.name)).toBe(true);
  expect(state.map((b) => b.name)).toContain('Comment');
  await sender.page.setViewportSize({ width: 1280, height: 800 });
  await expect(buttons.first().locator('.lbl')).toBeVisible();
});

// Fix round D1: a thumbnail that does not load shows the calm placeholder, never the browser's broken-image glyph.
test('gallery: a tile whose thumbnail fails shows the placeholder, not a broken image', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'v1abroken');
  const page = sender.page;
  const caseId = await caseWithFiles(page, groupId, `Synthetic broken thumbnail case ${Date.now()}`);
  await page.route(/\/api\/images\/[^/]+\/thumbnails\/(small|medium)$/, (route) => route.fulfill({ status: 500, body: 'no' }));
  await page.goto(`/cases/${caseId}`);
  const tiles = page.getByTestId('gallery').locator('[data-kind="wsi"]');
  await expect(tiles).toHaveCount(2);
  for (const tile of await tiles.all()) {
    await expect(tile.getByTestId('image-unavailable')).toBeVisible();
    await expect(tile.getByTestId('wsi-badge')).toBeVisible();
    await expect(tile.locator('img')).toHaveCount(0);
  }
});

// Fix round D2: on the phone the box takes the picture's shape, so a landscape photo has no big grey bands.
test('phone: the image box follows the picture\'s aspect ratio', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'v1aaspect');
  const page = sender.page;
  const caseId = await ownPublishedCase(page, groupId, `Synthetic aspect case ${Date.now()}`);
  await page.goto(`/cases/${caseId}`);
  const photo = await page.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = 1600;
    canvas.height = 600;
    const g = canvas.getContext('2d')!;
    g.fillStyle = '#6a8';
    g.fillRect(0, 0, 1600, 600);
    return canvas.toDataURL('image/jpeg', 0.8).split(',')[1]!;
  });
  await page.getByRole('button', { name: 'Add images' }).click();
  await page.getByTestId('add-images').getByTestId('photos-input').setInputFiles([{ name: 'wide.jpg', mimeType: 'image/jpeg', buffer: Buffer.from(photo, 'base64') }]);
  await expect(page.getByTestId('add-images').getByTestId('upload-item').locator('img')).toBeVisible({ timeout: 30_000 });
  await page.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();
  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByTestId('gallery').locator('[data-kind="image"]').click();
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  const box = await page.getByTestId('image-stage').boundingBox();
  expect(box).not.toBeNull();
  expect(box!.height / box!.width).toBeGreaterThan(0.3);
  expect(box!.height / box!.width).toBeLessThan(0.45);
});
