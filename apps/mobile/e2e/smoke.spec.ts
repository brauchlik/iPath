import { control, pairByTyping, resetStub, stubLog, stubState, stubUrl, token, watchPage, expect, test } from './helpers';

// The app's main road in one go, in Chromium and in WebKit: pair, home, a list, a case with its images, the viewer, a comment, unpair.
// The stand-in server records every request, so the same run proves that the token only ever travels in the Authorization header.
test('pair_Home_List_Case_Viewer_Comment_Unpair', async ({ page }) => {
  await resetStub(page);
  const seen = watchPage(page);
  await pairByTyping(page);

  await expect(page.getByTestId('count-new-cases')).toHaveText('1');
  await expect(page.getByTestId('count-new-comments')).toHaveText('2');
  await expect(page.locator('.m-row')).toHaveCount(2);

  await page.getByTestId('tile-new-cases').click();
  const row = page.locator('.crow.pl').first();
  await expect(row).toContainText('Synthetic case: new');
  await expect(row.locator('.who')).toHaveAttribute('data-from', 'from');
  await row.locator('a.title').click();

  await expect(page.getByTestId('case-title')).toHaveText('Synthetic case: new');
  await expect(page.locator('.gtiles img').first()).toHaveAttribute('src', /^blob:/);
  await page.locator('.gtiles a.th').first().click();
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.getByTestId('image-next').evaluate((el) => el.scrollIntoView({ block: 'center' }));
  await page.getByTestId('image-next').click();
  await expect(page.getByTestId('image-position')).toContainText('2');
  // The slide: the real descriptor names its tiles by a root-relative Url, which must not decide where the token goes.
  await page.getByTestId('image-next').evaluate((el) => el.scrollIntoView({ block: 'center' }));
  await page.getByTestId('image-next').click();
  await expect(page.getByTestId('image-position')).toContainText('3');
  await expect.poll(async () => (await stubLog(page)).some((e) => e.path.includes('/dzi_files/'))).toBe(true);

  await page.getByTestId('back').click();
  await page.getByTestId('comment-box').locator('textarea').fill('A made-up comment from the phone');
  await page.getByTestId('comment-send').click();
  await expect(page.getByTestId('comment').filter({ hasText: 'A made-up comment from the phone' })).toBeVisible();
  expect((await stubState(page)).comments).toBe(1);

  const log = await stubLog(page);
  const apiCalls = log.filter((entry) => entry.path.startsWith('/api/') && entry.path !== '/api/version' && entry.path !== '/api/devices/pair');
  expect(apiCalls.length).toBeGreaterThan(8);
  expect(apiCalls.every((entry) => entry.authorization === `Bearer ${token}`)).toBe(true);
  expect(log.every((entry) => !entry.path.includes(token) && !entry.query.includes(token))).toBe(true);
  expect(log.every((entry) => entry.cookie === 'no')).toBe(true);
  // Nothing the app asked for is something the server refuses a device (a title lookup of the body site or the morphology code, for one).
  expect(log.filter((entry) => entry.unmatched)).toEqual([]);
  expect(log.some((entry) => entry.path.includes('/thumbnails/'))).toBe(true);

  // Every request of the page went to the app's own files or to the paired server, and none of the app's own origin asked for the API (a tile address taken from a
  // descriptor would have gone there); nothing the page logged holds the token.
  const appOrigin = new URL(page.url()).origin;
  const outside = seen.requests.filter((url) => !url.startsWith('data:') && !url.startsWith('blob:') && new URL(url).origin !== appOrigin && new URL(url).origin !== stubUrl);
  expect(outside).toEqual([]);
  expect(seen.requests.filter((url) => url.startsWith(appOrigin) && new URL(url).pathname.startsWith('/api/'))).toEqual([]);
  expect(seen.requests.some((url) => url.startsWith(`${stubUrl}/api/files/`) && url.includes('/dzi_files/'))).toBe(true);
  expect(seen.console.filter((line) => line.includes(token))).toEqual([]);

  // The copy answers without the server (the in-memory SQLite of the stand-in; in WebKit too): offline, the group list is read from it.
  expect(((await stubState(page)) as unknown as { syncBodies: unknown[] }).syncBodies.length).toBeGreaterThan(0);
  await control(page, { action: 'setOffline', value: true });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('offline-indicator')).toBeVisible();
  await page.goto('/#/home');
  await page.locator('.m-row').first().click();
  await expect(page.locator('.crow.pl').first()).toBeVisible();
  await expect(page.getByTestId('older-needs-connection')).toBeVisible();
  await control(page, { action: 'setOffline', value: false });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('offline-indicator')).toHaveCount(0);

  await page.getByTestId('open-settings').click();
  await expect(page.getByTestId('settings-account')).toHaveText('Test Person');
  // The build's commit stands next to the version (the e2e build is made with IPATH_BUILD_COMMIT=abc1234, playwright.config.ts).
  await expect(page.getByTestId('settings-version')).toHaveText(/^\d+\.\d+\.\d+ · abc1234$/);
  await page.getByTestId('unpair').click();
  await page.getByTestId('unpair-confirm').click();
  await expect(page.getByTestId('pair-screen')).toBeVisible();
  const after = await stubLog(page);
  expect(after.some((entry) => entry.method === 'DELETE' && entry.path === '/api/devices/self' && entry.authorization === `Bearer ${token}`)).toBe(true);
});

// The size, in CSS pixels, of the part of the viewport that shows the stub's pink test picture (200, 90, 140): found in a screenshot, so it
// measures what the user sees and not what the viewer thinks. null while nothing pink is drawn yet.
async function drawnPicture(page: import('@playwright/test').Page): Promise<{ width: number; height: number } | null> {
  // The title bar's shade, the arrows and the position pill lie over the picture and stay on screen (dimmed): they are not part of what is measured.
  const hide = await page.addStyleTag({ content: '.focus .ftop, .focus .fround, .focus .fpos { visibility: hidden !important; }' });
  const shot = (await page.screenshot()).toString('base64');
  await hide.evaluate((el) => (el as Element).remove());
  return page.evaluate(async (b64) => {
    const bytes = Uint8Array.from(atob(b64), (c) => c.charCodeAt(0));
    const bitmap = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
    const canvas = document.createElement('canvas');
    canvas.width = bitmap.width;
    canvas.height = bitmap.height;
    const context = canvas.getContext('2d') as CanvasRenderingContext2D;
    context.drawImage(bitmap, 0, 0);
    const { data, width, height } = context.getImageData(0, 0, canvas.width, canvas.height);
    let left = width, right = -1, top = height, bottom = -1;
    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        const i = (y * width + x) * 4;
        if (Math.abs((data[i] ?? 0) - 200) < 40 && Math.abs((data[i + 1] ?? 0) - 90) < 40 && Math.abs((data[i + 2] ?? 0) - 140) < 40) {
          if (x < left) left = x;
          if (x > right) right = x;
          if (y < top) top = y;
          if (y > bottom) bottom = y;
        }
      }
    }

    const scale = window.devicePixelRatio;
    return right < 0 ? null : { width: (right - left + 1) / scale, height: (bottom - top + 1) / scale };
  }, shot);
}

// The picture is fitted when it fills the viewport in one direction (the stub's 64 x 48 picture: the width in portrait, the height in landscape).
async function expectFitted(page: import('@playwright/test').Page, size: { width: number; height: number }) {
  const expected = size.width / size.height < 4 / 3 ? { width: size.width, height: size.width * 3 / 4 } : { width: size.height * 4 / 3, height: size.height };
  await expect.poll(async () => {
    const drawn = await drawnPicture(page);
    return drawn ? Math.max(Math.abs(drawn.width - expected.width), Math.abs(drawn.height - expected.height)) : Number.POSITIVE_INFINITY;
  }, { message: `picture fitted to ${size.width} x ${size.height}` }).toBeLessThan(4);
}

test('viewer_FullScreen_ImageAndSlide_Landscape_AndBack', async ({ page }) => {
  await resetStub(page);
  await pairByTyping(page);
  const startSize = page.viewportSize()!;

  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.getByTestId('case-title')).toHaveText('Synthetic case: new');

  // Open an image in the inline viewer, then open full screen.
  await page.locator('.gtiles a.th').first().click();
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.getByTestId('focus-open').click();

  const focus = page.getByTestId('focus-view');
  await expect(focus).toBeVisible();
  await expect(page).toHaveURL(/\/images\/[^/?]+\?focus=1$/);
  await expect(focus.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  const portraitBox = await focus.boundingBox();
  expect(portraitBox).toEqual({ x: 0, y: 0, width: startSize.width, height: startSize.height });
  // The thumbnail strip is hidden on a phone, so it is not rendered (each thumbnail would be an uncached request in the app).
  await expect(focus.getByTestId('focus-strip')).toHaveCount(0);

  // The picture (not square: 4:3) is fitted in portrait, is fitted again after the rotation to landscape (fills the new height, not a smaller
  // picture in the middle), and again after the rotation back.
  await expectFitted(page, startSize);
  await page.setViewportSize({ width: 780, height: 390 });
  await expect(focus).toBeVisible();
  await expectFitted(page, { width: 780, height: 390 });
  await page.setViewportSize(startSize);
  await expectFitted(page, startSize);

  // Leave full screen via the close button first -> back to inline viewer, then re-open and step to the WSI slide.
  // The controls fade after about two seconds; a touch brings them back.
  await focus.dispatchEvent('pointerdown');
  await page.getByTestId('focus-top-close').click();
  await expect(focus).toHaveCount(0);
  await expect(page.getByTestId('image-viewer')).toBeVisible();

  await page.getByTestId('image-next').evaluate((el) => el.scrollIntoView({ block: 'center' }));
  await page.getByTestId('image-next').click();
  await page.getByTestId('image-next').evaluate((el) => el.scrollIntoView({ block: 'center' }));
  await page.getByTestId('image-next').click();
  await expect(page.getByTestId('image-position')).toContainText('3');
  await page.getByTestId('focus-open').click();

  await expect(focus).toBeVisible();
  const focusViewer = focus.getByTestId('slide-viewer');
  await expect(focusViewer).toHaveAttribute('data-opened', 'true');
  await expect.poll(async () => (await stubLog(page)).some((e) => e.path.includes('/dzi_files/'))).toBe(true);

  // Rotating while at fit-to-screen keeps it fit-to-screen (not falsely zoomed) and edge-to-edge.
  await page.setViewportSize({ width: 780, height: 390 });
  await expect(focus).toBeVisible();
  expect(await focus.boundingBox()).toEqual({ x: 0, y: 0, width: 780, height: 390 });
  await expect(focusViewer).toHaveAttribute('data-zoomed', 'false');
  await page.setViewportSize(startSize);
  await expect(focusViewer).toHaveAttribute('data-zoomed', 'false');

  // Zoom in on the slide, then rotate to landscape phone viewport: stays in full screen edge-to-edge and keeps zoomed state.
  await focusViewer.dblclick({ position: { x: 260, y: 300 } });
  await expect(focusViewer).toHaveAttribute('data-zoomed', 'true');
  await focusViewer.evaluate((el) => {
    (window as unknown as { __osdCanvas?: Element | null }).__osdCanvas = el.querySelector('canvas');
  });

  await page.setViewportSize({ width: 780, height: 390 });
  await expect(focus).toBeVisible();
  const landscapeBox = await focus.boundingBox();
  expect(landscapeBox).toEqual({ x: 0, y: 0, width: 780, height: 390 });
  await expect(focusViewer).toHaveAttribute('data-opened', 'true');
  await expect(focusViewer).toHaveAttribute('data-zoomed', 'true');
  const sameCanvas = await focusViewer.evaluate((el) => el.querySelector('canvas') === (window as unknown as { __osdCanvas?: Element | null }).__osdCanvas);
  expect(sameCanvas).toBe(true);

  // Rotate back to portrait, then use Back twice: first leaves full screen to the viewer, second leaves the viewer to the case.
  await page.setViewportSize(startSize);
  await expect(focus).toBeVisible();
  await page.goBack();
  await expect(focus).toHaveCount(0);
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await expect(page).toHaveURL(/\/images\/[^/?]+$/);

  await page.goBack();
  await expect(page.getByTestId('image-viewer')).toHaveCount(0);
  await expect(page.getByTestId('gallery')).toBeVisible();
});
