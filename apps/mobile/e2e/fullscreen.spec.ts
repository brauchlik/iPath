import type { CDPSession, Page } from '@playwright/test';
import { control, expect, pairByTyping, resetStub, stubLog, stubState, test } from './helpers';

// MOB6: the full-screen entry is found at once (an icon in the top right corner of every picture, big, not covered), full screen pages through the
// files of the level (images, slides, an image the web view cannot show) with the position on screen, every picture is in the OpenSeadragon viewer
// with touch gestures, and Back leaves full screen on the file last seen. The stand-in's case has: Overview (landscape picture), Detail (portrait,
// left half blue, right half orange), Slide (a DZI) and, when switched on, Odd type (an image the web view cannot show: its large thumbnail is shown).

const phones = [
  { name: '390x844 portrait', width: 390, height: 844 },
  { name: '360x800 portrait', width: 360, height: 800 },
  { name: '412x915 portrait', width: 412, height: 915 },
  { name: '844x390 landscape', width: 844, height: 390 },
  { name: '800x360 landscape', width: 800, height: 360 },
];

async function openCase(page: Page, size?: { width: number; height: number }, odd = false) {
  await resetStub(page);
  if (size) await page.setViewportSize(size);
  await pairByTyping(page);
  if (odd) await control(page, { action: 'oddImage', value: true });
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.getByTestId('case-title')).toHaveText('Synthetic case: new');
  await expect(page.locator('.gtiles a.th')).toHaveCount(odd ? 4 : 3);
}

// Where the full-screen button is and what is on top of it, measured on the screen as the person sees it (no scrolling by the test).
async function entry(page: Page) {
  return page.evaluate(() => {
    const button = document.querySelector<HTMLElement>('[data-testid="focus-open"]');
    if (!button) return null;
    const r = button.getBoundingClientRect();
    const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    const zoom = document.querySelector('.zctl')?.getBoundingClientRect();
    const box = document.querySelector('.imgbox')?.getBoundingClientRect();
    return {
      width: r.width,
      height: r.height,
      inside: r.left >= 0 && r.top >= 0 && r.right <= window.innerWidth && r.bottom <= window.innerHeight,
      covered: top !== button && !button.contains(top),
      overlapsZoom: zoom ? !(zoom.right <= r.left || zoom.left >= r.right || zoom.bottom <= r.top || zoom.top >= r.bottom) : false,
      inTopRight: box ? r.top - box.top < 20 && box.right - r.right < 20 : false,
      name: button.getAttribute('aria-label'),
    };
  });
}

async function expectEntry(page: Page) {
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  const state = await entry(page);
  expect(state, 'the full-screen button exists').not.toBeNull();
  expect(state!.width).toBeGreaterThanOrEqual(48);
  expect(state!.height).toBeGreaterThanOrEqual(48);
  expect(state!.inside, 'inside the screen').toBe(true);
  expect(state!.covered, 'not covered').toBe(false);
  expect(state!.overlapsZoom, 'does not sit on the zoom buttons').toBe(false);
  expect(state!.inTopRight, 'top right corner of the picture').toBe(true);
  expect(state!.name).toBe('Full screen');
}

for (const phone of phones) {
  test(`entry_FullScreenButton_IsBigVisibleAndFree_${phone.name}`, async ({ page }) => {
    await openCase(page, phone, true);
    // Image, portrait image, slide, image of a type the web view cannot show: each opened from its tile, nothing scrolled by the test afterwards.
    for (const [tile, kind] of [[0, 'image'], [1, 'image'], [2, 'dzi'], [3, 'image']] as const) {
      await page.locator('.gtiles a.th').nth(tile).click();
      await expect(page.getByTestId('image-viewer')).toHaveAttribute('data-kind', kind);
      await expectEntry(page);
      if (tile === 2) {
        await page.getByTestId('focus-open').tap();
        await expect(page.getByTestId('focus-view')).toBeVisible();
        await expect(page.getByTestId('focus-view').getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
        await page.goBack();
        await expect(page.getByTestId('focus-view')).toHaveCount(0);
      }

      await page.goBack();
      await expect(page.getByTestId('gallery')).toBeVisible();
      await expect(page.getByTestId('image-viewer')).toHaveCount(0);
    }
  });
}

// A long case page scrolled so that the tiles are at the top of the screen: a file opened from a tile has its picture box under the app bar unless the page brings it on screen.
for (const phone of [phones[0]!, phones[3]!]) {
  test(`entry_FileOpenedFromATileFarDown_PictureIsBroughtOnScreen_${phone.name}`, async ({ page }) => {
    await openCase(page, phone);
    await page.evaluate(() => {
      const gallery = document.querySelector('[data-testid="gallery"]')!;
      for (const place of ['before', 'after'] as const) {
        const spacer = document.createElement('div');
        spacer.style.height = '2400px';
        gallery[place](spacer);
      }
    });
    // Scroll so that the first tile is just under the app bar, open it with a touch (a tap does not scroll anything into view by itself): the picture box
    // takes a place above the tile, so it lies under the bar unless the page brings it on screen.
    const tile = page.locator('.gtiles a.th').first();
    await tile.evaluate((el) => window.scrollBy(0, el.getBoundingClientRect().top - 70));
    const at = (await tile.boundingBox())!;
    expect(at.y, 'the tile is just below the app bar').toBeLessThan(90);
    await page.touchscreen.tap(at.x + at.width / 2, at.y + 20);
    await expect(page.getByTestId('image-viewer')).toBeVisible();
    await expectEntry(page);
    const box = (await page.locator('.imgbox').boundingBox())!;
    expect(box.y, 'the picture box starts below the app bar').toBeGreaterThanOrEqual(52);
  });
}

test('browse_FullScreen_PagesThroughImagesAndSlides_ShowsPosition_AndBackLeavesOnTheFileLastSeen', async ({ page }) => {
  await openCase(page, { width: 390, height: 844 }, true);
  await page.locator('.gtiles a.th').first().click();
  await expectEntry(page);
  await page.getByTestId('focus-open').tap();
  const focus = page.getByTestId('focus-view');
  const position = focus.getByTestId('focus-position');
  await expect(focus).toBeVisible();
  await expect(position).toHaveText('1 / 4');
  await expect(position).toBeVisible();
  await expect(focus.getByTestId('focus-previous')).toHaveCount(0);

  // The arrows are big, on screen and not covered; the picture in the middle is always in the viewer, slide or image.
  const next = focus.getByTestId('focus-next');
  const arrow = await next.boundingBox();
  expect(arrow!.width).toBeGreaterThanOrEqual(48);
  expect(arrow!.height).toBeGreaterThanOrEqual(48);
  expect(await next.evaluate((el) => document.elementFromPoint(el.getBoundingClientRect().x + 24, el.getBoundingClientRect().y + 24) === el)).toBe(true);

  await next.tap();
  await expect(position).toHaveText('2 / 4');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await next.tap();
  await expect(position).toHaveText('3 / 4');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await expect.poll(async () => (await stubLog(page)).some((e) => e.path.includes('/dzi_files/'))).toBe(true);
  await next.tap();
  await expect(position).toHaveText('4 / 4');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await expect(focus.getByTestId('focus-next')).toHaveCount(0);
  await focus.getByTestId('focus-previous').tap();
  await expect(position).toHaveText('3 / 4');
  await expect(page).toHaveURL(/focus=1$/);

  // Back (the phone's Back gesture) leaves full screen and the inline viewer shows the file full screen ended on, not the one it was opened from.
  await page.goBack();
  await expect(focus).toHaveCount(0);
  await expect(page.getByTestId('image-position')).toContainText('3 / 4');
  await expect(page.getByTestId('image-viewer')).toHaveAttribute('data-kind', 'dzi');

  // The close button does the same; the controls are dimmed after a while, never gone.
  await page.getByTestId('focus-open').tap();
  await expect(focus).toBeVisible();
  await focus.getByTestId('focus-previous').tap();
  await expect(position).toHaveText('2 / 4');
  await page.waitForTimeout(2600);
  await expect(focus.getByTestId('focus-next')).toBeVisible();
  await expect(focus.getByTestId('focus-next')).not.toHaveCSS('opacity', '0');
  await focus.getByTestId('focus-top-close').tap();
  await expect(focus).toHaveCount(0);
  await expect(page.getByTestId('image-position')).toContainText('2 / 4');
  await page.goBack();
  await expect(page.getByTestId('gallery')).toBeVisible();
});

test('browse_Back_AfterPaging_NeverMountsOrFetchesTheFileFullScreenWasOpenedFrom', async ({ page }) => {
  await openCase(page, { width: 390, height: 844 });
  // Opened on the slide (3 / 3), paged back to the portrait picture (2 / 3) in full screen, then Back.
  await page.locator('.gtiles a.th').nth(2).click();
  await expect(page.getByTestId('image-viewer')).toHaveAttribute('data-kind', 'dzi');
  await expectEntry(page);
  await page.getByTestId('focus-open').tap();
  const focus = page.getByTestId('focus-view');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await focus.getByTestId('focus-previous').tap();
  await expect(focus.getByTestId('focus-position')).toHaveText('2 / 3');
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');

  const slidePrefix = (await stubLog(page)).map((e) => /^\/api\/files\/([^/]+)\/dzi$/.exec(e.path)?.[1]).find((id) => id);
  expect(slidePrefix, 'the slide was fetched while it was open').toBeTruthy();
  const before = (await stubLog(page)).length;
  // Every picture box the inline viewer shows from now on, while it still says "slide" (the file full screen was entered from).
  await page.evaluate(() => {
    const seen: string[] = [];
    (window as unknown as { seenKinds: string[] }).seenKinds = seen;
    new MutationObserver(() => {
      const inline = document.querySelector('[data-testid="image-viewer"]');
      if (inline?.querySelector('[data-testid="slide-viewer"]')) seen.push(inline.getAttribute('data-kind') ?? '');
    }).observe(document.body, { childList: true, subtree: true, attributes: true });
  });

  await page.goBack();
  await expect(focus).toHaveCount(0);
  await expect(page.getByTestId('image-position')).toContainText('2 / 3');
  await expect(page.getByTestId('image-viewer')).toHaveAttribute('data-kind', 'image');
  await expect(page.getByTestId('image-viewer').getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.waitForTimeout(500);

  const after = (await stubLog(page)).slice(before);
  expect(after.filter((e) => e.path.includes(slidePrefix!)).map((e) => e.path), 'nothing of the file full screen was entered from is requested after Back').toEqual([]);
  expect(await page.evaluate(() => (window as unknown as { seenKinds: string[] }).seenKinds.filter((kind) => kind === 'dzi')), 'the inline viewer never showed that file').toEqual([]);
});

// Touch gestures (Chromium only: the touch points are sent through the DevTools protocol; WebKit has no way to send a multi-finger touch here).
interface Finger { x: number; y: number }
type Frame = { type: 'touchStart' | 'touchMove' | 'touchEnd'; points: Finger[] };
const touchPoints = (frame: Frame) => (frame.type === 'touchEnd' ? [] : frame.points.map((p, id) => ({ x: p.x, y: p.y, id })));
const nextFrame = (page: Page) => page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => resolve())));
const line = (from: Finger, to: Finger, steps: number): Frame[] => [
  { type: 'touchStart', points: [from] },
  ...Array.from({ length: steps }, (_, i): Frame => ({ type: 'touchMove', points: [{ x: from.x + ((to.x - from.x) * (i + 1)) / steps, y: from.y + ((to.y - from.y) * (i + 1)) / steps }] })),
  { type: 'touchEnd', points: [] },
];

// A swipe or a double tap is judged by the times of its events (the app takes a swipe only when it is quick, under 0.8 s; OpenSeadragon a double tap only
// when the taps are close), and a protocol round trip of its own takes seconds on a loaded machine. So these go out in one burst and every event carries the
// time it should have on the phone's clock (`timestamp`, 16 ms after the one before): the test sets the times instead of racing them.
async function burst(cdp: CDPSession, frames: Frame[]) {
  const begin = Date.now() / 1000;
  await Promise.all(frames.map((frame, i) => cdp.send('Input.dispatchTouchEvent', { type: frame.type, touchPoints: touchPoints(frame), timestamp: begin + (i * 16) / 1000 })));
}

const swipe = (cdp: CDPSession, from: Finger, to: Finger) => burst(cdp, line(from, to, 4));
const doubleTap = (cdp: CDPSession, at: Finger) => burst(cdp, [
  { type: 'touchStart', points: [at] }, { type: 'touchEnd', points: [] }, { type: 'touchStart', points: [at] }, { type: 'touchEnd', points: [] },
]);

// A pan or a pinch is not sent in a burst: OpenSeadragon zooms about the fingers and flings a fast stroke as it draws, so a pinch waits for the next drawn
// frame after every move (a fixed pause would be too short on a loaded machine and the zoom would drift away from the fingers).
async function pinch(cdp: CDPSession, page: Page, at: Finger, from: number, to: number) {
  const steps = 10;
  const at2 = (d: number): Finger[] => [{ x: at.x - d, y: at.y }, { x: at.x + d, y: at.y }];
  const send = (frame: Frame) => cdp.send('Input.dispatchTouchEvent', { type: frame.type, touchPoints: touchPoints(frame) });
  await send({ type: 'touchStart', points: at2(from) });
  for (let i = 1; i <= steps; i++) {
    await send({ type: 'touchMove', points: at2(from + ((to - from) * i) / steps) });
    await nextFrame(page);
  }

  await send({ type: 'touchEnd', points: [] });
}

async function drag(cdp: CDPSession, from: Finger, to: Finger, steps = 4) {
  for (const frame of line(from, to, steps)) await cdp.send('Input.dispatchTouchEvent', { type: frame.type, touchPoints: touchPoints(frame) });
}

const syncCount = async (page: Page) => ((await stubState(page)).syncBodies as unknown[]).length;

// The colour on screen at a point (a screenshot, read back through a canvas).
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

const isBlue = (c: number[]) => Math.abs((c[0] ?? 0) - 90) < 40 && Math.abs((c[2] ?? 0) - 200) < 40;
const isOrange = (c: number[]) => Math.abs((c[0] ?? 0) - 230) < 40 && Math.abs((c[2] ?? 0) - 40) < 40;

test.describe('touch gestures (Chromium)', () => {
  test.skip(({ browserName }) => browserName !== 'chromium', 'multi-finger touch needs the DevTools protocol');

  test('gestures_FullScreen_PinchPanDoubleTap_NoPageScroll_NoPaging_WhileZoomed', async ({ page }) => {
    await openCase(page, { width: 390, height: 844 });
    await page.locator('.gtiles a.th').nth(1).click();
    await expectEntry(page);
    await page.getByTestId('focus-open').tap();
    const focus = page.getByTestId('focus-view');
    const viewer = focus.getByTestId('slide-viewer');
    await expect(viewer).toHaveAttribute('data-opened', 'true');
    await expect(focus.getByTestId('focus-position')).toHaveText('2 / 3');
    const cdp = await page.context().newCDPSession(page);
    const centre = { x: 195, y: 422 };

    // At fit the picture is 390 wide: blue left of the middle, orange right of it.
    await expect.poll(async () => isBlue(await colourAt(page, centre.x - 30, centre.y)) && isOrange(await colourAt(page, centre.x + 30, centre.y))).toBe(true);
    await expect(viewer).toHaveAttribute('data-zoomed', 'false');

    // Pinch out: zoomed, the middle stays where the fingers were, the page did not scroll.
    await pinch(cdp, page, centre, 40, 140);
    await expect(viewer).toHaveAttribute('data-zoomed', 'true');
    expect(await page.evaluate(() => window.scrollY)).toBe(0);
    await expect.poll(async () => isBlue(await colourAt(page, centre.x - 30, centre.y)) && isOrange(await colourAt(page, centre.x + 30, centre.y))).toBe(true);

    // Pan with one finger (to the left, the stroke a swipe would make): the picture moves, the file does not change, the page does not move.
    await drag(cdp, { x: 320, y: 422 }, { x: 120, y: 422 });
    await expect(focus.getByTestId('focus-position')).toHaveText('2 / 3');
    await expect.poll(async () => isOrange(await colourAt(page, centre.x - 30, centre.y)) && isOrange(await colourAt(page, centre.x + 30, centre.y))).toBe(true);
    expect(await page.evaluate(() => window.scrollY)).toBe(0);
    // A downward pan from the top of the page does not ask for a refresh.
    const syncs = await syncCount(page);
    await drag(cdp, { x: 195, y: 300 }, { x: 195, y: 700 });
    await page.waitForTimeout(500);
    expect(await syncCount(page)).toBe(syncs);
    await expect(viewer).toHaveAttribute('data-zoomed', 'true');

    // Fit again (the zoom buttons are not on the phone's full screen): pinch in until fitted, then a swipe pages, a double tap zooms.
    // (above the arrows, which sit at the middle of the screen's edges)
    await pinch(cdp, page, { x: centre.x, y: 300 }, 160, 20);
    await expect(viewer).toHaveAttribute('data-zoomed', 'false');
    await swipe(cdp, { x: 330, y: 600 }, { x: 60, y: 608 });
    await expect(focus.getByTestId('focus-position')).toHaveText('3 / 3');
    await swipe(cdp, { x: 60, y: 600 }, { x: 330, y: 608 });
    await expect(focus.getByTestId('focus-position')).toHaveText('2 / 3');
    // The step shows the loading state at once; a tap on a picture that is not drawn yet zooms nothing.
    await expect(viewer).toHaveAttribute('data-state', 'ready');
    await doubleTap(cdp, centre);
    await expect(viewer).toHaveAttribute('data-zoomed', 'true');
  });

  test('gestures_InlineViewer_PullFromCaptionArrowsOrFullScreenButton_IsNoPullToRefresh', async ({ page }) => {
    await openCase(page, { width: 390, height: 844 });
    await page.locator('.gtiles a.th').nth(1).click();
    await expectEntry(page);
    expect(await page.evaluate(() => window.scrollY)).toBe(0);
    const cdp = await page.context().newCDPSession(page);

    // A drag down that starts on a control lying over the picture (the caption, an arrow, the full-screen button) is not a pull to refresh either.
    for (const id of ['image-position', 'image-next', 'image-previous', 'focus-open']) {
      const spot = await page.getByTestId(id).evaluate((el) => {
        const r = el.getBoundingClientRect();
        return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
      });
      const syncs = await syncCount(page);
      await drag(cdp, spot, { x: spot.x, y: spot.y + 160 });
      await page.waitForTimeout(600);
      expect(await syncCount(page), `a drag that starts on ${id} is no pull to refresh`).toBe(syncs);
      expect(await page.evaluate(() => window.scrollY)).toBe(0);
    }

    // Control: the same drag on the text above the picture does ask for a sync.
    const syncs = await syncCount(page);
    await drag(cdp, { x: 195, y: 100 }, { x: 195, y: 330 });
    await expect.poll(() => syncCount(page), { message: 'a pull on the text asks for a sync (control)' }).toBeGreaterThan(syncs);
  });

  test('gestures_InlineViewer_PinchPan_AndSwipeDoesNotPageWhileZoomed_PageStaysPut', async ({ page }) => {
    await openCase(page, { width: 390, height: 844 });
    await page.locator('.gtiles a.th').nth(1).click();
    await expectEntry(page);
    const viewer = page.getByTestId('image-viewer').getByTestId('slide-viewer');
    const box = (await viewer.boundingBox())!;
    const scroll = await page.evaluate(() => window.scrollY);
    const centre = { x: box.x + box.width / 2, y: box.y + box.height / 2 };
    const cdp = await page.context().newCDPSession(page);

    // Pull to refresh: a drag down from the top of the page asks for a sync, but not when it starts on the picture (there it pans).
    expect(scroll).toBe(0);
    const syncs = await syncCount(page);
    await drag(cdp, { x: centre.x, y: box.y + 40 }, { x: centre.x, y: box.y + box.height - 20 });
    await page.waitForTimeout(700);
    expect(await syncCount(page), 'a drag on the picture is no pull to refresh').toBe(syncs);
    await drag(cdp, { x: 195, y: 100 }, { x: 195, y: 330 });
    await expect.poll(() => syncCount(page), { message: 'a pull on the text asks for a sync (control)' }).toBeGreaterThan(syncs);

    await pinch(cdp, page, centre, 30, 100);
    await expect(viewer).toHaveAttribute('data-zoomed', 'true');
    expect(await page.evaluate(() => window.scrollY)).toBe(scroll);
    // One finger on the zoomed picture pans it; neither the page scrolls nor the next file opens.
    await drag(cdp, { x: centre.x + 120, y: centre.y }, { x: centre.x - 120, y: centre.y });
    await drag(cdp, { x: centre.x, y: centre.y - 60 }, { x: centre.x, y: centre.y + 60 });
    expect(await page.evaluate(() => window.scrollY)).toBe(scroll);
    await expect(page.getByTestId('image-position')).toContainText('2 / 3');
    await expect(viewer).toHaveAttribute('data-zoomed', 'true');
    // Double tap on a fitted picture zooms it too.
    await page.getByTestId('zoom-fit').tap();
    await expect(viewer).toHaveAttribute('data-zoomed', 'false');
    await doubleTap(cdp, centre);
    await expect(viewer).toHaveAttribute('data-zoomed', 'true');
  });
});
