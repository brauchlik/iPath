import { expect, request as apiRequest, test } from '@playwright/test';
import { adminPage } from './d1Helpers';
import { e2e } from './ports.mjs';
import { enableTwoFactor } from './twoFactor';

// TOKEN1, API tokens: Admin › System › API tokens. Create a token with two scopes; the show-once dialog holds the secret, copy works and Esc does not close
// it; after "I have stored it" the secret is nowhere in the page and the list shows the display prefix only; the token calls the API with no cookie
// (a request context of its own), "Last used" changes; Revoke asks first and ends the token at once.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

test('create a token, see the secret once, use it without a cookie, revoke it', async ({ browser, browserName }) => {
  const admin = await adminPage(browser);
  // ADMIN2FA2: the create dialog opens only for an admin with two-factor on.
  await enableTwoFactor(admin);
  // Only Chromium has clipboard permissions to grant; Firefox allows a copy that a click starts.
  if (browserName === 'chromium') await admin.context().grantPermissions(['clipboard-read', 'clipboard-write']);
  await admin.goto('/admin/system/tokens');
  await expect(admin.getByRole('tab', { name: 'API tokens' })).toBeVisible();
  await admin.getByTestId('tokens-create').click();
  await admin.getByTestId('token-name').fill('E2E upload script');
  await admin.getByTestId('scope-questionnaires:write').check();
  await expect(admin.getByTestId('scope-questionnaires:read'), 'ticking write ticks read').toBeChecked();
  await admin.getByTestId('token-expiry').selectOption('none');
  await expect(admin.getByTestId('expiry-warning')).toBeVisible();
  await admin.getByTestId('token-expiry').selectOption('90');
  await admin.getByTestId('token-submit').click();

  // Shown once.
  const secret = admin.getByTestId('token-secret');
  await expect(secret).toBeVisible();
  const token = await secret.inputValue();
  expect(token).toMatch(/^ipt_[A-Za-z0-9_-]{43}$/);
  await admin.getByTestId('token-copy').click();
  await expect(admin.getByTestId('token-copy')).toHaveText('Copied');
  if (browserName === 'chromium') {
    expect(await admin.evaluate(() => navigator.clipboard.readText())).toBe(token);
  }

  await admin.keyboard.press('Escape');
  await expect(secret, 'Esc does not close the show-once dialog').toBeVisible();
  await admin.getByTestId('token-stored').click();
  await expect(secret).toHaveCount(0);
  expect(await admin.content(), 'the secret is not in the page any more').not.toContain(token);

  const row = admin.getByTestId('token-row').filter({ hasText: 'E2E upload script' });
  await expect(row).toHaveCount(1);
  await expect(row.getByTestId('token-prefix')).toHaveText(`${token.slice(0, 12)}…`);
  // REVIEW2: the table shows the count; the scopes are the tooltip and open under the count on a click.
  await expect(row.getByTestId('token-scope-count')).toHaveText('scopes: 2');
  await expect(row.getByTestId('token-scope-count')).toHaveAttribute('title', /Questionnaires: Read[^]*Questionnaires: Write/);
  await row.getByTestId('token-scope-count').click();
  await expect(row.getByTestId('token-scope-list')).toContainText('Questionnaires: Write');
  await expect(row.getByTestId('token-last-used')).toHaveText('never');
  await expect(row.getByTestId('token-state')).toHaveText('Active');

  // The script: no cookie, only the token.
  const script = await apiRequest.newContext({ baseURL: e2e.uiUrl, extraHTTPHeaders: { Authorization: `Bearer ${token}` } });
  const listed = await script.get('/api/admin/questionnaires');
  expect(listed.status()).toBe(200);
  expect((await script.get('/api/admin/settings')).status(), 'a scope-less endpoint is not for tokens').toBe(403);
  await admin.reload();
  await expect(admin.getByTestId('token-row').filter({ hasText: 'E2E upload script' }).getByTestId('token-last-used')).toHaveText('within 5 min');

  // Revoke: asked first; Cancel keeps it, the confirmation ends it at once.
  await admin.getByTestId('token-row').filter({ hasText: 'E2E upload script' }).getByTestId('token-revoke').click();
  await expect(admin.getByTestId('confirm-message')).toContainText('E2E upload script');
  await admin.getByTestId('confirm-cancel').click();
  expect((await script.get('/api/admin/questionnaires')).status()).toBe(200);
  await admin.getByTestId('token-row').filter({ hasText: 'E2E upload script' }).getByTestId('token-revoke').click();
  await admin.getByTestId('confirm-ok').click();
  await expect(admin.getByTestId('token-row').filter({ hasText: 'E2E upload script' })).toHaveCount(0);
  expect((await script.get('/api/admin/questionnaires')).status()).toBe(401);
  await admin.getByTestId('tokens-show-revoked').check();
  await expect(admin.getByTestId('token-row').filter({ hasText: 'E2E upload script' }).getByTestId('token-state')).toHaveText('Revoked');

  await script.dispose();
});
