import { expect, test, type Browser, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';
import { createConfirmedUser, signInThroughUi } from './helpers';

// R32: a system admin sets a user's password on the admin user page; the user signs in with it and is not asked to change it; the user's
// other sessions end, the admin's stays. Synthetic accounts only; the password below is a fake.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });

const fake = 'Fake-Slide-Pw-4Q!';

async function signedInSession(browser: Browser, email: string, password: string): Promise<Page> {
  const page = await (await browser.newContext({ locale: 'en-GB' })).newPage();
  await page.goto('/login');
  await signInThroughUi(page, email, password);
  await expect(page).not.toHaveURL(/\/login$/);
  expect(await meStatus(page)).toBe(200);
  return page;
}

const meStatus = (page: Page) => page.evaluate(async () => (await fetch('/api/account/me')).status);

test('admin sets a password: rules and match checks, confirmation, user signs in without a prompt, other session ends', async ({ browser, page }) => {
  test.setTimeout(300_000);
  const admin = await adminPage(browser);
  const user = await createConfirmedUser(page, 'r32');
  const userId = await admin.evaluate(async (userName) => {
    const found = (await (await fetch('/api/admin/users/search', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text: userName }),
    })).json()) as { items: { id: string; userName: string }[] };
    return found.items.find((u) => u.userName === userName)!.id;
  }, user.userName);
  const other = await signedInSession(browser, user.email, user.password);

  await admin.goto(`/admin/users/${userId}`);
  await expect(admin.getByTestId('set-password')).toBeVisible();
  await admin.getByTestId('set-password-open').click();
  await expect(admin.locator('#sp-password')).toHaveAttribute('autocomplete', 'new-password');
  await expect(admin.locator('#sp-repeat')).toHaveAttribute('autocomplete', 'new-password');
  await expect(admin.locator('[data-rule="length"]')).toBeVisible();

  await admin.locator('#sp-password').fill('short');
  await admin.locator('#sp-repeat').fill('short');
  await admin.getByTestId('set-password-submit').click();
  await expect(admin.getByTestId('set-password-error')).toHaveText('The password does not meet all the rules below.');

  await admin.locator('#sp-password').fill(fake);
  await admin.locator('#sp-repeat').fill(`${fake}x`);
  await admin.getByTestId('set-password-submit').click();
  await expect(admin.getByTestId('set-password-error')).toHaveText('The two passwords are not the same.');

  await admin.locator('#sp-repeat').fill(fake);
  await admin.getByTestId('set-password-submit').click();
  await expect(admin.getByTestId('confirm-message')).toHaveText(`Set a new password for Anna Keller? Their other sign-ins will end.`);
  await admin.getByTestId('confirm-ok').click();
  await expect(admin.getByTestId('admin-message')).toHaveText('Password set. The other sign-ins of this user have ended.');
  await expect(admin.locator('#sp-password')).toHaveCount(0);
  await expect(admin.locator('body')).not.toContainText(fake);

  await page.goto('/login');
  await signInThroughUi(page, user.email, user.password);
  await expect(page.getByTestId('notice')).toContainText('Email, user name or password is wrong.');
  await signInThroughUi(page, user.email, fake);
  await expect(page).not.toHaveURL(/\/login$/);
  await expect(page.getByText('Choose a new password')).toHaveCount(0);
  expect(await meStatus(page)).toBe(200);

  await expect.poll(() => meStatus(other), { timeout: 200_000, intervals: [2_000, 5_000] }).toBe(401);
  expect(await meStatus(admin)).toBe(200);
  expect(await meStatus(page)).toBe(200);
});

test('admin sets a password: not offered for a system admin', async ({ browser }) => {
  const admin = await adminPage(browser);
  const me = await admin.evaluate(async () => ((await (await fetch('/api/account/me')).json()) as { account: { id: string } }).account.id);

  await admin.goto(`/admin/users/${me}`);

  await expect(admin.getByTestId('group-account')).toBeVisible();
  await expect(admin.getByTestId('set-password')).toHaveCount(0);
});
