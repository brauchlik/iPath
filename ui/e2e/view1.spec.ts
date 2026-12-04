import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { dziZip } from './slides';

// VIEW1 in the browser: a comment on a slide saves the visible area with a small picture of it; after a reload a click on the thumbnail opens
// the slide at that area. Plus the image page's two lists. Slides are generated in the test; every id comes from an API answer.
test.use({ locale: 'en-GB' });
test.setTimeout(4 * 60_000);

interface Region { x: number; y: number; width: number; height: number }
interface ApiComment { id: string; text: string; documentId: string | null; viewRegion: (Region & { thumbnail: string | null }) | null }
interface ApiCase { comments: ApiComment[]; documents: { id: string; kind: string }[] }

async function caseWithSlide(page: Page, groupId: string, title: string) {
  const caseId = await ownPublishedCase(page, groupId, title);
  await page.goto(`/cases/${caseId}`);
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
  await page.getByRole('button', { name: 'Add images' }).click();
  await page.getByTestId('add-images').getByTestId('photos-input').setInputFiles([{ name: 'slide.dzi.zip', mimeType: 'application/zip', buffer: await dziZip(page) }]);
  await expect(page.getByTestId('add-images').getByTestId('upload-item')).toHaveCount(1, { timeout: 60_000 });
  await expect(page.getByTestId('add-images').locator('progress')).toHaveCount(0, { timeout: 60_000 });
  await page.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();
  const slideId = await page.evaluate(async (id) => {
    const details = (await (await fetch(`/api/cases/${id}`)).json()) as ApiCase;
    return details.documents.find((d) => d.kind === 'Wsi')!.id;
  }, caseId);
  return { caseId, slideId };
}

const apiCase = (page: Page, caseId: string) => page.evaluate(async (id) => (await (await fetch(`/api/cases/${id}`)).json()) as ApiCase, caseId);

// The viewer's own answer (SlideViewer exposes currentRegion), read through the component instance Vue keeps on its root element in the dev build.
// The viewer animates zoom and pan: the view is settled when three drawn frames in a row show the same region (frames, not a pause: a loaded machine
// draws fewer of them per second, and a pause that long can pass without any frame in it).
const settledRegion = (page: Page): Promise<Region> => page.getByTestId('slide-viewer').evaluate(async (el) => {
  const instance = (el as unknown as { __vueParentComponent: { exposed: { currentRegion: () => Region | null } } }).__vueParentComponent;
  const frame = () => new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
  let last = instance.exposed.currentRegion();
  let same = 0;
  for (let i = 0; i < 1_000; i++) {
    await frame();
    const now = instance.exposed.currentRegion();
    same = now && last && (['x', 'y', 'width', 'height'] as const).every((k) => Math.abs(now[k] - last![k]) < 1e-9) ? same + 1 : 0;
    if (same === 2 && now) return now;
    last = now;
  }

  throw new Error('the view did not settle');
});

test('a slide comment saves the visible area and its picture; the thumbnail opens the slide at that area', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'view1');
  const page = sender.page;
  const { caseId, slideId } = await caseWithSlide(page, groupId, `Synthetic view case ${Date.now()}`);

  // Open the slide, zoom and pan.
  await page.goto(`/cases/${caseId}/images/${slideId}`);
  const stage = page.getByTestId('slide-viewer');
  await expect(stage).toHaveAttribute('data-opened', 'true');
  // Zoom in twice at the centre and pan a little, so the whole window stays inside the picture (a window that sticks out is clipped to the image,
  // and restoring that clipped rectangle shows a little more than was clipped: the rectangle is kept whole, the window's shape is the viewer's).
  const box = (await stage.boundingBox())!;
  const centre = { x: box.width / 2, y: box.height / 2 };
  await stage.dblclick({ position: centre });
  await settledRegion(page);
  await stage.dblclick({ position: centre });
  await expect(stage).toHaveAttribute('data-zoomed', 'true');
  await settledRegion(page);
  await page.mouse.move(box.x + centre.x, box.y + centre.y);
  await page.mouse.down();
  await page.mouse.move(box.x + centre.x - 40, box.y + centre.y - 20, { steps: 8 });
  await page.mouse.up();
  const onScreen = await settledRegion(page);
  expect(onScreen.width).toBeLessThan(0.6);
  expect(onScreen.x).toBeGreaterThan(0);
  expect(onScreen.y).toBeGreaterThan(0);

  // Comment with the box ticked (the default).
  await page.keyboard.press('c');
  const panel = page.getByTestId('image-comments-panel');
  await expect(panel).toBeVisible();
  const field = page.getByLabel('Add a note on this image');
  await field.fill('Mitoses in this area.');
  const save = panel.getByTestId('save-view');
  await expect(save).toBeChecked();
  await panel.getByTestId('comment-send').click();
  await expect(panel.getByTestId('comment').filter({ hasText: 'Mitoses in this area.' })).toBeVisible();
  await expect(panel.getByTestId('comment').getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'crop');

  // The server's answer: the area and the stored picture (a JPEG that fits 150 x 150).
  const saved = (await apiCase(page, caseId)).comments.find((c) => c.text === 'Mitoses in this area.')!;
  expect(saved.documentId).toBe(slideId);
  expect(saved.viewRegion).not.toBeNull();
  const region = saved.viewRegion!;
  for (const key of ['x', 'y', 'width', 'height'] as const) expect(Math.abs(region[key] - onScreen[key])).toBeLessThan(1e-3);
  const jpeg = Buffer.from(region.thumbnail!, 'base64');
  expect([jpeg[0], jpeg[1]]).toEqual([0xff, 0xd8]);
  expect(jpeg.length).toBeLessThan(24 * 1024);

  // Reload on the case page: the comment shows the crop; a click opens the slide at the saved area.
  await page.goto(`/cases/${caseId}`);
  await page.reload();
  const thumbnail = page.getByTestId('discussion').getByTestId('comment').filter({ hasText: 'Mitoses in this area.' }).getByTestId('comment-thumbnail');
  await expect(thumbnail).toHaveAttribute('data-mode', 'crop');
  await thumbnail.click();
  await expect(page).toHaveURL(new RegExp(`/cases/${caseId}/images/${slideId}\\?view=${saved.id}$`));
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  const restored = await settledRegion(page);
  for (const key of ['x', 'y', 'width', 'height'] as const) expect(Math.abs(restored[key] - region[key])).toBeLessThan(1e-3);
});

test('a comment sent with the box unticked has no view, and the image panel lists This image only and Other comments sit below the viewer', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'view1b');
  const page = sender.page;
  const { caseId, slideId } = await caseWithSlide(page, groupId, `Synthetic split case ${Date.now()}`);

  // A comment on the case, made through the API, and one on the slide through the box with the view unticked.
  await page.evaluate(async (id) => {
    const response = await fetch(`/api/cases/${id}/comments`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text: 'Comment on the whole case.' }) });
    if (!response.ok) throw new Error(`comment answered ${response.status}`);
  }, caseId);
  await page.goto(`/cases/${caseId}/images/${slideId}`);
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.keyboard.press('c');
  const panel = page.getByTestId('image-comments-panel');
  await page.getByLabel('Add a note on this image').fill('Note on the slide only.');
  await panel.getByTestId('save-view').uncheck();
  await panel.getByTestId('comment-send').click();
  await expect(panel.getByTestId('comment').filter({ hasText: 'Note on the slide only.' })).toBeVisible();

  const stored = (await apiCase(page, caseId)).comments.find((c) => c.text === 'Note on the slide only.')!;
  expect(stored.viewRegion).toBeNull();

  // The panel over the slide lists this image only; "Other comments" is its own section below the viewer and the image strip, read-only.
  await expect(panel.getByRole('heading', { name: /^This image/ })).toBeVisible();
  const mine = panel.getByTestId('comment');
  await expect(mine).toHaveCount(1);
  await expect(mine.getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'image');
  await expect(panel).not.toContainText('Comment on the whole case.');
  await expect(panel.getByTestId('other-comments')).toHaveCount(0);
  const others = page.getByTestId('other-comments');
  await expect(others.getByRole('heading', { name: /^Other comments/ })).toBeVisible();
  await expect(others.getByTestId('other-comment')).toHaveCount(1);
  await expect(others.getByTestId('other-comment')).toContainText('Comment on the whole case.');
  await expect(others).not.toContainText('Note on the slide only.');
  await expect(others.locator('textarea, [data-testid="comment-box"], [data-testid="edit-comment"], [data-testid="delete-comment"]')).toHaveCount(0);
  const placed = await page.evaluate(() => {
    const strip = document.querySelector('[data-testid="image-strip"]')!;
    const section = document.querySelector('[data-testid="other-comments"]')!;
    const drawer = document.querySelector('[data-testid="image-comments-panel"]')!;
    return { belowStrip: !!(strip.compareDocumentPosition(section) & Node.DOCUMENT_POSITION_FOLLOWING), insidePanel: drawer.contains(section) };
  });
  expect(placed).toEqual({ belowStrip: true, insidePanel: false });
  // The picture of a comment sits at the right of its text.
  const picture = mine.getByTestId('comment-thumbnail');
  const [textBox, pictureBox] = await Promise.all([mine.locator('.tx').boundingBox(), picture.boundingBox()]);
  expect(pictureBox!.x).toBeGreaterThanOrEqual(textBox!.x + textBox!.width - 1);
  expect(Math.max(pictureBox!.width, pictureBox!.height)).toBeLessThanOrEqual(64);
});
