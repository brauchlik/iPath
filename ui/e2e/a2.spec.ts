import { mkdirSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// A2: admin lists. Search and filter sit in the title row, the chips follow the search, the New group form opens on click.
// With IPATH_SCREENS_DIR set (a folder outside the repo) it also writes the pair screenshot against mockup 13. Synthetic people only.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

const dir = process.env.IPATH_SCREENS_DIR;
const mockup = pathToFileURL(resolve(import.meta.dirname, '..', '..', 'docs', 'design', 'mockups', '13-admin-users.html')).href;

const chipCount = async (page: Page, key: string) => Number(await page.getByTestId(`chipcount-${key}`).innerText());

async function sameLine(page: Page, testids: string[]) {
  const centres = [];
  for (const id of testids) {
    const box = await page.getByTestId(id).boundingBox();
    centres.push(box!.y + box!.height / 2);
  }
  expect(Math.max(...centres) - Math.min(...centres)).toBeLessThan(6);
}

test('users: search and community filter in the title row, chip counts follow the search', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'a2a');
  await admin.goto('/admin/users');
  await expect(admin.getByTestId('admin-users-table')).toBeVisible();
  await expect(admin.getByTestId('admin-users-title').locator('..').getByTestId('users-community')).toBeVisible();
  await expect(admin.getByTestId('admin-users-chips').getByTestId('users-community')).toHaveCount(0);
  await sameLine(admin, ['admin-users-title', 'users-community', 'admin-users-search']);

  await expect(admin.getByTestId('chipcount-all')).toBeVisible();
  const all = await chipCount(admin, 'all');
  expect(all).toBeGreaterThan(1);
  if (dir) {
    mkdirSync(dir, { recursive: true });
    const reference = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
    await reference.goto(mockup);
    await reference.waitForTimeout(400);
    await reference.locator('#vlist .card').screenshot({ path: join(dir, 'admin-users-1-mockup.png') });
    await reference.close();
    await admin.waitForTimeout(400);
    await admin.getByTestId('admin-users-grid').screenshot({ path: join(dir, 'admin-users-2-built.png') });
  }

  await admin.getByTestId('admin-users-search').fill(member.userName);
  await expect(admin.getByTestId('admin-users-count')).toHaveText('1');
  await expect(admin.getByTestId('chipcount-all')).toHaveText('1');
  await expect(admin.getByTestId('chipcount-active')).toHaveText('1');
  await expect(admin.getByTestId('chipcount-banned')).toHaveText('0');
  await expect(admin.getByTestId('chip-banned')).toBeVisible();
  await expect(admin.getByTestId('chipcount-admin')).toHaveText('0');

  await admin.getByTestId('chip-banned').click();
  await expect(admin.getByTestId('admin-users-empty')).toBeVisible();
  await expect(admin.getByTestId('chipcount-all')).toHaveText('1');
  await admin.getByTestId('chip-all').click();

  await admin.getByTestId('admin-users-search').fill('');
  await expect(admin.getByTestId('admin-users-count')).not.toHaveText('1');
  await expect.poll(async () => (await chipCount(admin, 'all')) - Number(await admin.getByTestId('admin-users-count').innerText())).toBe(0);

  const options = await admin.getByTestId('users-community').locator('option').all();
  expect(options.length).toBeGreaterThan(1);
  await admin.getByTestId('users-community').selectOption({ index: 1 });
  await expect(admin.getByTestId('admin-users-table')).toBeVisible();
  await expect.poll(async () => (await chipCount(admin, 'all')) - Number(await admin.getByTestId('admin-users-count').innerText())).toBe(0);
});

test('groups: search, community filter and New group on one line, New group opens the new-group page, creating works', async ({ browser }) => {
  const admin = await adminPage(browser);
  await admin.goto('/admin/groups');
  await expect(admin.getByTestId('admin-groups-table')).toBeVisible();
  await sameLine(admin, ['groups-community', 'admin-groups-search', 'new-group']);
  // REVIEW2 (R9): the community filter is carried to the new-group page and chosen there.
  await admin.getByTestId('groups-community').selectOption({ index: 1 });
  const chosen = await admin.getByTestId('groups-community').inputValue();
  await admin.getByTestId('new-group').click();
  await expect(admin.getByTestId('new-group-form')).toBeVisible();
  await expect(admin.getByTestId('new-group-community')).toHaveValue(chosen);
  const name = `A2 group ${Date.now().toString(36)}`;
  await admin.getByTestId('new-group-name').fill(name);
  await admin.getByTestId('new-group-create').click();
  await expect(admin.getByTestId('admin-group-title')).toHaveText(name);
  await admin.goto('/admin/groups');
  await admin.getByTestId('admin-groups-search').fill(name);
  await expect(admin.getByTestId('admin-groups-table').getByRole('link', { name })).toBeVisible();
  if (dir) await admin.getByTestId('admin-groups-grid').screenshot({ path: join(dir, 'admin-groups-built.png') });
});

test('communities and questionnaires: the title row still looks right', async ({ browser }) => {
  const admin = await adminPage(browser);
  await admin.goto('/admin/communities');
  await expect(admin.getByTestId('admin-communities-table')).toBeVisible();
  await sameLine(admin, ['admin-communities-title', 'admin-communities-search']);
  await admin.goto('/admin/questionnaires');
  await expect(admin.getByTestId('admin-questionnaires-count')).toBeVisible();
  await sameLine(admin, ['admin-questionnaires-title', 'questionnaires-usage', 'admin-questionnaires-search', 'new-questionnaire']);
  if (dir) await admin.getByTestId('admin-questionnaires-grid').screenshot({ path: join(dir, 'admin-questionnaires-built.png') });
});
