import type { Page } from '@playwright/test';
import { control, expect, pairByTyping, resetStub, stubLog, test, watchPage } from './helpers';

// MOB7: The maintainer's phone test. Thumbnails in the app (the real server hands out absolute addresses), a visible loading and error state when paging in full
// screen with the neighbours loaded only after the current picture is shown, a "‹ Case" link back to the case overview, long file names on one line.

// `before` changes the stand-in before the app pairs (the first sync stores the case as it is then).
async function openCase(page: Page, size = { width: 390, height: 844 }, before?: () => Promise<void>, tiles = 3) {
  await resetStub(page);
  if (before) await before();
  await page.setViewportSize(size);
  await pairByTyping(page);
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.getByTestId('case-title')).toHaveText('Synthetic case: new');
  await expect(page.locator('.gtiles > li')).toHaveCount(tiles);
}

for (const relative of [false, true]) {
  test(`thumbnails_TilesAndStrip_AreShown_${relative ? 'RelativeAddresses' : 'AbsoluteAddressesLikeTheRealServer'}`, async ({ page }) => {
    await openCase(page, undefined, relative ? () => control(page, { action: 'relativeAddresses', value: true }) : undefined);
    // Every tile of the case page (two images and a slide) shows its small thumbnail, a decoded picture and not the placeholder.
    const thumbs = page.locator('.gtiles a.th img');
    await expect(thumbs).toHaveCount(3);
    await expect.poll(() => thumbs.evaluateAll((all) => all.every((img) => (img as HTMLImageElement).naturalWidth > 0))).toBe(true);
    await expect(page.locator('.gtiles a.th [data-testid="image-unavailable"], .gtiles a.th .unavail')).toHaveCount(0);
    // Open a file: the strip under the viewer shows every thumbnail too.
    await page.locator('.gtiles a.th').first().click();
    const strip = page.locator('[data-testid="image-strip"] img');
    await expect(strip).toHaveCount(3);
    await expect.poll(() => strip.evaluateAll((all) => all.every((img) => (img as HTMLImageElement).naturalWidth > 0))).toBe(true);
    // The requests of the thumbnails carry the header and go to the paired server only, as a path.
    const log = await stubLog(page);
    const requested = log.filter((e) => /\/thumbnails\/small$/.test(e.path));
    expect(requested.length).toBeGreaterThanOrEqual(3);
    expect(requested.every((e) => e.authorization?.startsWith('Bearer '))).toBe(true);
  });
}

// ---- 1. Paging in full screen: loading state, error state, neighbours only after the current picture is shown ----

const file = { overview: '0192d000-0000-7000-8000-000000000001', detail: '0192d000-0000-7000-8000-000000000002', slide: '0192d000-0000-7000-8000-000000000003', odd: '0192d000-0000-7000-8000-000000000009' };

// The colour on screen at a point (a screenshot read back through a canvas); the stand-in's pictures have known colours.
async function colourAt(page: Page, x: number, y: number): Promise<[number, number, number]> {
  const shot = (await page.screenshot()).toString('base64');
  return page.evaluate(async ({ b64, px, py }) => {
    const bytes = Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
    const bitmap = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
    const canvas = document.createElement('canvas');
    canvas.width = bitmap.width;
    canvas.height = bitmap.height;
    const context = canvas.getContext('2d') as CanvasRenderingContext2D;
    context.drawImage(bitmap, 0, 0);
    const scale = bitmap.width / window.innerWidth;
    const d = context.getImageData(Math.round(px * scale), Math.round(py * scale), 1, 1).data;
    return [d[0] ?? 0, d[1] ?? 0, d[2] ?? 0] as [number, number, number];
  }, { b64: shot, px: x, py: y });
}
const isBlack = (c: number[]) => c.every((v) => v < 40);
const isPink = (c: number[]) => Math.abs((c[0] ?? 0) - 200) < 40 && Math.abs((c[1] ?? 0) - 90) < 40 && Math.abs((c[2] ?? 0) - 140) < 40;
const isBlue = (c: number[]) => Math.abs((c[0] ?? 0) - 90) < 40 && Math.abs((c[2] ?? 0) - 200) < 40;

// Opens the file of the tile in the inline viewer and then full screen, and waits until its picture is shown.
// `rules` are put on the stand-in after the inline picture is shown and before full screen opens, so they meet the neighbour preload as well.
async function openFullScreen(page: Page, tile: number, rules: Record<string, unknown>[] = []) {
  await page.locator('.gtiles a.th').nth(tile).click();
  await expect(page.getByTestId('image-viewer').getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  for (const rule of rules) await control(page, { action: 'rule', ...rule });
  await page.getByTestId('focus-open').tap();
  const focus = page.getByTestId('focus-view');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  return focus;
}

const picturesRequested = async (page: Page, id: string) => (await stubLog(page)).filter((e) => e.path === `/api/images/${id}` || e.path.startsWith(`/api/images/${id}/thumbnails/large`));

test('paging_FullScreen_NextHidesTheOldPictureAtOnce_ShowsLoading_ThenTheNewPicture', async ({ page }) => {
  await openCase(page);
  const focus = await openFullScreen(page, 0, [{ match: `^/api/images/${file.detail}$`, hold: true }]);
  const viewer = focus.getByTestId('slide-viewer');
  // The first picture (pink) is on screen: a point beside the middle, clear of the spinner place and of the arrows.
  const at = { x: 195 - 90, y: 422 };
  expect(isPink(await colourAt(page, at.x, at.y)), 'the first picture is pink').toBe(true);

  await focus.getByTestId('focus-next').tap();
  // At once: the old picture is gone (black), the loading state is there with a status text a screen reader finds; the position already names the new file.
  await expect(viewer).toHaveAttribute('data-state', 'loading');
  await expect(focus.getByTestId('viewer-loading')).toBeVisible();
  await expect(focus.getByTestId('viewer-status')).toHaveText('Loading the picture…');
  await expect(focus.getByTestId('focus-position')).toHaveText('2 / 3');
  expect(isBlack(await colourAt(page, at.x, at.y)), 'the old picture is not on screen while the new one loads').toBe(true);
  await control(page, { action: 'release' });
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await expect(focus.getByTestId('viewer-loading')).toHaveCount(0);
  await expect.poll(async () => isBlue(await colourAt(page, 195 - 30, 422))).toBe(true);
});

test('paging_FullScreen_APictureThatFails_ShowsAShortTextAndRetry_NotABlackScreenForever', async ({ page }) => {
  await openCase(page);
  const focus = await openFullScreen(page, 0, [{ match: `^/api/images/${file.detail}$`, status: 500 }]);
  const viewer = focus.getByTestId('slide-viewer');
  await focus.getByTestId('focus-next').tap();
  await expect(viewer).toHaveAttribute('data-state', 'failed');
  const failed = focus.getByTestId('viewer-failed');
  await expect(failed).toBeVisible();
  // Short, plain, no technical text (no status code, no address, no word of the exception).
  await expect(failed).toContainText('This file could not be opened in the viewer.');
  expect(await failed.innerText()).not.toMatch(/500|HTTP|api\/|Error|Stub/i);
  const retry = focus.getByTestId('viewer-retry');
  const box = (await retry.boundingBox())!;
  expect(box.height).toBeGreaterThanOrEqual(44);
  // The way on is still there: previous and next keep working, the retry works once the file does.
  await expect(focus.getByTestId('focus-previous')).toBeVisible();
  await control(page, { action: 'clearRules' });
  await retry.tap();
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await expect.poll(async () => isBlue(await colourAt(page, 195 - 30, 422))).toBe(true);
});

test('paging_FullScreen_ASlideWhoseDescriptorOrTilesFail_ShowsTheErrorStateAndRetry', async ({ page }) => {
  await openCase(page, undefined, () => control(page, { action: 'noStore', value: true }));
  const focus = await openFullScreen(page, 1);
  const viewer = focus.getByTestId('slide-viewer');
  // The descriptor ("info") is held, then answers: loading, then the slide.
  await control(page, { action: 'rule', match: '/dzi$', hold: true });
  await focus.getByTestId('focus-next').tap();
  await expect(viewer).toHaveAttribute('data-state', 'loading');
  await control(page, { action: 'release' });
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await focus.getByTestId('focus-previous').tap();
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  // The descriptor fails.
  await control(page, { action: 'clearRules' });
  await control(page, { action: 'rule', match: '/dzi$', status: 500 });
  await focus.getByTestId('focus-next').tap();
  await expect(viewer).toHaveAttribute('data-state', 'failed');
  await control(page, { action: 'clearRules' });
  await focus.getByTestId('viewer-retry').tap();
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  // The tiles fail (the descriptor is fine): the viewer is open but nothing would ever draw, so it says so.
  await focus.getByTestId('focus-previous').tap();
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await control(page, { action: 'rule', match: '/dzi_files/', status: 500 });
  await focus.getByTestId('focus-next').tap();
  await expect(viewer).toHaveAttribute('data-state', 'failed');
  await control(page, { action: 'clearRules' });
  await focus.getByTestId('viewer-retry').tap();
  await expect(viewer).toHaveAttribute('data-state', 'ready');
});

test('paging_FullScreen_OneTileFailsOnce_TheSlideIsStillShown_NotTheErrorState', async ({ page }) => {
  await openCase(page, undefined, () => control(page, { action: 'noStore', value: true }));
  // One of the slide's tiles fails once (a 502 on a phone network), the others arrive: the slide is shown.
  const focus = await openFullScreen(page, 2, [{ match: '/dzi_files/', status: 500, times: 1 }]);
  const viewer = focus.getByTestId('slide-viewer');
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await page.waitForTimeout(500);
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await expect(focus.getByTestId('viewer-failed')).toHaveCount(0);
});

test('preload_Neighbours_StartOnlyAfterTheCurrentPictureIsShown_OneStepEachWay_EachPictureFetchedOnce', async ({ page }) => {
  await openCase(page, undefined, () => control(page, { action: 'oddImage', value: true }), 4);
  // Files: Overview (image), Detail (image), Slide (a slide: it is never preloaded), Odd type (an image shown from its large thumbnail).
  // Full screen opens on the slide, whose descriptor is slow: the neighbours (Detail before it, Odd after it) must wait for it.
  await page.locator('.gtiles a.th').nth(2).click();
  await expect(page.getByTestId('image-viewer').getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  const before = (await stubLog(page)).length;
  await control(page, { action: 'rule', match: '/dzi$', hold: true });
  await page.getByTestId('focus-open').tap();
  const focus = page.getByTestId('focus-view');
  const viewer = focus.getByTestId('slide-viewer');
  await expect(viewer).toHaveAttribute('data-state', 'loading');
  // The descriptor request is at the stand-in and held: the current picture cannot be shown, so nothing may have asked for a neighbour yet.
  const images = async () => (await stubLog(page)).slice(before).filter((e) => e.path.startsWith('/api/images/')).map((e) => e.path);
  await expect.poll(async () => (await stubLog(page)).slice(before).some((e) => e.rule === 'hold')).toBe(true);
  expect(await images(), 'no neighbour is fetched while the current one is loading').toEqual([]);
  await control(page, { action: 'release' });
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  // Now, and not before: one step each way, once each. The first file is two steps away.
  await expect.poll(async () => (await images()).length).toBe(2);
  await page.waitForTimeout(400);
  expect((await images()).sort()).toEqual([`/api/images/${file.detail}`, `/api/images/${file.odd}/thumbnails/large`].sort());

  // Next (the odd image): the preloaded picture is taken, no second request; the slide before it is not an image request.
  await focus.getByTestId('focus-next').tap();
  await expect(focus.getByTestId('focus-position')).toHaveText('4 / 4');
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await page.waitForTimeout(400);
  expect((await images()).length, 'the held picture is used, nothing new is fetched').toBe(2);
  // Back to the slide: the odd image (it was looked at, and stays held as a neighbour) is not fetched again. Detail was only ever preloaded: it was let go when the odd image
  // was shown (not a neighbour then) and, never shown, it is not in the offline copy either, so it is asked for once more now that it is a neighbour again.
  await focus.getByTestId('focus-previous').tap();
  await expect(focus.getByTestId('focus-position')).toHaveText('3 / 4');
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await expect.poll(async () => (await picturesRequested(page, file.detail)).length).toBe(2);
  await page.waitForTimeout(400);
  expect((await picturesRequested(page, file.odd)).length, 'the odd image is not fetched twice').toBe(1);
  expect((await images()).length).toBe(3);
  // One more to Detail: held, taken, no new request. Only now the first file is one step away.
  await focus.getByTestId('focus-previous').tap();
  await expect(focus.getByTestId('focus-position')).toHaveText('2 / 4');
  await expect(viewer).toHaveAttribute('data-state', 'ready');
  await expect.poll(async () => (await picturesRequested(page, file.overview)).length).toBe(1);
  await page.waitForTimeout(400);
  expect((await picturesRequested(page, file.detail)).length, 'Detail was fetched by the preload (twice: see above), the held one is taken, no third request').toBe(2);
  expect((await picturesRequested(page, file.odd)).length).toBe(1);
  // Every request carried the header and went to the paired server.
  expect((await stubLog(page)).filter((e) => e.path.startsWith('/api/images/')).every((e) => e.authorization?.startsWith('Bearer '))).toBe(true);
});

// ---- 3. "‹ Case": from an open image, and from full screen, straight to the case overview ----

// Where the link is and what is on top of it, as the person sees it (nothing scrolled by the test).
async function linkState(page: Page, testId: string) {
  return page.evaluate((id) => {
    const link = document.querySelector<HTMLElement>(`[data-testid="${id}"]`);
    if (!link) return null;
    const r = link.getBoundingClientRect();
    const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    const bar = document.querySelector('.m-bar, header')?.getBoundingClientRect();
    const zoom = document.querySelector('.zctl')?.getBoundingClientRect();
    return {
      height: r.height,
      width: r.width,
      inside: r.left >= 0 && r.top >= 0 && r.right <= window.innerWidth && r.bottom <= window.innerHeight,
      covered: top !== link && !link.contains(top),
      overlapsZoom: zoom && id === 'back-to-case' ? !(zoom.right <= r.left || zoom.left >= r.right || zoom.bottom <= r.top || zoom.top >= r.bottom) : false,
      underBar: bar ? r.top < bar.bottom - 1 && r.bottom > bar.top : false,
      text: link.textContent?.replace(/\s+/g, ' ').trim() ?? '',
      overflowX: document.documentElement.scrollWidth > window.innerWidth,
    };
  }, testId);
}

for (const size of [{ width: 390, height: 844 }, { width: 844, height: 390 }]) {
  test(`caseLink_InlineViewerAndFullScreen_IsVisibleBigAndFree_${size.width}x${size.height}`, async ({ page }) => {
    await openCase(page, size);
    await page.locator('.gtiles a.th').nth(1).click();
    await expect(page.getByTestId('image-viewer')).toBeVisible();
    const inline = await linkState(page, 'back-to-case');
    expect(inline, 'the link exists above the open file').not.toBeNull();
    expect(inline!.height).toBeGreaterThanOrEqual(48);
    expect(inline!.inside, 'inside the screen').toBe(true);
    expect(inline!.covered, 'not covered').toBe(false);
    expect(inline!.underBar, 'not under the app bar').toBe(false);
    expect(inline!.overlapsZoom, 'does not sit on the zoom buttons').toBe(false);
    expect(inline!.text).toMatch(/^Case/);
    await expect(page.getByTestId('back-to-case')).toHaveAttribute('title', 'Synthetic case: new');
    expect(inline!.overflowX, 'the page does not scroll sideways').toBe(false);
    await expect(page.getByTestId('back-to-case')).toHaveAccessibleName(/Back to the case overview: Synthetic case: new/);

    await page.getByTestId('focus-open').tap();
    const focus = page.getByTestId('focus-view');
    await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
    const full = await linkState(page, 'focus-top-case');
    expect(full, 'the link exists in full screen').not.toBeNull();
    expect(full!.height).toBeGreaterThanOrEqual(48);
    expect(full!.inside).toBe(true);
    expect(full!.covered, 'not covered by the title shade or the close button').toBe(false);
    expect(full!.text).toMatch(/^Case$/);
    // Next to the close button, which stays "leave full screen": both are 48 px and neither covers the other.
    const close = (await focus.getByTestId('focus-top-close').boundingBox())!;
    const caseBox = (await focus.getByTestId('focus-top-case').boundingBox())!;
    expect(close.height).toBeGreaterThanOrEqual(48);
    expect(caseBox.x + caseBox.width, 'left of the close button').toBeLessThanOrEqual(close.x + 0.5);
    expect(Math.abs(caseBox.y - close.y)).toBeLessThan(2);
  });
}

// Back from the case overview leaves the case to the list, as it does when no file was ever opened: the control, then both ways in.
test('caseLink_OneTapToTheOverview_FromInlineViewer_AndFromFullScreenAfterPaging_BackLeavesTheCaseNormally', async ({ page }) => {
  await openCase(page);
  const overviewUrl = page.url();
  expect(overviewUrl).toMatch(/#\/cases\/[^/]+$/);
  await page.goBack();
  await expect(page.getByTestId('list-screen')).toBeVisible();
  const listUrl = page.url();
  await page.goForward();
  await expect(page.getByTestId('gallery')).toBeVisible();

  // The inline viewer, after a step with the arrow (a replace).
  await page.locator('.gtiles a.th').first().click();
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await page.getByTestId('image-next').click();
  await expect(page.getByTestId('image-position')).toContainText('2 / 3');
  await page.getByTestId('back-to-case').tap();
  await expect(page).toHaveURL(overviewUrl);
  await expect(page.getByTestId('image-viewer')).toHaveCount(0);
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  await page.goBack();
  await expect(page).toHaveURL(listUrl);
  await expect(page.getByTestId('list-screen')).toBeVisible();

  // Full screen after paging: open file, full screen, page twice, "‹ Case": the overview, no full screen, no image view, and Back leaves the case.
  await page.goForward();
  await expect(page.getByTestId('gallery')).toBeVisible();
  await page.locator('.gtiles a.th').first().click();
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await page.getByTestId('focus-open').tap();
  const focus = page.getByTestId('focus-view');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  await focus.getByTestId('focus-next').tap();
  await expect(focus.getByTestId('focus-position')).toHaveText('2 / 3');
  await focus.getByTestId('focus-next').tap();
  await expect(focus.getByTestId('focus-position')).toHaveText('3 / 3');
  await focus.getByTestId('focus-top-case').tap();
  await expect(focus).toHaveCount(0);
  await expect(page).toHaveURL(overviewUrl);
  await expect(page.getByTestId('image-viewer')).toHaveCount(0);
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  await page.goBack();
  await expect(page).toHaveURL(listUrl);
  await expect(page.getByTestId('list-screen')).toBeVisible();
  // Forward again is the overview, not a file or full screen that was left behind.
  await page.goForward();
  await expect(page).toHaveURL(overviewUrl);
  await expect(page.getByTestId('gallery')).toBeVisible();
});

// Fix round (S1): a double tap on "‹ Case" is a double tap, not two steps back. Inline: a double click. In full screen the control sits where the app bar's Home link is
// once the overview shows, so the second tap must not reach it either. Whatever the gap, the person ends on the case overview and Back leaves to the list.
async function expectOnOverviewOnly(page: Page, overviewUrl: string, listUrl: string) {
  await page.waitForTimeout(800);
  await expect(page).toHaveURL(overviewUrl);
  await expect(page.getByTestId('home-screen')).toHaveCount(0);
  await expect(page.getByTestId('list-screen')).toHaveCount(0);
  await expect(page.getByTestId('gallery')).toBeVisible();
  await expect(page.getByTestId('focus-view')).toHaveCount(0);
  await page.goBack();
  await expect(page).toHaveURL(listUrl);
  await expect(page.getByTestId('list-screen')).toBeVisible();
}

test('caseLink_DoubleClickOnTheInlineLink_EndsOnTheOverview_OneLevelBackOnly', async ({ page }) => {
  await openCase(page);
  const overviewUrl = page.url();
  await page.goBack();
  const listUrl = page.url();
  await page.goForward();
  await expect(page.getByTestId('gallery')).toBeVisible();
  await page.locator('.gtiles a.th').first().click();
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await page.getByTestId('back-to-case').dblclick();
  await expectOnOverviewOnly(page, overviewUrl, listUrl);
});

for (const gap of ['synchronous', 50, 150, 300] as const) {
  test(`caseLink_TwoTapsInFullScreen_${gap}ms_EndOnTheOverview_NotOnHome`, async ({ page }) => {
    await openCase(page);
    const overviewUrl = page.url();
    await page.goBack();
    const listUrl = page.url();
    await page.goForward();
    await expect(page.getByTestId('gallery')).toBeVisible();
    await page.locator('.gtiles a.th').first().click();
    await expect(page.getByTestId('image-viewer')).toBeVisible();
    await page.getByTestId('focus-open').tap();
    const focus = page.getByTestId('focus-view');
    await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
    await focus.getByTestId('focus-next').tap();
    await expect(focus.getByTestId('focus-position')).toHaveText('2 / 3');
    const box = (await focus.getByTestId('focus-top-case').boundingBox())!;
    const at = { x: box.x + box.width / 2, y: box.y + box.height / 2 };
    if (gap === 'synchronous') {
      await focus.getByTestId('focus-top-case').evaluate((el) => {
        (el as HTMLElement).click();
        (el as HTMLElement).click();
      });
    } else {
      await page.touchscreen.tap(at.x, at.y);
      await page.waitForTimeout(gap);
      await page.touchscreen.tap(at.x, at.y);
    }

    await expectOnOverviewOnly(page, overviewUrl, listUrl);
  });
}

test('caseLink_FullScreenOnATablet_TheButtonIsAtLeast48High_AndFree', async ({ page }) => {
  await openCase(page, { width: 1024, height: 768 });
  await page.locator('.gtiles a.th').nth(1).click();
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await page.getByTestId('focus-open').click();
  const focus = page.getByTestId('focus-view');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  const button = focus.getByTestId('focus-case');
  await expect(button, 'the title bar of a tablet holds the button').toBeVisible();
  const box = (await button.boundingBox())!;
  expect(box.height).toBeGreaterThanOrEqual(48);
  const bar = (await focus.getByTestId('focus-bar').boundingBox())!;
  expect(box.y).toBeGreaterThanOrEqual(bar.y);
  expect(box.y + box.height, 'inside the bar').toBeLessThanOrEqual(bar.y + bar.height);
  const stage = (await focus.locator('.fstage').boundingBox())!;
  expect(stage.y, 'the picture starts under the bar').toBeGreaterThanOrEqual(bar.y + bar.height - 0.5);
  const covered = await button.evaluate((el) => {
    const r = el.getBoundingClientRect();
    const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return top !== el && !el.contains(top);
  });
  expect(covered).toBe(false);
  expect((await focus.getByTestId('focus-close').boundingBox())!.height, 'the close button next to it is as big').toBeGreaterThanOrEqual(48);
  await button.click();
  await expect(focus).toHaveCount(0);
  await expect(page.getByTestId('gallery')).toBeVisible();
});

// Fix round (S3): the lock screen replaces the case screen and brings it back mounted again on the same address. "‹ Case" must still go to the overview's own
// history entry (no file or full-screen entry left behind), because the entries themselves know where the overview is.
test('caseLink_AfterTheLockScreenMountedTheCaseAgain_StillGoesToTheOverview_BackLeavesTheCase', async ({ page }) => {
  await page.clock.install();
  await resetStub(page);
  await page.setViewportSize({ width: 390, height: 844 });
  await pairByTyping(page);
  await page.getByTestId('open-settings').click();
  await page.getByTestId('debug-lock').fill('1');
  await page.getByTestId('debug-lock').dispatchEvent('change');
  await page.getByTestId('back').click();
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.getByTestId('case-title')).toHaveText('Synthetic case: new');
  const overviewUrl = page.url();
  await page.getByTestId('back').click();
  const listUrl = page.url();
  await page.goForward();
  await expect(page.getByTestId('gallery')).toBeVisible();
  await page.locator('.gtiles a.th').first().click();
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await page.getByTestId('focus-open').tap();
  const focus = page.getByTestId('focus-view');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  const fullScreenUrl = page.url();

  await page.clock.fastForward('02:00');
  await expect(page.getByTestId('lock-screen')).toBeVisible();
  await expect(page.getByTestId('case-screen')).toHaveCount(0);
  await page.getByTestId('lock-connect').click();
  await expect(page.getByTestId('lock-screen')).toHaveCount(0);
  // The same address, the screen is new: full screen is open again.
  await expect(page).toHaveURL(fullScreenUrl);
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  await focus.getByTestId('focus-top-case').tap();
  await expect(focus).toHaveCount(0);
  await expect(page).toHaveURL(overviewUrl);
  await expect(page.getByTestId('image-viewer')).toHaveCount(0);
  await page.goBack();
  await expect(page).toHaveURL(listUrl);
  await expect(page.getByTestId('list-screen')).toBeVisible();
});

test('caseLink_FullScreenCloseButtonAndBack_StillLeaveOnTheFileLastSeen', async ({ page }) => {
  await openCase(page);
  await page.locator('.gtiles a.th').first().click();
  await page.getByTestId('focus-open').tap();
  const focus = page.getByTestId('focus-view');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  await focus.getByTestId('focus-next').tap();
  await expect(focus.getByTestId('focus-position')).toHaveText('2 / 3');
  await focus.getByTestId('focus-top-close').tap();
  await expect(focus).toHaveCount(0);
  await expect(page.getByTestId('image-position')).toContainText('2 / 3');
});

// ---- 4. Long file names on one line ----

const longName = 'B26-04711_A3_p120_20x_synthetic_very_long_file_name_that_goes_on_and_on_and_on';

// One line: the element is not taller than its own line height, and the name is complete in the DOM and in its title.
async function oneLine(page: Page, selector: string) {
  return page.locator(selector).evaluateAll((all) => all.map((el) => {
    const style = getComputedStyle(el);
    const line = style.lineHeight === 'normal' ? parseFloat(style.fontSize) * 1.4 : parseFloat(style.lineHeight);
    const rect = el.getBoundingClientRect();
    return { text: el.textContent ?? '', title: el.getAttribute('title') ?? el.closest('[title]')?.getAttribute('title') ?? '', height: rect.height, line, right: rect.right };
  }));
}

const widths = [{ width: 360, height: 800 }, { width: 390, height: 844 }, { width: 412, height: 915 }, { width: 844, height: 390 }, { width: 1280, height: 800 }];
for (const size of widths) {
  test(`names_GalleryTilesAndStrip_LongNamesAreOneLine_ExtensionKept_PageDoesNotGrow_${size.width}x${size.height}`, async ({ page }) => {
    await openCase(page, size, () => control(page, { action: 'longNames', value: true }), 5);
    const noSideScroll = () => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
    expect(await noSideScroll(), 'the page has no horizontal scroll').toBe(true);

    // Every name in the tiles is one line: the stem is cut, the extension is whole and inside its tile, the whole name is in the DOM and in the title.
    const names = await oneLine(page, '.gtiles .th .cap .fname1');
    expect(names.length).toBe(4);
    for (const n of names) {
      expect(n.height, `"${n.text}" is one line`).toBeLessThanOrEqual(n.line + 1);
    }

    expect(names.map((n) => n.text)).toEqual([`${longName}.jpg`, `${longName}.ome.tiff`, longName, 'short.png']);
    expect(names.map((n) => n.title)).toEqual(names.map((n) => n.text));
    const tiles = await page.locator('.gtiles .th, .gtiles .ft').evaluateAll((all) => all.map((el) => el.getBoundingClientRect().width));
    expect(Math.max(...tiles) - Math.min(...tiles), 'no tile is wider than the others').toBeLessThan(1);
    // The extension stays visible in its tile; the stem of the long ones is cut (an ellipsis), the short name is whole.
    const parts = await page.locator('.gtiles .th .cap .fname1').evaluateAll((all) => all.map((el) => {
      const stem = el.querySelector<HTMLElement>('.fn-stem')!;
      const ext = el.querySelector<HTMLElement>('.fn-ext');
      const tile = el.closest('.th')!.getBoundingClientRect();
      return { cut: stem.scrollWidth > stem.clientWidth, ext: ext?.textContent ?? '', extInside: ext ? ext.getBoundingClientRect().right <= tile.right + 0.5 && ext.getBoundingClientRect().left >= tile.left : true };
    }));
    expect(parts.map((p) => p.cut)).toEqual([true, true, true, false]);
    expect(parts.map((p) => p.ext)).toEqual(['.jpg', '.tiff', '', '.png']);
    expect(parts.every((p) => p.extInside)).toBe(true);

    // The folder tile: a long name, one line, whole name in the title and the label.
    const folder = await oneLine(page, '.gtiles .ft .tname');
    expect(folder).toHaveLength(1);
    expect(folder[0]!.height).toBeLessThanOrEqual(folder[0]!.line + 1);
    expect(folder[0]!.title).toContain('A synthetic folder with a really quite long name');

    // The strip under an open file: one line each, tiles keep their width, the viewer's footer holds the whole file name.
    await page.locator('.gtiles a.th').first().click();
    await expect(page.getByTestId('image-viewer')).toBeVisible();
    const strip = await oneLine(page, '[data-testid="image-strip"] .tn .fname1');
    expect(strip.length).toBe(4);
    for (const n of strip) expect(n.height, `"${n.text}" is one line in the strip`).toBeLessThanOrEqual(n.line + 1);
    const thumbs = await page.locator('[data-testid="image-strip"] .sth').evaluateAll((all) => all.map((el) => el.getBoundingClientRect().width));
    expect(new Set(thumbs.map((w) => Math.round(w)))).toEqual(new Set([104]));
    expect(await noSideScroll(), 'no horizontal scroll with the strip').toBe(true);
    await expect(page.getByTestId('footer-name')).toHaveText(`${longName}.jpg`);
    await expect(page.getByTestId('image-position')).toHaveAttribute('title', `${longName}.jpg`);
    // The footer holds the whole name and wraps it: nothing of it lies beyond the screen's edge.
    expect(await page.getByTestId('footer-name').evaluate((el) => el.getBoundingClientRect().right <= window.innerWidth + 0.5), 'the footer name stays on screen').toBe(true);
  });
}

// ---- 2b. The project lead's hints on "no thumbnails at all": new upload, token on every request, the picture cache, laziness ----

const caseOne = '0192c000-0000-7000-8000-000000000001';
const fresh = '0192d000-0000-7000-8000-0000000000a1';
// The colour of the picture an <img> shows (decoded through a canvas): the stand-in's real small thumbnail is (120,120,120), its placeholder (230,230,230).
const imgGrey = (page: Page, selector: string) => page.locator(selector).evaluate((el) => {
  const img = el as HTMLImageElement;
  const canvas = document.createElement('canvas');
  canvas.width = img.naturalWidth;
  canvas.height = img.naturalHeight;
  const context = canvas.getContext('2d') as CanvasRenderingContext2D;
  context.drawImage(img, 0, 0);
  return context.getImageData(1, 1, 1, 1).data[0] ?? -1;
});

test('thumbnails_EveryPictureOfTheApp_IsFetchedWithTheTokenAndShownFromABlob_EvenFarBelowTheFold', async ({ page }) => {
  await openCase(page);
  // Push the tiles far down: a lazy image would not load until scrolled to (the app's own scroll container); the app fetches them all at once.
  await page.evaluate(() => {
    const spacer = document.createElement('div');
    spacer.style.height = '4000px';
    document.querySelector('[data-testid="gallery"]')!.before(spacer);
  });
  const thumbs = page.locator('.gtiles a.th img');
  await expect(thumbs).toHaveCount(3);
  await expect.poll(() => thumbs.evaluateAll((all) => all.every((img) => (img as HTMLImageElement).naturalWidth > 0))).toBe(true);
  expect(await page.evaluate(() => window.scrollY)).toBe(0);
  // No <img> of the page carries an address: every one is a blob made from a request with the header.
  expect(await page.locator('img').evaluateAll((all) => all.map((img) => (img as HTMLImageElement).getAttribute('src') ?? '').filter((src) => !/^(blob|data):/.test(src)))).toEqual([]);
  const requests = (await stubLog(page)).filter((e) => e.path.startsWith('/api/images/'));
  expect(requests.length).toBeGreaterThanOrEqual(3);
  expect(requests.every((e) => e.authorization?.startsWith('Bearer ') && e.cookie === 'no')).toBe(true);
});

test('thumbnails_ANewUploadOnAnOpenCase_AppearsAfterARefreshWithItsThumbnail_EvenWhenThatIsSlow', async ({ page }) => {
  await openCase(page);
  // The server made the thumbnail on the first request, which takes a moment; the case gets the picture after the app read it (no live event for that: the next sync brings it).
  await control(page, { action: 'extraImage', value: true });
  await control(page, { action: 'rule', match: `^/api/images/${fresh}/thumbnails/small$`, hold: true });
  await control(page, { action: 'touchCase', id: caseOne, title: 'Synthetic case: new' });
  await page.getByTestId('refresh').click();
  await expect(page.locator('.gtiles > li')).toHaveCount(4);
  const tile = page.locator(`.gtiles a.th[data-image="${fresh}"]`);
  await expect(tile).toBeVisible();
  // While the thumbnail is on its way the tile is an empty box (no broken picture, no placeholder text), then the picture.
  await expect(tile.locator('img')).toHaveCount(0);
  await expect(tile.getByTestId('image-unavailable')).toHaveCount(0);
  await control(page, { action: 'release' });
  await expect.poll(() => tile.locator('img').evaluate((img) => (img as HTMLImageElement).naturalWidth > 0).catch(() => false)).toBe(true);
});

test('thumbnails_AThumbnailThatFailsOnce_ShowsThePlaceholder_AndIsAskedAgainWhenTheCaseIsOpenedAgain', async ({ page }) => {
  await resetStub(page);
  await control(page, { action: 'rule', match: `^/api/images/${file.overview}/thumbnails/small$`, status: 500, times: 100 });
  await page.setViewportSize({ width: 390, height: 844 });
  await pairByTyping(page);
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  await expect(page.locator('.gtiles a.th').first().getByTestId('image-unavailable')).toBeVisible();
  await control(page, { action: 'clearRules' });
  await page.goBack();
  await page.goForward();
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  await expect(page.locator('.gtiles a.th').first().locator('img')).toBeVisible();
});

// MOB7B: a failed thumbnail is asked once more after about 3 seconds (a hiccup of the connection or a proxy is not a permanent placeholder), never more often on its own.
const smallRequests = async (page: Page, id: string) => (await stubLog(page)).filter((e) => e.path === `/api/images/${id}/thumbnails/small`);

test('thumbnails_TheFirstRequestFails_TheSecondIsAnswered_TheTileShowsThePictureAfterTheRetry', async ({ page }) => {
  await resetStub(page);
  // Three requests ask for this picture first: the copy's prefetch after the sync, its prefetch when the case is read, and the tile. The first three fail, so whatever
  // the order, the tile's first attempt fails and only its retry (about 3 seconds later) is answered.
  await control(page, { action: 'rule', match: `^/api/images/${file.overview}/thumbnails/small$`, status: 502, times: 3 });
  await page.setViewportSize({ width: 390, height: 844 });
  await pairByTyping(page);
  await expect.poll(async () => (await smallRequests(page, file.overview)).length).toBeGreaterThanOrEqual(1);
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  const first = page.locator('.gtiles a.th').first();
  await expect(first.locator('img')).toBeVisible({ timeout: 15_000 });
  await expect.poll(() => first.locator('img').evaluate((img) => (img as HTMLImageElement).naturalWidth)).toBeGreaterThan(0);
  await expect(first.getByTestId('image-unavailable')).toHaveCount(0);
  const requests = await smallRequests(page, file.overview);
  expect(requests.filter((e) => e.rule).length).toBe(3);
  expect(requests.length).toBeGreaterThanOrEqual(4);
});

test('thumbnails_EveryRequestFails_TheTileAsksTwice_AndThenStops_ThenShowsThePlaceholderWithTheReasonAndTheAttempts', async ({ page }) => {
  await resetStub(page);
  await control(page, { action: 'rule', match: `^/api/images/${file.overview}/thumbnails/small$`, status: 504 });
  await page.setViewportSize({ width: 390, height: 844 });
  await pairByTyping(page);
  // The copy's own prefetch (after the sync and again when the case is read) asks for the picture too, so the exact count of the TILE's requests (two) is in the unit
  // test (ui/tests/unit/realServerAddresses.test.ts); here: at least the tile's two, and nothing more once it has given up (no loop).
  await expect.poll(async () => (await smallRequests(page, file.overview)).length).toBeGreaterThanOrEqual(1);
  await page.waitForTimeout(500);
  const before = (await smallRequests(page, file.overview)).length;
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  const first = page.locator('.gtiles a.th').first();
  await expect(first.getByTestId('image-unavailable-reason')).toHaveText('HTTP 504, 2 attempts', { timeout: 15_000 });
  const settled = (await smallRequests(page, file.overview)).length;
  expect(settled).toBeGreaterThanOrEqual(before + 2);
  await page.waitForTimeout(4500);
  expect((await smallRequests(page, file.overview)).length).toBe(settled);
  await page.getByTestId('open-settings').click();
  await expect(page.getByTestId('debug-last-picture-error')).toHaveText('Last picture error: HTTP 504');
});

test('thumbnails_ImageThatBecomesAvailable_IsNotStuckOnThePlaceholderTheCopyKept', async ({ page }) => {
  await resetStub(page);
  // The original is not stored yet: `available` is false and the server answers the placeholder (light grey, "not kept") for the image's addresses.
  await control(page, { action: 'unavailable', value: [file.overview] });
  await page.setViewportSize({ width: 390, height: 844 });
  await pairByTyping(page);
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  const first = page.locator('.gtiles a.th').first();
  await expect(first.getByTestId('image-unavailable')).toBeVisible();

  // The original arrives; the next sync tells the app (`available` true).
  await control(page, { action: 'unavailable', value: [] });
  await control(page, { action: 'touchCase', id: caseOne, title: 'Synthetic case: new' });
  await page.getByTestId('refresh').click();
  await expect(first.locator('img')).toBeVisible();
  await expect.poll(() => imgGrey(page, '.gtiles a.th >> nth=0 >> img')).toBe(120);
});

// A server that refuses the thumbnail route to a device (403, as one without it on the device list would): the viewer still works, and every place that wanted a
// thumbnail says so with the calm placeholder; nothing is an empty box and the app does not mistake it for a removed device.
test('thumbnails_ServerRefusesTheThumbnailRoute_ViewerStillWorks_EveryThumbnailPlaceIsAVisiblePlaceholder', async ({ page }) => {
  await resetStub(page);
  await control(page, { action: 'rule', match: '/thumbnails/', status: 403 });
  await page.setViewportSize({ width: 1024, height: 768 });
  await pairByTyping(page);
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  await expect(page.locator('.gtiles a.th').getByTestId('image-unavailable')).toHaveCount(3);
  await expect(page.locator('.gtiles a.th img')).toHaveCount(0);
  await page.locator('.gtiles a.th').first().click();
  await expect(page.getByTestId('image-viewer').getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  await expect(page.locator('[data-testid="image-strip"] [data-testid="image-unavailable"]')).toHaveCount(3);
  // Full screen on a tablet-wide screen has a strip too.
  await page.getByTestId('focus-open').click();
  const focus = page.getByTestId('focus-view');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-shown', 'true');
  await expect(focus.locator('[data-testid="focus-strip"] [data-testid="image-unavailable"]')).toHaveCount(3);
  await expect(page.getByTestId('status-screen')).toHaveCount(0);
  const log = await stubLog(page);
  expect(log.filter((e) => /\/thumbnails\//.test(e.path)).every((e) => e.authorization?.startsWith('Bearer '))).toBe(true);
});

// ---- Security: an address in a case answer that names another host is never requested ----
test('thumbnails_AnAddressOfAnotherHost_ShowsThePlaceholder_AndNothingIsRequestedAnywhere', async ({ page }) => {
  await resetStub(page);
  await control(page, { action: 'foreignAddresses', value: true });
  const seen = watchPage(page);
  await page.setViewportSize({ width: 390, height: 844 });
  await pairByTyping(page);
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.locator('.gtiles > li')).toHaveCount(3);
  // Tiles: the placeholder, no picture. The file view: no viewer (the original's address is foreign too), no full-screen entry.
  await expect(page.locator('.gtiles a.th').getByTestId('image-unavailable')).toHaveCount(3);
  // An address that cannot work is not retried and says so: one attempt, no request.
  await expect(page.locator('.gtiles a.th').getByTestId('image-unavailable-reason').first()).toHaveText('address refused');
  await page.locator('.gtiles a.th').first().click();
  await expect(page.getByTestId('image-viewer')).toHaveAttribute('data-kind', 'unavailable');
  await expect(page.getByTestId('slide-viewer')).toHaveCount(0);
  await expect(page.getByTestId('focus-open')).toHaveCount(0);
  await page.waitForTimeout(500);
  // No request went to the other host (none to its name), and the paired server was not asked in its place: no image, thumbnail or file request at all.
  expect(seen.requests.filter((url) => url.includes('other.example.org')), 'nothing for the other host').toEqual([]);
  const log = await stubLog(page);
  expect(log.filter((e) => /^\/api\/(images|files)\//.test(e.path)).map((e) => e.path), 'the paired server is not asked in its place').toEqual([]);
  // The token went nowhere else: every request the page made went to the paired server or to the app itself.
  expect(seen.requests.filter((url) => !/^(http:\/\/127\.0\.0\.1:(5391|5392)\/|blob:|data:)/.test(url))).toEqual([]);
});
