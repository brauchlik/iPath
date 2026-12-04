import type { Page } from '@playwright/test';
import { backgroundAndReturn, control, expect, pairByTyping, resetStub, stubState, test } from './helpers';

// VIEW1-APP: comments on an open image or slide in the app, with the saved view. The stand-in's case "new" has Overview and Detail (plain images) and Slide (a DZI, kind Wsi). The area
// a slide comment saves and its 150 px picture come from the shared capture (ui/src/content/viewRegion.ts); the stand-in checks them like the real server (a view only on a slide).
interface Body { text: string; documentId?: string; id?: string; viewRegion?: { x: number; y: number; width: number; height: number; thumbnail?: string | null } }
interface Region { x: number; y: number; width: number; height: number }

const bodies = async (page: Page) => ((await stubState(page)) as unknown as { commentBodies: Body[] }).commentBodies;
const slideId = '0192d000-0000-7000-8000-000000000003';

async function openCase(page: Page, beforePairing?: () => Promise<void>) {
  await resetStub(page);
  await beforePairing?.();
  await pairByTyping(page);
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.getByTestId('case-title')).toHaveText('Synthetic case: new');
  await expect(page.locator('.gtiles a.th')).toHaveCount(3);
}

async function openTile(page: Page, index: number) {
  await page.locator('.gtiles a.th').nth(index).click();
  await expect(page.getByTestId('image-viewer')).toBeVisible();
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
}

const drawer = (page: Page) => page.getByTestId('image-comments');

async function write(page: Page, text: string) {
  await drawer(page).locator('textarea').fill(text);
}

// Zoom into the slide with the viewer's own button, so the saved area is not the whole picture.
async function zoomIn(page: Page) {
  await page.getByTestId('zoom-in').click();
  await page.getByTestId('zoom-in').click();
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-zoomed', 'true');
  await page.waitForTimeout(1200);
}

const near = (a: Region, b: Region) => (['x', 'y', 'width', 'height'] as const).every((key) => Math.abs(a[key] - b[key]) < 1e-3);

test('slide_CommentWithTheBoxTicked_SendsTheAreaAndThePicture_AndShowsTheThumbnail', async ({ page }) => {
  await openCase(page);
  await openTile(page, 2);
  await zoomIn(page);

  await expect(drawer(page).getByRole('heading', { name: /^This image/ })).toBeVisible();
  await write(page, 'Mitoses in this area.');
  await expect(drawer(page).getByTestId('save-view')).toBeChecked();
  await drawer(page).getByTestId('comment-send').click();

  const mine = drawer(page).getByTestId('comment').filter({ hasText: 'Mitoses in this area.' });
  await expect(mine).toBeVisible();
  await expect(mine.getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'crop');
  const [sent] = await bodies(page);
  expect(sent!.documentId).toBe(slideId);
  expect(sent!.viewRegion!.width).toBeLessThan(0.6);
  expect(sent!.viewRegion!.thumbnail).toMatch(/^\/9j\/[A-Za-z0-9+/=]+$/);
  expect(Buffer.from(sent!.viewRegion!.thumbnail!, 'base64').length).toBeLessThan(24 * 1024);
  // The new comment is listed under "This image" only, not again under "Other comments".
  await expect(page.getByTestId('other-comments')).not.toContainText('Mitoses in this area.');
});

test('slide_TheCanvasCannotBeRead_TheViewIsSavedWithoutAPicture_AndTheThumbnailIsTheSlideWithAFrame', async ({ page }) => {
  // What a tainted canvas does: reading it throws.
  await page.addInitScript(() => {
    HTMLCanvasElement.prototype.toDataURL = () => {
      throw new DOMException('The canvas has been tainted', 'SecurityError');
    };
  });
  await openCase(page);
  await openTile(page, 2);
  await zoomIn(page);
  await write(page, 'No picture of this one.');
  await drawer(page).getByTestId('comment-send').click();

  const mine = drawer(page).getByTestId('comment').filter({ hasText: 'No picture of this one.' });
  await expect(mine).toBeVisible();
  const [sent] = await bodies(page);
  expect(sent!.viewRegion).toBeDefined();
  expect(sent!.viewRegion!.width).toBeLessThan(0.6);
  expect(sent!.viewRegion!.thumbnail ?? null).toBeNull();
  await expect(mine.getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'frame');
  await expect(mine.getByTestId('comment-thumbnail-frame')).toBeVisible();
});

test('slide_UntickedBox_SendsNoView', async ({ page }) => {
  await openCase(page);
  await openTile(page, 2);
  await write(page, 'Just a note.');
  await drawer(page).getByTestId('save-view').uncheck();
  await drawer(page).getByTestId('comment-send').click();

  await expect(drawer(page).getByTestId('comment').filter({ hasText: 'Just a note.' })).toBeVisible();
  const [sent] = await bodies(page);
  expect(sent!.documentId).toBe(slideId);
  expect(sent!.viewRegion).toBeUndefined();
});

test('image_APlainImage_HasNoCheckbox_AndSendsNoView_AndShowsTheImageThumbnail', async ({ page }) => {
  await openCase(page);
  await openTile(page, 0);
  await write(page, 'A note on the overview.');
  await expect(drawer(page).getByTestId('save-view')).toHaveCount(0);
  await drawer(page).getByTestId('comment-send').click();

  const mine = drawer(page).getByTestId('comment').filter({ hasText: 'A note on the overview.' });
  await expect(mine).toBeVisible();
  await expect(mine.getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'image');
  const [sent] = await bodies(page);
  expect(sent!.documentId).toBeTruthy();
  expect(sent!.viewRegion).toBeUndefined();
});

test('thumbnail_AClickOpensTheSlideAtTheSavedArea', async ({ page }) => {
  await openCase(page);
  await openTile(page, 2);
  await zoomIn(page);
  await write(page, 'Look here.');
  await drawer(page).getByTestId('comment-send').click();
  await expect(drawer(page).getByTestId('comment').filter({ hasText: 'Look here.' })).toBeVisible();
  const saved = (await bodies(page))[0]!.viewRegion!;

  // Back to the case; its discussion lists the comment with the thumbnail, a click opens the slide at the area.
  await page.getByTestId('back-to-case').click();
  await expect(page.getByTestId('gallery')).toBeVisible();
  const thumbnail = page.getByTestId('discussion').getByTestId('comment').filter({ hasText: 'Look here.' }).getByTestId('comment-thumbnail');
  await expect(thumbnail).toHaveAttribute('data-mode', 'crop');
  // "‹ Case" swallows clicks for 400 ms after the overview lands (MOB7: a double tap must not hit what lies under the button).
  await page.waitForTimeout(700);
  await thumbnail.click();
  await expect(page).toHaveURL(/\/images\/[^?]+\?view=/);
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.waitForTimeout(1500);

  // What the viewer shows now is read the way the comment box reads it: a second comment with the box ticked saves the area on screen.
  await write(page, 'Same place again.');
  await drawer(page).getByTestId('comment-send').click();
  await expect(drawer(page).getByTestId('comment').filter({ hasText: 'Same place again.' })).toBeVisible();
  const restored = (await bodies(page))[1]!.viewRegion!;
  expect(near(restored, saved), `restored ${JSON.stringify({ ...restored, thumbnail: undefined })} saved ${JSON.stringify({ ...saved, thumbnail: undefined })}`).toBe(true);
});

// Review M1: the area an image opens at is held only until the person moves the slide. A person who zoomed out after opening at a saved area and then turns the phone
// keeps THEIR view: the viewer is not pulled back to the saved area by the resize.
for (const way of ['zoom-out button', 'drag'] as const) {
test(`thumbnail_AfterThePersonMovesTheSlide_${way.replace(' ', '_')}_ATurnOfThePhoneDoesNotPullItBackToTheSavedArea`, async ({ page }) => {
  await openCase(page);
  await openTile(page, 2);
  await zoomIn(page);
  await write(page, 'The saved area.');
  await drawer(page).getByTestId('comment-send').click();
  await expect(drawer(page).getByTestId('comment').filter({ hasText: 'The saved area.' })).toBeVisible();
  const saved = (await bodies(page))[0]!.viewRegion!;
  await page.getByTestId('back-to-case').click();
  await expect(page.getByTestId('gallery')).toBeVisible();
  await page.waitForTimeout(700);
  await page.getByTestId('discussion').getByTestId('comment').filter({ hasText: 'The saved area.' }).getByTestId('comment-thumbnail').click();
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.waitForTimeout(1500);

  // The person moves the slide (the viewer lets go of the saved area), then turns the phone.
  if (way === 'drag') {
    const box = (await page.getByTestId('slide-viewer').boundingBox())!;
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    await page.mouse.down();
    await page.mouse.move(box.x + box.width / 2 - 50, box.y + box.height / 2 - 30, { steps: 8 });
    await page.mouse.up();
  } else {
    await page.getByTestId('zoom-out').click();
  }

  await page.waitForTimeout(1200);
  await page.setViewportSize({ width: 780, height: 390 });
  await page.waitForTimeout(1200);
  await write(page, 'After the turn.');
  await drawer(page).getByTestId('comment-send').click();
  await expect(drawer(page).getByTestId('comment').filter({ hasText: 'After the turn.' })).toBeVisible();
  const after = (await bodies(page))[1]!.viewRegion!;
  expect(Math.abs(after.height - saved.height), 'the person\'s own view, not the saved area again').toBeGreaterThan(0.05);
});
}

test('drawer_ThisImageOnTop_OtherCommentsBelow_ReadOnly', async ({ page }) => {
  await openCase(page, async () => {
    await control(page, { action: 'seedComment', id: '0192f000-0000-7000-8000-00000000aa01', text: 'On the overview.', documentId: '0192d000-0000-7000-8000-000000000001' });
    await control(page, { action: 'seedComment', id: '0192f000-0000-7000-8000-00000000aa02', text: 'On the slide by someone else.', documentId: slideId, viewRegion: { x: 0.1, y: 0.1, width: 0.3, height: 0.3 } });
  });
  await expect(page.getByTestId('discussion').getByTestId('comment').filter({ hasText: 'On the slide by someone else.' })).toBeVisible();
  await page.locator('.gtiles a.th').nth(2).click();
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');

  await expect(drawer(page).getByTestId('comment')).toHaveCount(1);
  await expect(drawer(page)).toContainText('On the slide by someone else.');
  // A view saved without a picture: the slide's thumbnail with a frame.
  await expect(drawer(page).getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'frame');
  const others = page.getByTestId('other-comments');
  await expect(others.getByRole('heading', { name: /^Other comments/ })).toBeVisible();
  await expect(others.getByTestId('other-comment').filter({ hasText: 'On the overview.' })).toBeVisible();
  await expect(others.locator('textarea, [data-testid="comment-box"]')).toHaveCount(0);
  // The drawer sits under the picture (after it on the page), not over it.
  const placed = await page.evaluate(() => {
    const box = document.querySelector('.imgbox')!.getBoundingClientRect();
    const panel = document.querySelector('[data-testid="image-comments-panel"]')!.getBoundingClientRect();
    return { imageBottom: box.bottom, panelTop: panel.top, panelWidth: panel.width, page: window.innerWidth };
  });
  expect(placed.panelTop).toBeGreaterThanOrEqual(placed.imageBottom - 1);
  expect(placed.panelWidth).toBeGreaterThan(placed.page * 0.8);
});

test('offline_ASlideCommentWaitsWithItsAreaAndPicture_AndTheRequestCarriesThemWhenTheLineIsBack', async ({ page }) => {
  await openCase(page);
  await openTile(page, 2);
  await zoomIn(page);
  await write(page, 'Written on the train.');
  await control(page, { action: 'setOffline', value: true });
  await drawer(page).getByTestId('comment-send').click();

  const waiting = page.getByTestId('pending-comment');
  await expect(waiting).toContainText('Written on the train.');
  await expect(waiting.getByTestId('pending-crop')).toBeVisible();
  expect(await bodies(page)).toEqual([]);

  await control(page, { action: 'setOffline', value: false });
  await backgroundAndReturn(page);
  await expect.poll(async () => (await bodies(page)).length, { timeout: 20_000 }).toBeGreaterThan(0);
  const [sent] = await bodies(page);
  expect(sent!.text).toBe('Written on the train.');
  expect(sent!.documentId).toBe(slideId);
  expect(sent!.viewRegion!.width).toBeLessThan(0.6);
  expect(sent!.viewRegion!.thumbnail).toMatch(/^\/9j\//);
  await expect(page.getByTestId('pending-comment')).toHaveCount(0, { timeout: 20_000 });
  await expect(drawer(page).getByTestId('comment').filter({ hasText: 'Written on the train.' }).getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'crop');
});

test('offline_ASlideCommentWithoutAPicture_ShowsTheViewChipWhileItWaits', async ({ page }) => {
  await page.addInitScript(() => {
    HTMLCanvasElement.prototype.toDataURL = () => {
      throw new DOMException('The canvas has been tainted', 'SecurityError');
    };
  });
  await openCase(page);
  await openTile(page, 2);
  await zoomIn(page);
  await write(page, 'Region only.');
  await control(page, { action: 'setOffline', value: true });
  await drawer(page).getByTestId('comment-send').click();

  const waiting = page.getByTestId('pending-comment');
  await expect(waiting).toContainText('Region only.');
  await expect(waiting.getByTestId('pending-view')).toHaveText('With the saved view');
  await expect(waiting.getByTestId('pending-crop')).toHaveCount(0);

  await control(page, { action: 'setOffline', value: false });
  await backgroundAndReturn(page);
  await expect.poll(async () => (await bodies(page)).length, { timeout: 20_000 }).toBeGreaterThan(0);
  const [sent] = await bodies(page);
  expect(sent!.viewRegion!.width).toBeLessThan(0.6);
  expect(sent!.viewRegion!.thumbnail ?? null).toBeNull();
});

// Review S1: the server refuses the view of a waiting comment; the text is delivered once more, with the same id and without the view.
test('offline_TheServerRefusesTheViewOfAWaitingComment_TheTextIsDeliveredWithoutItWithTheSameId', async ({ page }) => {
  await openCase(page);
  await openTile(page, 2);
  await zoomIn(page);
  await write(page, 'Text that must arrive.');
  await control(page, { action: 'setOffline', value: true });
  await drawer(page).getByTestId('comment-send').click();
  await expect(page.getByTestId('pending-comment')).toContainText('Text that must arrive.');
  await control(page, { action: 'refuseViews', value: true });
  await control(page, { action: 'setOffline', value: false });
  await backgroundAndReturn(page);

  await expect.poll(async () => (await bodies(page)).length, { timeout: 20_000 }).toBe(2);
  const [first, second] = await bodies(page);
  expect(first!.viewRegion).toBeDefined();
  expect(second!.viewRegion).toBeUndefined();
  expect(second!.id).toBe(first!.id);
  expect(second!.text).toBe('Text that must arrive.');
  await expect(page.getByTestId('pending-comment')).toHaveCount(0, { timeout: 20_000 });
  await expect(drawer(page).getByTestId('comment').filter({ hasText: 'Text that must arrive.' })).toBeVisible();
});

test('offline_TheCopyKeepsTheViewOfASyncedComment_AndAStaleCommentWithoutOneStillShows', async ({ page }) => {
  await resetStub(page);
  await control(page, { action: 'seedComment', id: '0192f000-0000-7000-8000-00000000bb01', text: 'Synced with a view.', documentId: slideId, viewRegion: { x: 0.2, y: 0.2, width: 0.25, height: 0.25, thumbnail: '/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAMCAgICAgMCAgIDAwMDBAYEBAQEBAgGBgUGCQgKCgkICQkKDA8MCgsOCwkJDRENDg8QEBEQCgwSExIQEw8QEBD/yQALCAABAAEBAREA/8wABgAQEAX/2gAIAQEAAD8A0s8g/9k=' } });
  await control(page, { action: 'seedComment', id: '0192f000-0000-7000-8000-00000000bb02', text: 'Synced, an older shape without the field.', documentId: slideId });
  await pairByTyping(page);
  await expect(page.getByTestId('updated-text')).toContainText('Updated');
  await control(page, { action: 'setOffline', value: true });
  await page.locator('.m-row').first().click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.getByTestId('case-title')).toContainText('Synthetic case');

  const withView = page.getByTestId('discussion').getByTestId('comment').filter({ hasText: 'Synced with a view.' });
  await expect(withView.getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'crop');
  await expect(withView.getByTestId('comment-thumbnail-crop')).toBeVisible();
  const without = page.getByTestId('discussion').getByTestId('comment').filter({ hasText: 'older shape' });
  await expect(without).toBeVisible();
  await expect(without.getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'image');
});

const phones = [
  { name: '360x800 portrait', width: 360, height: 800 },
  { name: '412x915 portrait', width: 412, height: 915 },
  { name: '844x390 landscape', width: 844, height: 390 },
];

for (const phone of phones) {
  test(`drawer_TouchTargetsAre48px_AndNothingOfTheViewerIsCovered_${phone.name}`, async ({ page }) => {
    await page.setViewportSize(phone);
    await openCase(page, () => control(page, { action: 'seedComment', id: '0192f000-0000-7000-8000-00000000cc01', text: 'A comment with a picture.', documentId: slideId, viewRegion: { x: 0.1, y: 0.1, width: 0.3, height: 0.3 } }));
    await openTile(page, 2);
    await drawer(page).locator('textarea').click();
    await drawer(page).locator('textarea').fill('x');
    await expect(drawer(page).getByTestId('save-view-row')).toBeVisible();

    const sizes = await page.evaluate(() => {
      const box = (selector: string) => {
        const el = document.querySelector(`[data-testid="image-comments"] ${selector}`);
        const r = el?.getBoundingClientRect();
        return r ? { w: Math.round(r.width), h: Math.round(r.height) } : null;
      };
      const stage = document.querySelector('.imgbox')!.getBoundingClientRect();
      const panel = document.querySelector('[data-testid="image-comments-panel"]')!.getBoundingClientRect();
      const covered = ['[data-testid="focus-open"]', '[data-testid="back-to-case"]', '.zctl', '[data-testid="image-next"]'].map((selector) => {
        const r = document.querySelector(selector)?.getBoundingClientRect();
        return r ? !(r.right <= panel.left || r.left >= panel.right || r.bottom <= panel.top || r.top >= panel.bottom) : false;
      });
      return {
        textarea: box('textarea'), send: box('[data-testid="comment-send"]'), cancel: box('[data-testid="comment-cancel"]'), saveRow: box('[data-testid="save-view-row"]'),
        checkbox: box('[data-testid="save-view"]'), thumbnail: box('[data-testid="comment-thumbnail"]'),
        overlap: covered.some(Boolean), panelBelow: panel.top >= stage.bottom - 1, horizontalScroll: document.documentElement.scrollWidth > window.innerWidth + 1,
      };
    });
    expect(sizes.textarea!.h).toBeGreaterThanOrEqual(48);
    expect(sizes.send!.h).toBeGreaterThanOrEqual(48);
    expect(sizes.cancel!.h).toBeGreaterThanOrEqual(48);
    expect(sizes.saveRow!.h).toBeGreaterThanOrEqual(48);
    expect(sizes.thumbnail!.w).toBeGreaterThanOrEqual(48);
    expect(sizes.thumbnail!.h).toBeGreaterThanOrEqual(48);
    expect(sizes.overlap, 'the drawer covers none of the viewer buttons').toBe(false);
    expect(sizes.panelBelow, 'the drawer is under the picture').toBe(true);
    expect(sizes.horizontalScroll, 'no sideways scrolling').toBe(false);
    // The sent comment appears and the box keeps its place.
    await drawer(page).getByTestId('comment-send').click();
    await expect(drawer(page).getByTestId('comment').filter({ hasText: 'x' }).first()).toBeVisible();
  });
}
