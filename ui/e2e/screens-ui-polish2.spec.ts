import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, request as apiRequest, test, type Page } from '@playwright/test';
import { adminPage, newGroup, newMember } from './d1Helpers';
import { e2e } from './ports.mjs';

// UI-POLISH2 screenshots for the design review, not a test: runs only with IPATH_SCREENS_DIR set (a folder outside the repo). Synthetic content only.
// IPATH_SCREENS_DIR=... npx playwright test screens-ui-polish2 --project=chromium --no-deps
const dir = process.env.IPATH_SCREENS_DIR;
const viewports = [{ width: 1280, height: 800 }, { width: 390, height: 844 }];
const schemes = ['light', 'dark'] as const;

test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'en-GB' });
test.setTimeout(6 * 60_000);

async function hold(page: Page, matches: (url: URL) => boolean) {
  let release!: () => void;
  const gate = new Promise<void>((resolve) => { release = resolve; });
  await page.route('**/api/**', async (route) => {
    if (matches(new URL(route.request().url()))) await gate;
    await route.fallback();
  });
  return release;
}

async function shoot(page: Page, name: string, prepare: () => Promise<void>) {
  mkdirSync(dir!, { recursive: true });
  for (const scheme of schemes) {
    await page.emulateMedia({ colorScheme: scheme });
    for (const viewport of viewports) {
      await page.setViewportSize(viewport);
      await prepare();
      await page.waitForTimeout(500);
      await page.screenshot({ path: join(dir!, `${name}-${scheme}-${viewport.width}.png`) });
    }
  }
}

test('loading states', async ({ browser }) => {
  const admin = await adminPage(browser);
  await newGroup(admin, `UP2 shot ${Date.now().toString(36)}`);
  const release = await hold(admin, (url) => url.pathname === '/api/admin/groups');
  await shoot(admin, 'table-first-load', async () => {
    await admin.goto('/admin/groups');
    await expect(admin.getByTestId('admin-groups-busy-skeleton')).toBeVisible();
  });
  release();
  await admin.unroute('**/api/**');
  await admin.goto('/admin/groups');
  await expect(admin.getByTestId('admin-groups-table').locator('tbody tr').first()).toBeVisible();
  await shoot(admin, 'table-loaded', async () => { await expect(admin.getByTestId('admin-groups-busy-line')).toHaveCount(0); });
  const again = await hold(admin, (url) => url.pathname === '/api/admin/groups');
  await admin.getByTestId('admin-groups-search').fill('UP2');
  await shoot(admin, 'table-reload', async () => { await expect(admin.getByTestId('admin-groups-busy-line')).toBeVisible(); });
  again();
  await admin.unroute('**/api/**');

  const member = await newMember(browser, admin, 'up2shot');
  const page = member.page;
  const list = await hold(page, (url) => url.pathname === '/api/cases');
  await shoot(page, 'caselist-first-load', async () => {
    await page.goto('/my/new-cases');
    await expect(page.getByTestId('case-list-loading')).toBeVisible();
  });
  list();
  await page.unroute('**/api/**');
  await page.goto('/my/new-cases');
  await expect(page.getByTestId('case-list').locator('[data-case]').first()).toBeVisible();
  await shoot(page, 'caselist-loaded', async () => { await expect(page.getByTestId('case-list')).toBeVisible(); });
  const groups = (await (await page.request.get('/api/groups')).json()) as { id: string }[];
  await shoot(page, 'caselist-group-accession-site', async () => {
    await page.goto(`/groups/${groups[0]!.id}`);
    await expect(page.getByTestId('case-list').locator('[data-case]').first()).toBeVisible();
  });
});

test('save bar: membership grid, settings, profile, members dialog', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'up2bar');
  const prefix = `UP2 bar ${Date.now().toString(36)}`;
  const community = ((await (await admin.request.get('/api/registration')).json()) as { id: string }).id;
  const ids: string[] = [];
  for (let i = 1; i <= 30; i++) {
    const made = await admin.request.post(`/api/communities/${community}/groups`, { data: { name: `${prefix} ${String(i).padStart(2, '0')}`, membershipMode: 'Own' } });
    ids.push(((await made.json()) as { id: string }).id);
  }
  const put = await admin.request.put(`/api/admin/users/${target.userId}/group-memberships`, { data: { items: ids.map((groupId) => ({ groupId, role: 'Member', consultant: false, banReason: null })) } });
  expect(put.status()).toBe(204);

  await shoot(admin, 'savebar-membership-grid', async () => {
    await admin.goto(`/admin/users/${target.userId}/groups`);
    await admin.getByTestId('user-groups-table').locator('tbody tr').nth(2).getByTestId('role-Moderator').check();
    await admin.getByTestId('user-groups-table').locator('tbody tr').nth(3).getByTestId('role-Moderator').check();
    await admin.mouse.wheel(0, 400);
    await expect(admin.getByTestId('savebar')).toBeVisible();
  });

  const group = await newGroup(admin, `${prefix} settings`);
  await shoot(admin, 'savebar-group-settings', async () => {
    await admin.goto(`/admin/groups/${group}`);
    await admin.locator('#set-name').fill(`${prefix} renamed`);
    await expect(admin.getByTestId('savebar')).toBeVisible();
  });

  await shoot(admin, 'savebar-profile', async () => {
    await admin.goto('/profile');
    const first = admin.locator('#pp-first');
    await first.fill(`Synthetic ${Date.now().toString(36)}`);
    await expect(admin.getByTestId('savebar')).toBeVisible();
  });

  await shoot(admin, 'savebar-members-dialog', async () => {
    await admin.goto(`/groups/${group}`);
    await admin.getByTestId('block-actions').locator('[data-action="members"]').click();
    const dialog = admin.locator('dialog.mdialog');
    await dialog.getByTestId('group-members-add-input').fill(target.userName);
    await dialog.getByTestId('group-members-add-option').filter({ hasText: target.userName }).click();
    await dialog.getByTestId('mg-add-confirm').click();
    await dialog.locator('tr').filter({ hasText: target.userName }).getByTestId('role-Moderator').check();
    await expect(dialog.getByTestId('savebar')).toBeVisible();
  });
});

test('my devices', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'up2dev');
  const page = member.page;
  await page.goto('/account/devices');
  await page.getByTestId('devices-pair').click();
  const code = (await page.getByTestId('pairing-code').innerText()).replaceAll(' ', '');
  const app = await apiRequest.newContext({ baseURL: e2e.uiUrl, extraHTTPHeaders: { Origin: 'https://localhost' } });
  expect((await app.post('/api/devices/pair', { data: { code, deviceName: 'iPath app on Android' } })).status()).toBe(200);
  await app.dispose();
  await expect(page.getByTestId('pairing-done')).toBeVisible();
  await shoot(page, 'my-devices', async () => { await expect(page.getByTestId('devices-list')).toBeVisible(); });
  await page.getByTestId('devices-pair').click();
  await expect(page.getByTestId('pairing-card')).toBeVisible();
  await shoot(page, 'my-devices-pairing', async () => { await expect(page.getByTestId('pairing-card')).toBeVisible(); });
});
