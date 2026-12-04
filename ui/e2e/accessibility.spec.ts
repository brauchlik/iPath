import { expect, test, type Page } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';

test.use({ locale: 'en-GB' });

const pages = ['/', '/login', '/account/register', '/account/check-mail', '/account/confirm-email'];

async function unlabelledFields(page: Page) {
  return page.evaluate(() =>
    [...document.querySelectorAll<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>('input, select, textarea')]
      .filter((el) => el.offsetParent !== null || el.getClientRects().length > 0)
      .filter((el) => el.labels?.length === 0 && !el.getAttribute('aria-label') && !el.getAttribute('aria-labelledby'))
      .map((el) => el.id || el.outerHTML.slice(0, 80)),
  );
}

for (const path of pages) {
  for (const width of [390, 1280]) {
    test(`every visible field on ${path} has a label (${width} px)`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(path);
      await expect(page.locator('h1, h2').filter({ visible: true }).first()).toBeVisible();

      expect(await unlabelledFields(page)).toEqual([]);
    });
  }
}

test('every field on the signed-in page and its menu has a label', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await page.getByRole('button', { name: 'Account menu' }).click();

  expect(await unlabelledFields(page)).toEqual([]);
});

test('every field on /dev has a label', async ({ page }) => {
  const admin = seededAdmin();
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  await page.goto('/dev');
  await expect(page.getByTestId('dev-mail').locator('select')).toBeVisible();

  expect(await unlabelledFields(page)).toEqual([]);
});

test('signing in and out on / moves the focus to the new heading', async ({ page }) => {
  const admin = seededAdmin();
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/');

  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeFocused();

  await page.getByRole('button', { name: 'Account menu' }).click();
  await page.locator('#account-menu').getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Discuss difficult cases' })).toBeFocused();
});

test('sign in: empty submit focuses the email field', async ({ page }) => {
  await page.goto('/login');

  await page.getByRole('button', { name: 'Sign in' }).click();

  await expect(page.getByLabel('Email')).toBeFocused();
  await expect(page.locator('#si-email-error')).toHaveText('Please fill in this field.');
});

// Firefox (as Playwright runs it) does not tab to links and selects, so each element is focused directly after a
// key press, which keeps the browser in keyboard mode (:focus-visible).
test('the keyboard focus ring is visible on fields, buttons, links and the language select', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/login');
  await page.keyboard.press('Tab');

  for (const selector of ['#si-email', '#si-password', 'button[type="submit"]', '.alt a >> nth=0', '.alt a >> nth=1', '.util-nav select', '.pw .eye']) {
    const element = page.locator(selector);
    await element.focus();
    const outline = await element.evaluate((el) => {
      const style = getComputedStyle(el);
      return `${style.outlineStyle} ${style.outlineWidth}`;
    });
    expect(outline, `focus ring on ${selector}`).toMatch(/^solid [1-9]/);
  }
});
