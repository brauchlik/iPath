import { expect, test, type Browser, type Page } from '@playwright/test';
import { adminPage, newGroup, newMember, ownPublishedCase } from './d1Helpers';
import { e2e } from './ports.mjs';

// MOBILE-UI2: the phone rule on a 390 px and a 360 px screen (Chromium with phone emulation: touch, coarse pointer, 2x).
// One synthetic member, one group of its own, one published case with three images with long names.
test.use({ locale: 'en-GB' });
test.setTimeout(4 * 60_000);

// A 1x1 PNG: the pictures only need to exist.
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==', 'base64');
const longNames = [
  'Synthetic_long_file_name_for_review_scan_0001_HE_stain_40x_region_of_interest.png',
  'second image.png',
  'Synthetic_IHC_panel_CD20_CD3_Ki67_overview_scan_final_v3_2026.png',
];

async function phone(browser: Browser, source: Page, width: number, height = 844): Promise<Page> {
  const context = await browser.newContext({
    baseURL: e2e.uiUrl, locale: 'en-GB', storageState: await source.context().storageState(),
    viewport: { width, height }, deviceScaleFactor: 2, isMobile: true, hasTouch: true,
  });
  return context.newPage();
}

let scene: Promise<{ member: Page; caseId: string }> | null = null;
function sceneFor(browser: Browser) {
  return (scene ??= (async () => {
    const admin = await adminPage(browser);
    const { page: member } = await newMember(browser, admin, 'mui2');
    const group = await newGroup(admin, `Zz MOBILE-UI2 ${Date.now().toString(36)}`);
    const caseId = await ownPublishedCase(member, group, 'Synthetic skin biopsy, left forearm');
    await member.goto(`/cases/${caseId}`);
    await member.getByRole('button', { name: 'Add images' }).click();
    await member.getByTestId('add-images').getByTestId('photos-input').setInputFiles(longNames.map((name) => ({ name, mimeType: 'image/png', buffer: png })));
    await member.getByTestId('add-images').getByTestId('upload-item').first().waitFor({ timeout: 120_000 });
    await member.waitForFunction(() => document.querySelectorAll('[data-testid="add-images"] progress').length === 0, null, { timeout: 120_000 });
    await member.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();
    return { member, caseId };
  })());
}

const noSidewaysScroll = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth === document.documentElement.clientWidth);

test('the case toolbar stays on one row at 390 px and every icon button keeps its name', async ({ browser }) => {
  const { member, caseId } = await sceneFor(browser);
  const page = await phone(browser, member, 390);
  await page.goto(`/cases/${caseId}`);
  const toolbar = page.getByRole('toolbar');
  await expect(toolbar.locator('[data-action="comment"]')).toBeVisible();
  // One row: no button was pushed to a second line, so the expand button is not shown and every visible button has the same top.
  await expect(page.getByTestId('more-actions')).toBeHidden();
  const tops = await toolbar.locator('.tb:visible').evaluateAll((buttons) => buttons.map((b) => Math.round(b.getBoundingClientRect().top)));
  expect(tops.length).toBeGreaterThanOrEqual(5);
  expect(new Set(tops).size).toBe(1);
  // The icon is not read out; the button has the name.
  const comment = toolbar.locator('[data-action="comment"]');
  await expect(comment).toHaveAttribute('aria-label', /\w/);
  await expect(comment.locator('svg[aria-hidden="true"]')).toHaveCount(1);
  await expect(comment.locator('svg')).toHaveAttribute('fill', 'currentColor');
  const size = await comment.boundingBox();
  expect(size!.height).toBeGreaterThanOrEqual(44);
  expect(await noSidewaysScroll(page)).toBe(true);
  await page.context().close();
});

test('My groups shows no Community and Role columns at 390 px, and the full table on a desktop', async ({ browser }) => {
  const { member } = await sceneFor(browser);
  const page = await phone(browser, member, 390);
  await page.goto('/my/groups');
  const table = page.getByTestId('my-groups-table');
  await expect(table).toBeVisible();
  await expect(table.getByRole('columnheader', { name: 'Group' })).toBeVisible();
  await expect(table.getByRole('columnheader', { name: 'Cases' })).toBeVisible();
  await expect(table.getByRole('columnheader', { name: 'Community' })).toBeHidden();
  await expect(table.getByRole('columnheader', { name: 'Role' })).toBeHidden();
  expect(await noSidewaysScroll(page)).toBe(true);
  await page.context().close();

  const desktop = await (await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', storageState: await member.context().storageState(), viewport: { width: 1280, height: 900 } })).newPage();
  await desktop.goto('/my/groups');
  await expect(desktop.getByTestId('my-groups-table').getByRole('columnheader', { name: 'Community' })).toBeVisible();
  await expect(desktop.getByTestId('my-groups-table').getByRole('columnheader', { name: 'Role' })).toBeVisible();
  await desktop.context().close();
});

test('the images edit mode does not scroll sideways at 360 px, the file names are clamped and the touch hint is hidden', async ({ browser }) => {
  const { member, caseId } = await sceneFor(browser);
  const page = await phone(browser, member, 360, 740);
  await page.goto(`/cases/${caseId}`);
  const more = page.getByTestId('more-actions');
  if (await more.isVisible()) await more.click();
  await page.locator('[data-action="addImages"]').click();
  const uploader = page.getByTestId('add-images').getByTestId('uploader');
  await expect(uploader.getByTestId('upload-button')).toBeVisible();
  await expect(uploader.getByRole('button', { name: 'Done' })).toBeVisible();
  expect(await noSidewaysScroll(page)).toBe(true);
  const box = await uploader.getByRole('button', { name: 'Done' }).boundingBox();
  expect(box!.x + box!.width).toBeLessThanOrEqual(360);
  await expect(uploader.locator('.hint')).toBeHidden();
  // The caption takes two lines at most, so it cannot grow over the Cover badge and the remove button.
  const caption = uploader.locator('.stile .cap').first();
  await expect(caption).toBeVisible();
  expect(await caption.evaluate((el) => getComputedStyle(el).webkitLineClamp)).toBe('2');
  await page.context().close();
});

test('the case list uses the two-line phone layout under 560 px, 40 px filters, and the desktop list as before', async ({ browser }) => {
  const { member, caseId } = await sceneFor(browser);
  const group = (await member.evaluate(async (id) => ((await (await fetch(`/api/cases/${id}`)).json()) as { groupId: string }).groupId, caseId));
  const page = await phone(browser, member, 390);
  await page.goto(`/groups/${group}`);
  await expect(page.getByTestId('case-list').locator('.crow.pl').first()).toBeVisible();
  // The second line holds the sender; a tap on it is a tap on the row (one big target).
  const who = page.getByTestId('case-list').locator('.crow.pl .who').first();
  await expect(who).toBeVisible();
  expect((await who.boundingBox())!.height).toBeGreaterThan(8);
  await expect(who).toHaveCSS('pointer-events', 'none');
  // UIMOB1: on a phone the search field sits behind the search icon (44 px).
  const searchToggle = page.getByTestId('case-search-toggle');
  expect((await searchToggle.boundingBox())!.height).toBeGreaterThanOrEqual(40);
  expect((await page.getByTestId('case-sort').boundingBox())!.height).toBeGreaterThanOrEqual(40);
  expect(await noSidewaysScroll(page)).toBe(true);
  await page.context().close();

  const desktop = await (await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', storageState: await member.context().storageState(), viewport: { width: 1280, height: 900 } })).newPage();
  await desktop.goto(`/groups/${group}`);
  await expect(desktop.getByTestId('case-list').locator('.crow').first()).toBeVisible();
  await expect(desktop.getByTestId('case-list').locator('.crow.pl')).toHaveCount(0);
  await desktop.context().close();
});
