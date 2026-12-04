import { mkdirSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// Mockup 14 pair screenshots (mockup from file://, built page next to it), not a test: runs only with IPATH_SCREENS_DIR set (a
// folder outside the repo). All people and groups are synthetic.
// npx playwright test screens-m1 --project=chromium   (with IPATH_SCREENS_DIR=...)
const dir = process.env.IPATH_SCREENS_DIR;
test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(5 * 60_000);

async function api(page: Page, method: string, path: string, body?: unknown) {
  return page.evaluate(async ({ method, path, body }) => {
    const response = await fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
    return { status: response.status, body: response.status === 204 ? null : await response.json().catch(() => null) };
  }, { method, path, body });
}

const mockup = pathToFileURL(resolve(import.meta.dirname, '..', '..', 'docs', 'design', 'mockups', '14-membership-grid.html')).href;

test('mockup 14 pair screenshots', async ({ browser }) => {
  mkdirSync(dir as string, { recursive: true });
  const admin = await adminPage(browser);
  const people = [];
  for (const tag of ['shota', 'shotb', 'shotc', 'shotd', 'shote']) people.push(await newMember(browser, admin, tag));
  const community = ((await api(admin, 'GET', '/api/registration')).body as { id: string }).id;
  const stamp = Date.now().toString(36);
  const group = async (name: string, mode: 'Own' | 'Inherit') =>
    ((await api(admin, 'POST', `/api/communities/${community}/groups`, { name: `${name} ${stamp}`, membershipMode: mode })).body as { id: string }).id;

  const [target, second, third, fourth, fifth] = people;
  const profile = { firstName: 'Anna', familyName: 'Keller', initials: null, specialisation: null, organisation: 'Example Hospital', phone: null, street: null, postalCode: null, city: null, country: null, title: null, isConsultant: true };
  expect((await api(admin, 'PUT', `/api/users/${target!.userId}/profile`, profile)).status).toBe(200);

  const bone = await group('AG Bone tumours', 'Own');
  const sarcoma = await group('Working group of sarcomas', 'Own');
  const samples = await group('Sample consultations', 'Inherit');
  const board = await group('Tumour board', 'Own');
  const spam = await group('Spam trap', 'Own');
  expect((await api(admin, 'PUT', `/api/admin/users/${target!.userId}/group-memberships`, {
    items: [
      { groupId: bone, role: 'Moderator', consultant: false },
      { groupId: sarcoma, role: 'Member', consultant: true },
      { groupId: board, role: 'Member', consultant: false },
      { groupId: samples, role: 'Moderator', consultant: false },
      { groupId: spam, role: 'Banned', consultant: false, banReason: 'Repeated advertising (synthetic).' },
    ],
  })).status).toBe(204);
  expect((await api(admin, 'PUT', `/api/groups/${bone}/member-rows`, {
    items: [
      { userId: second!.userId, role: 'Moderator', consultant: false },
      { userId: third!.userId, role: 'Member', consultant: false },
      { userId: fourth!.userId, role: 'Member', consultant: false },
      { userId: fifth!.userId, role: 'Banned', consultant: false, banReason: 'Harassed another member (synthetic).' },
    ],
  })).status).toBe(204);

  const snap = async (page: Page, name: string, selector: string) => {
    await page.waitForTimeout(400);
    await page.locator(selector).first().screenshot({ path: join(dir as string, `${name}.png`) });
  };
  const both = async (view: string, name: string, open: () => Promise<void>, built: string) => {
    const reference = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
    await reference.goto(mockup);
    await reference.locator(`[data-v="${view}"]`).click();
    await snap(reference, `${name}-1-mockup`, '.stage');
    await reference.close();
    await open();
    await snap(admin, `${name}-2-built`, built);
  };

  await both('ug', 'user-groups', async () => {
    await admin.goto(`/admin/users/${target!.userId}/groups`);
    await expect(admin.getByTestId('user-groups-table')).toBeVisible();
    await expect(admin.getByTestId('user-groups-count')).toHaveText('5');
  }, 'main');
  await both('gm', 'group-members', async () => {
    await admin.goto(`/admin/groups/${bone}`);
    await admin.getByTestId('tab-members').click();
    await expect(admin.getByTestId('group-members-count')).toHaveText('5');
  }, 'main');
  await both('uc', 'user-communities', async () => {
    await admin.goto(`/admin/users/${target!.userId}/communities`);
    await expect(admin.getByTestId('user-communities-table')).toBeVisible();
  }, 'main');
  await both('cm', 'community-members', async () => {
    await admin.goto(`/admin/communities/${community}`);
    await admin.getByTestId('tab-members').click();
    await expect(admin.getByTestId('community-members-table')).toBeVisible();
  }, 'main');

  await admin.goto(`/admin/groups/${bone}`);
  await admin.getByTestId('tab-members').click();
  await admin.locator('tr').filter({ hasText: third!.userName }).getByTestId('role-Moderator').check();
  await admin.locator('tr').filter({ hasText: fourth!.userName }).getByTestId('role-Banned').check();
  await admin.getByTestId('group-members-add-input').fill('anna');
  await expect(admin.getByTestId('group-members-add-option').first()).toBeVisible();
  await snap(admin, 'group-members-3-pending-and-add', 'main');
});
