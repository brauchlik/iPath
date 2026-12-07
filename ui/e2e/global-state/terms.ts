import { expect, test } from '@playwright/test';
import { seededAdmin, syntheticUser } from '../helpers';

// Publishes new general terms, so it runs as its own project after the others (playwright.config.ts): a registration
// running at the same time would otherwise send the old version.
test.use({ locale: 'en-GB' });

test('register: terms changed meanwhile, the page reloads them, asks again, and the second try goes through', async ({ page, browser }) => {
  const user = syntheticUser('to');
  await page.goto('/account/register');
  await page.getByLabel('First name').fill(user.firstName);
  await page.getByLabel('Family name').fill(user.familyName);
  await page.getByLabel('Email').fill(user.email);
  await page.getByLabel('User name').fill(user.userName);
  await page.getByLabel('Password', { exact: true }).fill(user.password);
  await page.getByLabel('Confirm password').fill(user.password);
  await page.getByLabel('I accept the terms of use and the community rules').check();

  const newText = `General terms, revised ${Date.now()} (synthetic test text)`;
  const admin = await browser.newContext();
  const adminPage = await admin.newPage();
  await adminPage.goto('/');
  const published = await adminPage.evaluate(async ({ email, password, text }) => {
    const json = { 'Content-Type': 'application/json' };
    await fetch('/api/account/login', { method: 'POST', headers: json, body: JSON.stringify({ identifier: email, password }) });
    return (await fetch('/api/terms', { method: 'PUT', headers: json, body: JSON.stringify({ text }) })).status;
  }, { ...seededAdmin(), text: newText });
  expect(published).toBe(201);
  await admin.close();

  await page.getByRole('button', { name: 'Create account' }).click();

  await expect(page.getByTestId('notice')).toHaveText('The terms have just changed. Please read them again and accept them.');
  await expect(page.getByTestId('notice')).toBeFocused();
  await expect(page.getByLabel('I accept the terms of use and the community rules')).not.toBeChecked();
  await expect(page.getByTestId('general-terms')).toHaveAttribute('open', '');
  await expect(page.getByTestId('general-terms').locator('.tbody')).toHaveText(newText);

  await page.getByLabel('I accept the terms of use and the community rules').check();
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page).toHaveURL(/\/account\/check-mail$/);
});
