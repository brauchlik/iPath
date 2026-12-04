import { expect, test, type Page } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';
import { isSeedCase } from './seedCases';

// C1: the toolbar's one line with the arrow-down +n toggle on the case page, the group page and the image view, and the slide show
// over every viewable file of the case, folders included. Driven by API answers; the seed only guarantees content.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });
test.setTimeout(3 * 60_000);

interface Group { id: string; name: string }
interface Item { id: string; state: string }
interface Node { id: string; kind: string; title: string | null; image: { id: string } | null; children: Node[] }
interface Details { id: string; title: string; groupId: string; documents: Node[] }

const api = <T>(page: Page, path: string) =>
  page.evaluate(async (p) => (await fetch(p)).json(), path) as Promise<T>;

async function signIn(page: Page) {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
}

const steps = (nodes: Node[], folder: string | null = null): { id: string; folder: string | null }[] =>
  nodes.flatMap((n) => (n.kind === 'Folder' ? steps(n.children, n.title ?? '') : n.kind === 'Image' && n.image ? [{ id: n.image.id, folder }] : []));

// A published case of the development seed (other specs add and change cases in the same groups) with an image at the root and one inside a folder, so the show has to step into the folder.
async function caseWithFolderImages(page: Page): Promise<Details> {
  for (const group of await api<Group[]>(page, '/api/groups')) {
    const items = (await api<{ items: Item[] }>(page, `/api/groups/${group.id}/cases?pageSize=100`)).items;
    for (const item of items.filter((c) => c.state === 'Published')) {
      const details = await api<Details>(page, `/api/cases/${item.id}`);
      if (!isSeedCase(details)) continue;
      const all = steps(details.documents);
      if (all.some((s) => s.folder !== null) && all.some((s) => s.folder === null)) return details;
    }
  }
  throw new Error('no published case with images at the root and in a folder');
}

const squeeze = (page: Page) => page.addStyleTag({ content: '.winblock { max-width: 270px !important; }' });

async function checkToggle(page: Page) {
  const toolbar = page.getByTestId('block-actions').getByRole('toolbar');
  const toggle = page.getByTestId('more-actions');
  await expect(toggle).toBeVisible();
  await expect(toggle).toHaveAttribute('aria-expanded', 'false');
  await expect(toggle).toContainText(/^\s*\+\d+\s*$/);
  await expect(toggle.locator('svg[data-icon="expand_more"]')).toBeVisible();
  const firstLine = await toolbar.locator('.tb:not(.more)').first().boundingBox();
  const hiddenOne = toolbar.locator('.tb:not(.more)').last();
  await expect(hiddenOne).toBeHidden();

  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-expanded', 'true');
  await expect(toggle).toContainText(/Less/);
  await expect(toggle.locator('svg[data-icon="expand_less"]')).toBeVisible();
  await expect(hiddenOne).toBeVisible();
  const again = await toolbar.locator('.tb:not(.more)').first().boundingBox();
  expect(again?.y, 'line 1 does not move').toBe(firstLine?.y);

  await toggle.click();
  await expect(hiddenOne).toBeHidden();
}

test('toolbar: case page, group page and image view show one line and a +n toggle that opens the rest', async ({ page }) => {
  await signIn(page);
  const details = await caseWithFolderImages(page);
  const first = steps(details.documents)[0]!;

  await page.goto(`/cases/${details.id}`);
  await expect(page.getByRole('heading', { level: 1, name: details.title })).toBeVisible();
  await expect(page.getByTestId('more-actions')).toBeHidden();
  await squeeze(page);
  await checkToggle(page);

  await page.goto(`/cases/${details.id}/images/${first.id}`);
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await squeeze(page);
  await checkToggle(page);

  await page.goto(`/groups/${details.groupId}`);
  await expect(page.getByTestId('case-list')).toBeVisible();
  await squeeze(page);
  await checkToggle(page);
});

test('toolbar: on the phone the toggle shows the icon only, the count is in its name, and it is not a menu', async ({ page }) => {
  await signIn(page);
  const details = await caseWithFolderImages(page);
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto(`/cases/${details.id}`);
  await expect(page.getByRole('heading', { level: 1, name: details.title })).toBeVisible();
  const toggle = page.getByTestId('more-actions');
  await expect(toggle).toBeVisible();
  await expect(toggle).toHaveAttribute('aria-label', /\(\d+ more\)/);
  await expect(toggle.locator('.lbl')).toBeHidden();
  await expect(toggle.locator('svg[data-icon="expand_more"]')).toBeVisible();
  await expect(page.getByRole('menu')).toHaveCount(0);
  await toggle.click();
  await expect(toggle.locator('svg[data-icon="expand_less"]')).toBeVisible();
});

test('slide show: starts on the first image, steps into a folder, shows the place, Esc returns to the case page', async ({ page }) => {
  await signIn(page);
  const details = await caseWithFolderImages(page);
  const all = steps(details.documents);

  await page.goto(`/cases/${details.id}`);
  await expect(page.getByRole('heading', { level: 1, name: details.title })).toBeVisible();
  await page.getByTestId('block-actions').getByRole('button', { name: 'Fullscreen' }).click();
  await expect(page.getByTestId('focus-view')).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/images/${all[0]!.id}\\?focus=1&show=1$`));
  const place = page.getByTestId('focus-place');
  await expect(place).toHaveText(`${all[0]!.folder ?? 'Images'} · 1 / ${all.length}`);

  for (let i = 1; i < all.length; i++) {
    await page.keyboard.press('ArrowRight');
    await expect(page).toHaveURL(new RegExp(`/images/${all[i]!.id}\\?focus=1&show=1$`));
    await expect(place).toHaveText(`${all[i]!.folder ?? 'Images'} · ${i + 1} / ${all.length}`);
  }

  await page.keyboard.press('Escape');
  await expect(page.getByTestId('focus-view')).toHaveCount(0);
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}$`));
});

test('focus view from an image keeps that image\'s level (no slide show)', async ({ page }) => {
  await signIn(page);
  const details = await caseWithFolderImages(page);
  const inFolder = steps(details.documents).find((s) => s.folder !== null)!;
  const level = steps(details.documents).filter((s) => s.folder === inFolder.folder);

  await page.goto(`/cases/${details.id}/images/${inFolder.id}`);
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.keyboard.press('f');
  await expect(page.getByTestId('focus-view')).toBeVisible();
  await expect(page).toHaveURL(/\?focus=1$/);
  await expect(page.getByTestId('focus-place')).toHaveCount(0);
  await expect(page.getByTestId('focus-strip').locator('li')).toHaveCount(level.length);
});

test('Fullscreen in the image view opens the focus view on that image: Esc returns to it', async ({ page }) => {
  await signIn(page);
  const details = await caseWithFolderImages(page);
  const image = steps(details.documents).find((s) => s.folder !== null)!;

  await page.goto(`/cases/${details.id}/images/${image.id}`);
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.getByTestId('block-actions').getByRole('button', { name: 'Fullscreen' }).click();
  await expect(page.getByTestId('focus-view')).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}/images/${image.id}[?]focus=1$`));
  await expect(page.getByTestId('focus-place')).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(page.getByTestId('focus-view')).toHaveCount(0);
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}/images/${image.id}$`));
});

// MOB6: the full-screen button is the picture's top right icon; the comments panel (c) slides in over the same side of the picture and must not cover it.
test('image view: the full-screen button stays free while the comments panel is open', async ({ page }) => {
  await signIn(page);
  const details = await caseWithFolderImages(page);
  const image = steps(details.documents)[0]!;

  await page.goto(`/cases/${details.id}/images/${image.id}`);
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  const button = page.getByTestId('focus-open');
  await expect(button).toBeVisible();

  const covered = async () => button.evaluate((el) => {
    const rect = el.getBoundingClientRect();
    const hit = document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
    return !(hit === el || el.contains(hit));
  });
  expect(await covered(), 'closed panel').toBe(false);

  await page.keyboard.press('c');
  await expect(page.getByTestId('image-comments-panel')).toBeVisible();
  expect(await covered(), 'open panel does not cover the button').toBe(false);
  // The zoom buttons beside it stay reachable too.
  const zoomIn = page.getByTestId('zoom-in');
  await expect(zoomIn).toBeVisible();
  expect(await zoomIn.evaluate((el) => {
    const rect = el.getBoundingClientRect();
    const hit = document.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
    return hit === el || el.contains(hit);
  }), 'open panel does not cover the zoom button').toBe(true);

  // And the button still works with the panel open.
  await button.click();
  await expect(page.getByTestId('focus-view')).toBeVisible();
});

// MOB7: the focus view of the web: a step hides the old picture at once and shows the loading state until the new picture's first tiles are in
// (the shared SlideViewer, as in the app). The new picture's request is held back by the test.
test('focus view: a step hides the old picture at once and shows the loading state until the new picture is drawn', async ({ page }) => {
  await signIn(page);
  const details = await caseWithFolderImages(page);
  const all = steps(details.documents);
  // Every other picture is held back from the start: the full-screen view preloads its neighbours as soon as it opens, so a rule added only before the step
  // would come too late (the neighbour is already on its way or in hand and the loading state would last only as long as the network takes).
  let release!: () => void;
  const gate = new Promise<void>((resolve) => { release = resolve; });
  await page.route(/\/api\/images\/[0-9a-f-]{36}$/, async (route) => {
    if (route.request().url().endsWith(`/api/images/${all[0]!.id}`)) {
      await route.continue();
      return;
    }
    await gate;
    await route.continue().catch(() => undefined);
  });
  await page.goto(`/cases/${details.id}/images/${all[0]!.id}?focus=1&show=1`);
  const viewer = page.getByTestId('focus-view').getByTestId('slide-viewer');
  await expect(viewer).toHaveAttribute('data-shown', 'true');
  await expect(viewer).toHaveAttribute('data-state', 'ready');

  await page.keyboard.press('ArrowRight');
  await expect(viewer).toHaveAttribute('data-state', 'loading');
  await expect(viewer).toHaveAttribute('data-opened', 'false');
  const loading = page.getByTestId('viewer-loading');
  await expect(loading).toBeVisible();
  await expect(page.getByTestId('viewer-status')).toHaveText('Loading the picture…');

  // The old picture is gone: the stage is black around the ring (a screenshot, read back through a canvas; nothing of the first picture is left).
  const dark = await page.evaluate(async (b64) => {
    const bytes = Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
    const bitmap = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
    const canvas = document.createElement('canvas');
    canvas.width = bitmap.width;
    canvas.height = bitmap.height;
    const context = canvas.getContext('2d') as CanvasRenderingContext2D;
    context.drawImage(bitmap, 0, 0);
    const scale = bitmap.width / window.innerWidth;
    return [[0.3, 0.4], [0.3, 0.6], [0.7, 0.4], [0.7, 0.6], [0.5, 0.3], [0.5, 0.7]].every(([fx, fy]) => {
      const d = context.getImageData(Math.round(window.innerWidth * fx! * scale), Math.round(window.innerHeight * fy! * scale), 1, 1).data;
      return (d[0] ?? 255) < 30 && (d[1] ?? 255) < 30 && (d[2] ?? 255) < 30;
    });
  }, (await page.screenshot()).toString('base64'));
  expect(dark, 'nothing of the old picture is on screen while the new one loads').toBe(true);

  release();
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await expect(loading).toHaveCount(0);
});
