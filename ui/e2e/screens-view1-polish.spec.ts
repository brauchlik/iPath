import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { dziZip } from './slides';

// VIEW1-POLISH screenshots for the design review, not a test: runs only with IPATH_SCREENS_DIR set (a folder outside the repo).
// Generated pictures and synthetic comments only.
// IPATH_SCREENS_DIR=... npx playwright test screens-view1-polish --project=chromium --no-deps
const dir = process.env.IPATH_SCREENS_DIR;
const viewports = [{ width: 1280, height: 800 }, { width: 390, height: 844 }];
const schemes = ['light', 'dark'] as const;

test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'en-GB' });
test.setTimeout(6 * 60_000);

// A picture drawn in the browser (stripes and a disc), so nothing is committed; cropJpeg is the small picture a slide comment sends with its view.
const picture = (page: Page, name: string, hue: number, width = 480, height = 360) =>
  page.evaluate(async ({ hue, width, height }) => {
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const g = canvas.getContext('2d')!;
    g.fillStyle = `hsl(${hue} 60% 85%)`;
    g.fillRect(0, 0, width, height);
    g.fillStyle = `hsl(${hue} 55% 45%)`;
    for (let i = 0; i < width; i += 40) g.fillRect(i, 0, 14, height);
    g.beginPath();
    g.arc(width / 2, height / 2, height / 4, 0, Math.PI * 2);
    g.fillStyle = `hsl(${(hue + 150) % 360} 60% 40%)`;
    g.fill();
    const blob = await new Promise<Blob>((resolve) => canvas.toBlob((b) => resolve(b!), 'image/png'));
    const bytes = new Uint8Array(await blob.arrayBuffer());
    return btoa(String.fromCharCode(...bytes));
  }, { hue, width, height }).then((base64) => ({ name, mimeType: 'image/png', buffer: Buffer.from(base64, 'base64') }));

const cropJpeg = (page: Page) =>
  page.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = 150;
    canvas.height = 100;
    const g = canvas.getContext('2d')!;
    g.fillStyle = '#d8b4d8';
    g.fillRect(0, 0, 150, 100);
    g.fillStyle = '#7a2f78';
    g.beginPath();
    g.arc(75, 50, 30, 0, Math.PI * 2);
    g.fill();
    return canvas.toDataURL('image/jpeg', 0.8).split(',')[1]!;
  });

const settle = (page: Page) => page.evaluate(() => Promise.all([...document.images].map((i) => i.decode().catch(() => undefined))));

async function shoot(page: Page, name: string, prepare: () => Promise<void>, fullPage = false) {
  for (const scheme of schemes) {
    await page.emulateMedia({ colorScheme: scheme });
    for (const viewport of viewports) {
      await page.setViewportSize(viewport);
      await prepare();
      await settle(page);
      await page.waitForTimeout(1200);
      await page.screenshot({ path: join(dir as string, `${name}-${viewport.width}-${scheme}.png`), fullPage });
    }
  }
}

test('screens VIEW1-POLISH', async ({ browser }) => {
  mkdirSync(dir as string, { recursive: true });
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'polishshots');
  const page = sender.page;
  const caseId = await ownPublishedCase(page, groupId, 'Synthetic polish case');
  await page.goto(`/cases/${caseId}`);
  await expect(page.getByRole('heading', { level: 1, name: 'Synthetic polish case' })).toBeVisible();
  const files = [await picture(page, 'first.png', 200), await picture(page, 'second.png', 20), await picture(page, 'third.png', 100), { name: 'slide.dzi.zip', mimeType: 'application/zip', buffer: await dziZip(page, 2000, 1500) }];
  await page.getByRole('button', { name: 'Add images' }).click();
  await page.getByTestId('add-images').getByTestId('photos-input').setInputFiles(files);
  await expect(page.getByTestId('add-images').getByTestId('upload-item')).toHaveCount(files.length, { timeout: 120_000 });
  await expect(page.getByTestId('add-images').locator('progress')).toHaveCount(0, { timeout: 120_000 });
  await page.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();

  const ids = await page.evaluate(async (id) => {
    const details = (await (await fetch(`/api/cases/${id}`)).json()) as { documents: { id: string; kind: string }[] };
    return details.documents.map((d) => ({ id: d.id, kind: d.kind }));
  }, caseId);
  const [first, second] = ids.filter((d) => d.kind === 'Image');
  const slide = ids.find((d) => d.kind === 'Wsi')!;
  const crop = await cropJpeg(page);
  const post = (body: Record<string, unknown>) => page.evaluate(async ({ id, body }) => {
    const response = await fetch(`/api/cases/${id}/comments`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    if (!response.ok) throw new Error(`comment answered ${response.status}`);
  }, { id: caseId, body });
  await post({ text: 'A comment on the whole case. It is a little longer than the others so that the text column has to wrap on a narrow phone width, which is what the layout must handle.' });
  await post({ text: 'The left image shows a regular pattern.', documentId: first!.id });
  await post({ text: 'Another note on the second image.', documentId: second!.id });
  await post({ text: 'Mitoses in this area of the slide.', documentId: slide.id, viewRegion: { x: 0.2, y: 0.2, width: 0.3, height: 0.2, thumbnail: crop } });
  await post({ text: 'A second note on the slide, without a saved view.', documentId: slide.id });

  await shoot(page, 'polish-case', async () => {
    await page.goto(`/cases/${caseId}`);
    await expect(page.getByTestId('discussion').getByTestId('comment')).toHaveCount(5);
  }, true);
  await shoot(page, 'polish-image', async () => {
    await page.goto(`/cases/${caseId}/images/${first!.id}`);
    await expect(page.getByTestId('image-strip')).toBeVisible();
    if (!(await page.getByTestId('image-comments-panel').isVisible())) await page.keyboard.press('c');
    await expect(page.getByTestId('image-comments-panel')).toBeVisible();
  }, true);
  await shoot(page, 'polish-slide', async () => {
    await page.goto(`/cases/${caseId}/images/${slide.id}`);
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
    if (!(await page.getByTestId('image-comments-panel').isVisible())) await page.keyboard.press('c');
    await expect(page.getByTestId('image-comments-panel')).toBeVisible();
  }, true);
});
