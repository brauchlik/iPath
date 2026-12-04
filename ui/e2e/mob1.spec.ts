import { expect, request as apiRequest, test } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';
import { e2e } from './ports.mjs';

// MOB1, "My devices": the account menu link, "Pair a device" (QR, server address, the code in plain view, a countdown), the app pairing
// with the code (no cookie, the app's origin: a request context of its own), the list, and Remove after a confirmation, which ends the token.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

test('pair a device, see it listed, remove it after a confirmation', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'mob1');
  const page = member.page;

  await page.goto('/profile');
  await page.getByRole('button', { name: 'Account menu' }).click();
  await page.getByTestId('menu-devices').click();
  await expect(page.getByRole('heading', { level: 1, name: 'My devices' })).toBeVisible();
  await expect(page.getByTestId('devices-empty')).toBeVisible();

  const created = page.waitForResponse((r) => r.url().endsWith('/api/devices/pairing-codes') && r.request().method() === 'POST');
  await page.getByTestId('devices-pair').click();
  expect((await created).headers()['cache-control']).toContain('no-store');
  const card = page.getByTestId('pairing-card');
  await expect(card.getByTestId('pairing-qr')).toBeVisible();
  await expect(card.getByTestId('pairing-server')).toHaveText(/^https?:\/\/\S+$/);
  await expect(card.getByTestId('pairing-countdown')).toHaveText(/^Expires in [0-4]:\d\d$/);
  const code = (await card.getByTestId('pairing-code').innerText()).replaceAll(' ', '');
  expect(code).toMatch(/^[A-HJ-NP-Z2-9]{8}$/);
  expect(page.url()).not.toContain(code);

  // The phone: no cookie, the app's origin.
  const app = await apiRequest.newContext({ baseURL: e2e.uiUrl, extraHTTPHeaders: { Origin: 'https://localhost' } });
  const paired = await app.post('/api/devices/pair', { data: { code, deviceName: 'E2E phone' } });
  expect(paired.status()).toBe(200);
  const { token } = (await paired.json()) as { token: string };
  expect((await app.post('/api/devices/pair', { data: { code, deviceName: 'Again' } })).status()).toBe(400);
  const asDevice = await apiRequest.newContext({ baseURL: e2e.uiUrl, extraHTTPHeaders: { Authorization: `Bearer ${token}` } });
  expect((await asDevice.get('/api/devices/self')).status()).toBe(200);
  expect((await asDevice.get('/api/account/me')).status(), 'the read-only identity is marked for devices').toBe(200);
  expect((await asDevice.get('/api/devices')).status(), 'a device may not list devices').toBe(403);

  // The page notices the new device, drops the code and lists it.
  await expect(page.getByTestId('pairing-done')).toHaveText('“E2E phone” is paired.');
  await expect(card).toBeHidden();
  const row = page.getByTestId('devices-list').locator('li');
  await expect(row).toHaveCount(1);
  await expect(row).toContainText('E2E phone');
  await expect(row).toContainText('last used');

  // Remove: asked first; "Cancel" keeps it, the confirmation removes it, and the token is dead at once.
  await row.getByTestId('device-remove').click();
  await expect(page.getByTestId('confirm-message')).toContainText('E2E phone');
  await page.getByTestId('confirm-cancel').click();
  await expect(row).toHaveCount(1);
  await row.getByTestId('device-remove').click();
  await page.getByTestId('confirm-ok').click();
  await expect(page.getByTestId('devices-empty')).toBeVisible();
  expect((await asDevice.get('/api/devices/self')).status()).toBe(401);

  await app.dispose();
  await asDevice.dispose();
});
