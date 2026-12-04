import { existsSync, mkdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { dziZip, pyramidTiff } from './slides';

// V1a screenshots for the design review, not a test: runs only with IPATH_SCREENS_DIR set (a folder outside the repo).
// Real photos: the Windows lock-screen photos (local, nature, not committed) next to the generated slides.
// npx playwright test screens-v1a --project=chromium   (with IPATH_SCREENS_DIR=...)
const dir = process.env.IPATH_SCREENS_DIR;
const viewports = [{ width: 1280, height: 800 }, { width: 390, height: 844 }];
const schemes = ['light', 'dark'] as const;
const photos = ['img100.jpg', 'img101.jpg', 'img102.jpg', 'img103.jpg'].map((n) => join('C:\\Windows\\Web\\Screen', n)).filter((p) => existsSync(p));

test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'en-GB' });
test.setTimeout(6 * 60_000);

const settle = (page: Page) => page.evaluate(() => Promise.all([...document.images].map((i) => i.decode().catch(() => undefined))));

async function shoot(page: Page, name: string, prepare: () => Promise<void>, fullPage = false) {
  for (const scheme of schemes) {
    await page.emulateMedia({ colorScheme: scheme });
    for (const viewport of viewports) {
      await page.evaluate(async () => { if (document.fullscreenElement) await document.exitFullscreen(); });
      await page.setViewportSize(viewport);
      await prepare();
      await settle(page);
      await page.waitForTimeout(1500);
      await page.screenshot({ path: join(dir as string, `${name}-${viewport.width}-${scheme}.png`), fullPage });
    }
  }
}

test('screens V1a', async ({ browser }) => {
  mkdirSync(dir as string, { recursive: true });
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'v1ashots');
  const page = sender.page;
  const caseId = await ownPublishedCase(page, groupId, 'Breast core biopsy, 54 F: lobular vs. ductal? (synthetic)');
  await page.goto(`/cases/${caseId}`);
  const files = [
    ...photos.map((p) => ({ name: p.split('\\').pop()!, mimeType: 'image/jpeg', buffer: readFileSync(p) })),
    { name: 'HE block A.dzi.zip', mimeType: 'application/zip', buffer: await dziZip(page, 3000, 2000) },
    { name: 'HE block B.svs', mimeType: 'application/octet-stream', buffer: await pyramidTiff(page, 2048, 1536) },
    { name: 'Lab report.txt', mimeType: 'text/plain', buffer: Buffer.from('Synthetic report.') },
  ];
  await page.getByRole('button', { name: 'Add images' }).click();
  await page.getByTestId('add-images').getByTestId('photos-input').setInputFiles(files);
  await expect(page.getByTestId('add-images').getByTestId('upload-item')).toHaveCount(files.length, { timeout: 120_000 });
  await expect(page.getByTestId('add-images').locator('progress')).toHaveCount(0, { timeout: 120_000 });
  await page.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();
  const gallery = page.getByTestId('gallery');
  await expect(gallery.locator('.th')).toHaveCount(files.length);

  await shoot(page, 'v1a-01-gallery-all-kinds', async () => {
    await page.goto(`/cases/${caseId}`);
    await expect(gallery.locator('.th')).toHaveCount(files.length);
  }, true);

  const open = async (kind: string, nth = 0) => {
    await page.goto(`/cases/${caseId}`);
    await gallery.locator(`[data-kind="${kind}"]`).nth(nth).click();
    await expect(page.getByTestId('image-viewer')).toBeVisible();
  };

  await shoot(page, 'v1a-02-photo-in-place', async () => {
    await open('image');
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  });
  await shoot(page, 'v1a-03-slide-dzi-in-place', async () => {
    await open('wsi', 0);
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  });
  await shoot(page, 'v1a-04-slide-svs-in-place', async () => {
    await open('wsi', 1);
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  });
  await shoot(page, 'v1a-05-file-open', async () => {
    await open('file');
    await expect(page.getByTestId('file-box')).toBeVisible();
  });
  await shoot(page, 'v1a-06-comments-over-image', async () => {
    await open('image');
    await page.getByTestId('block-actions').getByRole('button', { name: 'Comment' }).click();
    await expect(page.getByTestId('image-comments-panel')).toBeVisible();
  });
  await shoot(page, 'v1a-07-focus-view', async () => {
    await open('image');
    await page.keyboard.press('f');
    await expect(page.getByTestId('focus-view')).toBeVisible();
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  });
  await shoot(page, 'v1a-08-focus-view-slide', async () => {
    await open('wsi', 0);
    await page.keyboard.press('f');
    await expect(page.getByTestId('focus-view')).toBeVisible();
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  });
});
