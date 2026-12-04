import { expect, type Page, test } from '@playwright/test';
import { adminPage, newGroup } from './d1Helpers';

// R43 / R46b in the browser (Chromium): the one sticky Save bar on the admin group's Settings tab, on a synthetic group. It appears with the first
// edit without scrolling, takes the whole width of the content area (from the sidebar's edge to the window's right edge, not over the sidebar), never covers the last field, Save works and the bar goes; once
// again on a phone viewport.
test.use({ locale: 'en-GB' });
test.setTimeout(2 * 60_000);

const box = async (page: Page, id: string) => (await page.getByTestId(id).boundingBox())!;

test('group settings: edit a field, the bar shows without scrolling, Save works, the bar is gone', async ({ browser }) => {
  const admin = await adminPage(browser);
  const groupId = await newGroup(admin, `R43 desktop ${Date.now().toString(36)}`);
  await admin.setViewportSize({ width: 1280, height: 720 });
  await admin.goto(`/admin/groups/${groupId}`);
  await expect(admin.locator('#set-name')).toBeVisible();
  await expect(admin.getByTestId('savebar')).toHaveCount(0);

  await admin.locator('#set-name').fill(`R43 renamed ${Date.now().toString(36)}`);
  await expect(admin.getByTestId('savebar')).toBeInViewport();
  await expect(admin.getByTestId('settings-save')).toBeInViewport();
  await expect(admin.getByTestId('savebar-live')).toHaveText('Unsaved changes');
  // The bar slides in for a moment, so it is measured once it stands still.
  await expect.poll(async () => { const b = await box(admin, 'savebar'); return Math.round(b.y + b.height); }).toBe(720);
  const bar = await box(admin, 'savebar');
  const sidebar = await box(admin, 'sidebar');
  expect(bar.x).toBeCloseTo(sidebar.x + sidebar.width, 0);
  expect(bar.x + bar.width).toBeCloseTo(1280, 0);

  // Firefox sends the wheel to the element under the pointer, which is at 0,0 (the sidebar) until it is moved into the page.
  await admin.mouse.move(700, 300);
  const last = admin.locator('[data-setting]').last();
  // Firefox scrolls a limited distance per wheel event, so the wheel is turned until the scrolling ancestor of the last field is at its end.
  await expect.poll(async () => {
    await admin.mouse.wheel(0, 3_000);
    return last.evaluate((el) => {
      for (let p: Element | null = el.parentElement; p; p = p.parentElement) {
        if (p.scrollHeight > p.clientHeight && /auto|scroll/.test(getComputedStyle(p).overflowY)) return p.scrollTop + p.clientHeight >= p.scrollHeight - 1;
      }
      const root = document.scrollingElement!;
      return root.scrollTop + window.innerHeight >= root.scrollHeight - 1;
    });
  }).toBe(true);
  await expect(last).toBeInViewport();
  const lastBox = (await last.boundingBox())!;
  expect(lastBox.y + lastBox.height).toBeLessThanOrEqual((await box(admin, 'savebar')).y + 1);

  await admin.getByTestId('settings-save').click();
  await expect(admin.getByTestId('settings-saved')).toBeVisible();
  await expect(admin.getByTestId('settings-save')).toHaveCount(0);
  await expect(admin.getByTestId('savebar')).toHaveCount(0);
});

test('group settings on a phone: a full-width bar with thumb-sized buttons, Cancel puts the field back', async ({ browser }) => {
  const admin = await adminPage(browser);
  const groupId = await newGroup(admin, `R43 phone ${Date.now().toString(36)}`);
  await admin.setViewportSize({ width: 375, height: 812 });
  await admin.goto(`/admin/groups/${groupId}`);
  const name = admin.locator('#set-name');
  const before = await name.inputValue();

  await name.fill(`${before} 2`);
  await expect.poll(async () => { const b = await box(admin, 'savebar'); return Math.round(b.y + b.height); }).toBe(812);
  const bar = await box(admin, 'savebar');
  const rail = await box(admin, 'sidebar');
  expect(bar.x).toBeGreaterThanOrEqual(rail.x + rail.width - 1);
  expect(bar.x + bar.width).toBeCloseTo(375, 0);
  expect((await box(admin, 'settings-save')).height).toBeGreaterThanOrEqual(44);
  await expect(admin.getByTestId('settings-save')).toBeInViewport();

  await admin.getByTestId('settings-cancel').click();
  await expect(admin.getByTestId('savebar')).toHaveCount(0);
  await expect(name).toHaveValue(before);
});
