import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { addPicture, caseWithPicture } from './cr2Helpers';
import { sampleCases } from './d1Helpers';
import { seededAdmin, signInThroughUi } from './helpers';
import { isSeedCase } from './seedCases';

// C2: the file name always shows (tile, strip, open image, focus top bar; focus thumbnails only as a tooltip) and the
// stain set by hand in "Edit image" replaces it where the mockup says so. Driven by API answers.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });
test.setTimeout(3 * 60_000);

interface Group { id: string; name: string }
interface Item { id: string; state: string }
interface Node { id: string; kind: string; title: string | null; image: { id: string; originalFileName: string } | null; children: Node[] }
interface Details { id: string; title: string; accessionNo: string | null; documents: Node[] }

const api = <T>(page: Page, path: string) =>
  page.evaluate(async (p) => (await fetch(p)).json(), path) as Promise<T>;

// The test sets and clears a stain on an image, so it works on a case of its own, never on a seeded one other specs read.
async function ownCaseWithImages(page: Page): Promise<{ details: Details; images: Node[] }> {
  const { groupId } = await sampleCases(page);
  const caseId = await caseWithPicture(page, groupId, `C2 names ${Date.now().toString(36)}`, '#c58fb0');
  await addPicture(page, caseId, '#8fb0c5', 'synthetic-2.png');
  const details = await api<Details>(page, `/api/cases/${caseId}`);
  return { details, images: details.documents.filter((n) => n.kind === 'Image' && n.image) };
}

test('names: file name on the tile and the strip, the stain once set, full name on top, tooltips only in the focus strip', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  const { details, images } = await ownCaseWithImages(page);
  const image = images[0]!;
  const fileName = image.title ?? image.image!.originalFileName;

  await page.goto(`/cases/${details.id}`);
  const tile = page.locator(`[data-image="${image.id}"]`);
  await expect(tile.getByTestId('tile-name')).toContainText(fileName);
  await expect(tile.locator('b.stain')).toHaveCount(0);

  await tile.click();
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await expect(page.getByTestId('crumb-image')).toHaveText(fileName);
  await expect(page.getByTestId('image-position')).toContainText(fileName);
  const thumb = page.getByTestId('image-strip').locator(`[data-image="${image.id}"]`);
  await expect(thumb).toHaveAttribute('title', fileName);
  await expect(thumb.getByTestId('strip-name')).not.toBeEmpty();
  const shown = (await thumb.getByTestId('strip-name').textContent()) ?? '';
  expect(fileName.includes(shown) || shown === fileName).toBe(true);

  await page.getByRole('button', { name: 'Edit image' }).click();
  await page.getByTestId('file-stain').fill('  Ki-67 ');
  await page.getByTestId('file-edit').getByRole('button', { name: 'Save' }).click();
  await expect(page.getByTestId('file-edit')).toHaveCount(0);
  await expect(thumb.getByTestId('strip-name')).toHaveText('Ki-67');
  await expect(page.getByTestId('crumb-image')).toHaveText(fileName);

  if (process.env.IPATH_SCREENS_DIR) await page.screenshot({ path: join(process.env.IPATH_SCREENS_DIR, 'c2-image-1280.png') });

  await page.keyboard.press('f');
  await expect(page.getByTestId('focus-view')).toBeVisible();
  await expect(page.locator('.fcrumb')).toContainText(fileName);
  const focusThumb = page.getByTestId('focus-strip').locator('.fth').first();
  await expect(focusThumb).toHaveAttribute('title', /.+/);
  await expect(page.getByTestId('focus-strip')).toHaveText('');
  await page.keyboard.press('Escape');

  await page.goto(`/cases/${details.id}`);
  const stained = page.locator(`[data-image="${image.id}"]`);
  await expect(stained.locator('b.stain')).toHaveText('Ki-67');
  await expect(stained.locator('.fnm')).toHaveText(fileName);

  if (process.env.IPATH_SCREENS_DIR) {
    await page.screenshot({ path: join(process.env.IPATH_SCREENS_DIR, 'c2-gallery-1280.png') });
    await page.goto(pathToFileURL(resolve(import.meta.dirname, '../../the project archive')).href);
    await page.screenshot({ path: join(process.env.IPATH_SCREENS_DIR, 'c2-mockup-gallery-1280.png') });
    await page.getByRole('button', { name: 'Image open' }).click();
    await page.screenshot({ path: join(process.env.IPATH_SCREENS_DIR, 'c2-mockup-image-1280.png') });
  }

  await page.goto(`/cases/${details.id}/images/${image.id}`);
  await page.getByRole('button', { name: 'Edit image' }).click();
  await page.getByTestId('file-stain').fill('');
  await page.getByTestId('file-edit').getByRole('button', { name: 'Save' }).click();
  await expect(page.getByTestId('image-strip').locator(`[data-image="${image.id}"]`).getByTestId('strip-name')).not.toHaveText('Ki-67');
});

test('folder tile: drawn folder icon in the accent colour at the mockup size', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  let found: string | null = null;
  for (const group of await api<Group[]>(page, '/api/groups')) {
    for (const item of (await api<{ items: Item[] }>(page, `/api/groups/${group.id}/cases?pageSize=100`)).items) {
      const details = await api<Details>(page, `/api/cases/${item.id}`);
      if (isSeedCase(details) && details.documents.some((n) => n.kind === 'Folder')) found = details.id;
      if (found) break;
    }
    if (found) break;
  }
  expect(found, 'a seeded case with a folder').not.toBeNull();

  await page.goto(`/cases/${found}`);
  const icon = page.locator('.ft .ficon').first();
  await expect(icon).toBeVisible();
  const accent = await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--accent').trim());
  const style = await icon.evaluate((e) => ({ fill: getComputedStyle(e).fill, w: e.getBoundingClientRect().width, h: e.getBoundingClientRect().height }));
  expect([style.w, style.h]).toEqual([46, 38]);
  expect(await page.evaluate((c) => { const p = document.createElement('i'); p.style.color = c; document.body.append(p); const v = getComputedStyle(p).color; p.remove(); return v; }, accent)).toBe(style.fill);
  const tile = await page.locator('.ft').first().boundingBox();
  expect(Math.abs((tile?.width ?? 0) - (tile?.height ?? 1))).toBeLessThan(1.5);
  if (process.env.IPATH_SCREENS_DIR) await page.screenshot({ path: join(process.env.IPATH_SCREENS_DIR, 'c2-folder-1280.png') });
});
