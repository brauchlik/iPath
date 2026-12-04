import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';
import { saveGroupRows } from './helpers';

// LIVE2: "My groups" follows membership changes without F5. A person on the page sees a group made for them, and a group they left
// disappear (the stream tells "counts-reset", the client refetches); the person who made a group and added themself sees it when they open
// the page afterwards (the page refetches when it opens, so a missed event cannot leave an old list). Every person and group is
// synthetic, every id comes from an API answer.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

interface Answer<T = unknown> { status: number; body: T }

async function api<T = unknown>(page: Page, method: string, path: string, body?: unknown): Promise<Answer<T>> {
  return page.evaluate(async ({ method, path, body }) => {
    const response = await fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
    return { status: response.status, body: response.status === 204 ? null : await response.json().catch(() => null) };
  }, { method, path, body }) as Promise<Answer<T>>;
}

const tag = () => Date.now().toString(36) + Math.random().toString(36).slice(2, 5);

async function communityId(admin: Page): Promise<string> {
  return (await api<{ id: string }>(admin, 'GET', '/api/registration')).body.id;
}

async function makeGroup(admin: Page, community: string, name: string, membershipMode: 'Own' | 'Inherit'): Promise<string> {
  const made = await api<{ id: string }>(admin, 'POST', `/api/communities/${community}/groups`, { name, membershipMode });
  expect(made.status).toBe(201);
  return made.body.id;
}

const groupRow = (page: Page, groupId: string) => page.locator(`[data-group="${groupId}"]`);

// The stream is open once the page has been up for a moment (the page's own request is not the stream); a short wait keeps the test honest
// about "an event arrives while the page is open".
async function openMyGroups(page: Page) {
  await page.getByTestId('nav-groups').click();
  await expect(page).toHaveURL(/\/my\/groups$/);
  await expect(page.getByRole('heading', { level: 1, name: 'My groups' })).toBeVisible();
  await expect(page.getByTestId('my-groups-table')).toBeVisible();
  await page.waitForTimeout(1500);
}

test('a member on "My groups": a group with their own rows (Own) and the person added to it appear without a reload, and go when they are removed', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'live2a');
  await openMyGroups(member.page);
  const marker = await member.page.evaluate(() => { (window as unknown as { __live2: string }).__live2 = 'same page'; return 'same page'; });

  const name = `Live2 own ${tag()}`;
  const groupId = await makeGroup(admin, await communityId(admin), name, 'Own');
  await expect(groupRow(member.page, groupId)).toHaveCount(0);
  await saveGroupRows(admin, groupId, [{ userId: member.userId, role: 'Member' }]);

  await expect(groupRow(member.page, groupId)).toBeVisible({ timeout: 10_000 });
  await expect(groupRow(member.page, groupId)).toContainText(name);
  expect(await member.page.evaluate(() => (window as unknown as { __live2?: string }).__live2)).toBe(marker);

  const removed = await api(admin, 'PUT', `/api/groups/${groupId}/member-rows`, {
    items: [{ userId: member.userId, role: null, consultant: false, expectedRole: 'Member', expectedConsultant: false }],
  });
  expect(removed.status).toBe(204);
  await expect(groupRow(member.page, groupId)).toHaveCount(0, { timeout: 10_000 });
});

test('a member on "My groups": a group made for the whole community (Inherit, the form\'s default) appears without a reload', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'live2b');
  await openMyGroups(member.page);

  const name = `Live2 inherit ${tag()}`;
  const groupId = await makeGroup(admin, await communityId(admin), name, 'Inherit');

  await expect(groupRow(member.page, groupId)).toBeVisible({ timeout: 10_000 });
  await expect(groupRow(member.page, groupId)).toContainText(name);
});

test('the admin who makes a group and adds themself in the member grid finds it on "My groups" opened afterwards, and on the page that is already open', async ({ browser }) => {
  const admin = await adminPage(browser);
  const me = (await api<{ account: { id: string } }>(admin, 'GET', '/api/account/me')).body.account.id;
  const name = `Live2 self ${tag()}`;
  const groupId = await makeGroup(admin, await communityId(admin), name, 'Own');

  // On "My groups" first: the page is open when the grid is saved from the same tab's other page... so the person goes to the grid and back.
  await openMyGroups(admin);
  await expect(groupRow(admin, groupId)).toHaveCount(0);

  await admin.goto(`/admin/users/${me}/groups`);
  const add = admin.getByTestId('user-groups-add-input');
  await add.fill(name);
  await admin.getByTestId('user-groups-add-option').filter({ hasText: name }).click();
  await admin.getByTestId('mg-add-confirm').click();
  await expect(admin.getByTestId('user-groups-added')).toHaveText(`${name} added.`);

  // Client-side navigation (no reload), as a person clicks through the sidebar.
  await admin.getByTestId('nav-groups').click();
  await expect(admin.getByRole('heading', { level: 1, name: 'My groups' })).toBeVisible();
  await expect(groupRow(admin, groupId)).toBeVisible({ timeout: 10_000 });
});

test('the same person on the group\'s own page: made, joined and opened "My groups" later in the same tab (no stream event needed)', async ({ browser }) => {
  const admin = await adminPage(browser);
  const me = (await api<{ account: { id: string } }>(admin, 'GET', '/api/account/me')).body.account.id;
  const first = `Live2 later ${tag()}`;
  const community = await communityId(admin);

  // The list of this tab was loaded when the shell started; the group is made and joined only through requests, quickly, so the answer of
  // the event may arrive before or after the page reads: the page must show the group either way.
  await admin.goto('/my/groups');
  await expect(admin.getByTestId('my-groups-table')).toBeVisible();
  const groupId = await makeGroup(admin, community, first, 'Own');
  await saveGroupRows(admin, groupId, [{ userId: me, role: 'Member' }]);
  await admin.getByTestId('nav-groups').click();
  await expect(groupRow(admin, groupId)).toBeVisible({ timeout: 10_000 });
});

test('a person added to a community with a group of its own on "My groups": the group appears; removed from the community it goes', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'live2c');
  await openMyGroups(member.page);

  const suffix = tag();
  const created = await api<{ id: string }>(admin, 'POST', '/api/communities', { name: `Live2 Community ${suffix}`, slug: `live2-${suffix}`, description: 'Synthetic.' });
  expect(created.status).toBe(201);
  const community = created.body.id;
  const name = `Live2 community group ${suffix}`;
  const groupId = await makeGroup(admin, community, name, 'Inherit');
  await expect(groupRow(member.page, groupId)).toHaveCount(0);

  const added = await api(admin, 'POST', `/api/communities/${community}/members`, { userId: member.userId });
  expect(added.status).toBe(201);
  await expect(groupRow(member.page, groupId)).toBeVisible({ timeout: 10_000 });

  const removed = await api(admin, 'DELETE', `/api/communities/${community}/members/${member.userId}`);
  expect(removed.status).toBe(204);
  await expect(groupRow(member.page, groupId)).toHaveCount(0, { timeout: 10_000 });
});

test('with the stream down: a group made meanwhile is on "My groups" when the person opens the page (no F5)', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'live2d');
  // No stream reaches this tab (a proxy that buffers, a link that is down): the only way to the new list is the page asking when it opens.
  await member.page.route('**/api/notifications/stream', (route) => route.abort());
  await member.page.reload();
  await expect(member.page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  await member.page.getByTestId('nav-groups').click();
  await expect(member.page.getByTestId('my-groups-table')).toBeVisible();

  const name = `Live2 quiet ${tag()}`;
  const groupId = await makeGroup(admin, await communityId(admin), name, 'Inherit');
  await member.page.getByTestId('nav-home').click();
  await expect(member.page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  await member.page.getByTestId('nav-groups').click();

  await expect(groupRow(member.page, groupId)).toBeVisible({ timeout: 10_000 });
});
