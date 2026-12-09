import { expect, test, type Browser, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';
import { createConfirmedUser, signInThroughUi } from './helpers';
import { e2e } from './ports.mjs';

// MOBILE-UI3: the second phone round (390 px: Chromium with phone emulation: touch, coarse pointer, 2x). Every person, community and
// group is synthetic and made through the API; every id comes from an API answer.
test.use({ locale: 'en-GB' });
test.setTimeout(4 * 60_000);

interface Answer<T = unknown> { status: number; body: T }

async function api<T = unknown>(page: Page, method: string, path: string, body?: unknown): Promise<Answer<T>> {
  return page.evaluate(async ({ method, path, body }) => {
    const response = await fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
    return { status: response.status, body: response.status === 204 ? null : await response.json().catch(() => null) };
  }, { method, path, body }) as Promise<Answer<T>>;
}

const tag = () => Date.now().toString(36) + Math.random().toString(36).slice(2, 5);

async function phone(browser: Browser, source: Page, width = 390, height = 844): Promise<Page> {
  const context = await browser.newContext({
    baseURL: e2e.uiUrl, locale: 'en-GB', storageState: await source.context().storageState(),
    viewport: { width, height }, deviceScaleFactor: 2, isMobile: true, hasTouch: true,
  });
  return context.newPage();
}

const noSidewaysScroll = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth === document.documentElement.clientWidth);

test('home: a community row opens My groups of that community', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'mui3h');
  const run = tag();
  const created = await api<{ id: string }>(admin, 'POST', '/api/communities', { name: `Mui3 Community ${run}`, slug: `mui3-${run}`, description: 'Synthetic.' });
  expect(created.status).toBe(201);
  const other = created.body.id;
  const home = (await api<{ id: string }>(admin, 'GET', '/api/registration')).body.id;
  expect((await api(admin, 'POST', `/api/communities/${other}/members`, { userId: member.userId })).status).toBe(201);
  const ownName = `Mui3 other group ${run}`;
  const homeName = `Mui3 home group ${run}`;
  expect((await api(admin, 'POST', `/api/communities/${other}/groups`, { name: ownName, membershipMode: 'Inherit' })).status).toBe(201);
  expect((await api(admin, 'POST', `/api/communities/${home}/groups`, { name: homeName, membershipMode: 'Inherit' })).status).toBe(201);

  const page = await phone(browser, member.page);
  await page.goto('/');
  const row = page.getByTestId('communities').locator(`a[data-community="${other}"]`);
  await expect(row).toBeVisible();
  // The whole row is the target: 44 px high, the role badge stays, a chevron sits on the right.
  const box = (await row.boundingBox())!;
  expect(box.height).toBeGreaterThanOrEqual(44);
  await expect(row.locator('.pill')).toHaveText('Member');
  await expect(row.locator('svg.chev')).toHaveCount(1);
  await row.tap();
  await expect(page).toHaveURL(new RegExp(`/my/groups\\?community=${other}$`));
  const table = page.getByTestId('my-groups-table');
  await expect(table.getByRole('link', { name: ownName })).toBeVisible();
  await expect(table.getByRole('link', { name: homeName })).toHaveCount(0);
  await expect(page.getByTestId('groups-community-filter')).toContainText(`Mui3 Community ${run}`);
  expect(await noSidewaysScroll(page)).toBe(true);
  // Back to all groups: the key leaves the address.
  await page.getByTestId('groups-community-clear').tap();
  await expect(table.getByRole('link', { name: homeName })).toBeVisible();
  await expect(table.getByRole('link', { name: ownName })).toBeVisible();
  expect(new URL(page.url()).search).toBe('');

  // A community the person is not in: an empty list with a word, not a broken page.
  await page.goto(`/my/groups?community=${home.replace(/.$/, (c) => (c === '0' ? '1' : '0'))}`);
  await expect(page.getByTestId('groups-community-empty')).toBeVisible();
  await page.context().close();
});

test('home: a pending application is shown as "Waiting" and is not a link', async ({ browser }) => {
  const context = await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
  const page = await context.newPage();
  const user = await createConfirmedUser(page, 'mui3w');
  await page.goto('/login');
  await signInThroughUi(page, user.email, user.password);
  const list = page.getByTestId('communities');
  await expect(list).toContainText('Waiting');
  await expect(list.getByRole('link')).toHaveCount(0);
  await context.close();
});

// ---------------------------------------------------------------- block 2: the admin grids on a phone

async function adminPhone(browser: Browser, width = 390, height = 844): Promise<{ admin: Page; page: Page }> {
  const admin = await adminPage(browser);
  return { admin, page: await phone(browser, admin, width, height) };
}

test('users grid at 390 px: one name cell and a status chip, no pager, the next pages load as the end comes into view, a row tap opens the user', async ({ browser }) => {
  const { admin, page } = await adminPhone(browser);
  // Enough users for several pages of four (the seeded ones and these three).
  for (const tagName of ['mui3a', 'mui3b', 'mui3c']) await (await newMember(browser, admin, tagName)).page.context().close();

  const requested: number[] = [];
  page.on('request', (request) => {
    if (new URL(request.url()).pathname === '/api/admin/users/search') requested.push((request.postDataJSON() as { page: number }).page);
  });
  await page.goto('/admin/users?ps=4');
  const grid = page.getByTestId('admin-users-grid');
  await expect(grid.locator('tbody tr')).not.toHaveCount(0);
  // Under 600 px: name (with the e-mail) and status; no user name, institution or groups column; no pager and no page-size select.
  await expect(grid.getByRole('columnheader')).toHaveText(['Name', 'Status']);
  await expect(grid.getByRole('columnheader', { name: 'User name' })).toHaveCount(0);
  await expect(grid.getByRole('columnheader', { name: 'Institution' })).toHaveCount(0);
  await expect(page.getByTestId('admin-users-pager')).toHaveCount(0);
  await expect(page.getByLabel('Per page')).toHaveCount(0);
  const shown = page.getByTestId('admin-users-shown');
  await expect(shown).toBeVisible();
  // (Other specs add users while this one runs, so the total is read again with every look.)
  expect(Number((await page.getByTestId('admin-users-count').innerText()).trim())).toBeGreaterThanOrEqual(5);
  // The end of the list comes into view: page 2, 3 ... are asked for (the first request is page 1) until every user is shown.
  // (On a database that other specs have filled the list is long: scroll to the end again and again.)
  await expect(async () => {
    await page.getByTestId('admin-users-more').scrollIntoViewIfNeeded();
    await expect(shown).toHaveText(/^(\d+) of \1$/, { timeout: 2_000 });
  }).toPass({ timeout: 150_000 });
  const total = Number((await shown.innerText()).split(' of ')[0]);
  expect(requested[0]).toBe(1);
  expect(Math.max(...requested)).toBeGreaterThanOrEqual(3);
  // Every page once, and no row twice.
  expect(new Set(requested).size).toBe(requested.length);
  const ids = await grid.locator('tbody tr').evaluateAll((rows) => rows.map((r) => r.querySelector('a')?.getAttribute('href')));
  expect(new Set(ids).size).toBe(ids.length);
  expect(ids.length).toBeGreaterThanOrEqual(total);
  expect(await noSidewaysScroll(page)).toBe(true);

  // A new sort starts again at the top with page 1.
  requested.length = 0;
  await grid.getByRole('columnheader', { name: 'Status' }).tap();
  await expect.poll(() => requested.length).toBeGreaterThan(0);
  expect(requested[0]).toBe(1);

  // The whole row is the target: a tap on the status chip (not on the link) opens the user.
  await page.goto('/admin/users?ps=2');
  const first = grid.locator('tbody tr').first();
  const href = await first.locator('a').first().getAttribute('href');
  expect(href).toMatch(/^\/admin\/users\//);
  await first.locator('td:visible').last().tap();
  await expect(page).toHaveURL(new RegExp(`${href}$`));
  await page.context().close();
});

test('users grid at 360 px: no sideways scroll; the filter bar is stacked at the full width', async ({ browser }) => {
  const { page } = await adminPhone(browser, 360, 740);
  await page.goto('/admin/users');
  await expect(page.getByTestId('admin-users-grid').locator('tbody tr').first()).toBeVisible();
  expect(await noSidewaysScroll(page)).toBe(true);
  const search = (await page.getByTestId('admin-users-search').locator('xpath=ancestor::label').boundingBox())!;
  const community = (await page.getByTestId('users-community').boundingBox())!;
  const card = (await page.getByTestId('admin-users-grid').boundingBox())!;
  expect(search.width).toBeGreaterThan(card.width - 40);
  expect(community.width).toBeGreaterThan(card.width - 40);
  expect(community.y).toBeGreaterThan(search.y + search.height - 1);
  await page.context().close();
});

test('the other admin grids at 390 px: no sideways scroll, the primary cell carries the second line, the columns come back on a desktop', async ({ browser }) => {
  const { page } = await adminPhone(browser);
  for (const [path, grid] of [
    ['/admin/groups', 'admin-groups-grid'], ['/admin/communities', 'admin-communities-grid'], ['/admin/questionnaires', 'admin-questionnaires-grid'],
    ['/admin/feedback', 'admin-feedback-grid'], ['/admin/system/events', 'system-events-grid'], ['/admin/email/log', 'mail-log-grid'], ['/admin/content/news', 'content-news-grid'],
  ] as const) {
    await page.goto(path);
    await expect(page.getByTestId(grid)).toBeVisible();
    await expect(page.getByTestId(grid).locator('tbody tr, [data-testid$="-empty"]').first()).toBeVisible({ timeout: 30_000 });
    expect(await noSidewaysScroll(page), path).toBe(true);
  }

  await page.goto('/admin/groups');
  const groups = page.getByTestId('admin-groups-grid');
  await expect(groups.getByRole('columnheader')).toHaveText(['Name']);
  await expect(groups.locator('tbody tr').first().locator('.pline')).toBeVisible();
  await page.goto('/admin/communities');
  await expect(page.getByTestId('admin-communities-grid').getByRole('columnheader')).toHaveText(['Name']);
  // A tap on the row away from the link opens the community.
  const row = page.getByTestId('admin-communities-grid').locator('tbody tr').first();
  const box = (await row.boundingBox())!;
  await row.tap({ position: { x: box.width - 12, y: box.height / 2 } });
  await expect(page).toHaveURL(/\/admin\/communities\/[^/]+$/);
  await page.context().close();

  // The same grid at 1280 px: every column, the pager, the page-size select; the row is a target there too.
  const desktop = await (await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', storageState: await (await adminPage(browser)).context().storageState(), viewport: { width: 1280, height: 900 } })).newPage();
  await desktop.goto('/admin/users');
  const grid = desktop.getByTestId('admin-users-grid');
  await expect(grid.getByRole('columnheader')).toHaveText(['Name', 'User name', 'Institution', 'Status', 'Groups']);
  await expect(desktop.getByTestId('admin-users-pager')).toBeVisible();
  await expect(grid.locator('.pline').first()).toBeHidden();
  const link = grid.locator('tbody tr').first().locator('a').first();
  const to = await link.getAttribute('href');
  await grid.locator('tbody tr').first().locator('td').nth(3).click();
  await expect(desktop).toHaveURL(new RegExp(`${to}$`));
  await desktop.context().close();
});

// ---------------------------------------------------------------- block 3: the cheap open items of MOBILE-UI2

test('group page and case page at 390 px: search on its own row, "Mark all as read" has its label, the group name sits above the case title', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'mui3g');
  const run = tag();
  const groupName = `Mui3 group with a long name for the title bar of the case page ${run}`;
  const made = await api<{ id: string }>(admin, 'POST', `/api/communities/${(await api<{ id: string }>(admin, 'GET', '/api/registration')).body.id}/groups`, { name: groupName, membershipMode: 'Inherit' });
  expect(made.status).toBe(201);
  const started = await api<{ id: string; version: number }>(member.page, 'POST', `/api/groups/${made.body.id}/cases`, { title: 'Synthetic skin biopsy' });
  expect((await api(member.page, 'POST', `/api/cases/${started.body.id}/publish`, { version: started.body.version })).status).toBe(200);

  const page = await phone(browser, member.page);
  await page.goto(`/groups/${made.body.id}`);
  // UIMOB1: on a phone the search field and the filter panel (chips, Mark all as read) sit behind two icons.
  await page.getByTestId('case-search-toggle').click();
  const search = page.getByTestId('case-search').locator('xpath=ancestor::label');
  await expect(search).toBeVisible();
  await page.getByTestId('case-filter-toggle').click();
  const markAll = page.getByTestId('mark-all');
  await expect(markAll).toContainText('Mark all as read');
  await expect(markAll).toHaveAccessibleName('Mark all as read');
  expect((await search.boundingBox())!.width).toBeGreaterThan(300);
  expect(await noSidewaysScroll(page)).toBe(true);

  await page.goto(`/cases/${started.body.id}`);
  const kicker = page.getByTestId('block-kicker');
  await expect(kicker).toBeVisible();
  await expect(kicker).toHaveText(groupName);
  // One line, cut off with an ellipsis; the data block does not repeat the group.
  const k = (await kicker.boundingBox())!;
  expect(k.height).toBeLessThan(20);
  expect(await kicker.evaluate((el) => el.scrollWidth > el.clientWidth)).toBe(true);
  await expect(page.getByTestId('case-admin').getByText('Group', { exact: true })).toBeHidden();
  expect(await noSidewaysScroll(page)).toBe(true);
  await page.context().close();

  // On a desktop the kicker is not shown and the group stays in the data block.
  const desktop = await (await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', storageState: await member.page.context().storageState(), viewport: { width: 1280, height: 900 } })).newPage();
  await desktop.goto(`/cases/${started.body.id}`);
  await expect(desktop.getByTestId('case-admin')).toContainText(groupName);
  await expect(desktop.getByTestId('block-kicker')).toBeHidden();
  await desktop.context().close();
});

test('members dialog at 390 px: the name keeps room, the role columns scroll inside the dialog, the page does not scroll sideways', async ({ browser }) => {
  const admin = await adminPage(browser);
  const group = await api<{ id: string }>(admin, 'POST', `/api/communities/${(await api<{ id: string }>(admin, 'GET', '/api/registration')).body.id}/groups`, { name: `Mui3 members ${tag()}`, membershipMode: 'Inherit' });
  expect(group.status).toBe(201);
  const page = await phone(browser, admin);
  await page.goto(`/groups/${group.body.id}`);
  await page.locator('[data-action="members"]').first().tap();
  const grid = page.getByTestId('group-members-grid');
  await expect(grid.locator('tbody tr').first()).toBeVisible();
  const name = (await grid.locator('tbody tr').first().locator('td').first().boundingBox())!;
  expect(name.width).toBeGreaterThanOrEqual(130);
  expect(await noSidewaysScroll(page)).toBe(true);
  // The role columns are reachable: they fit, or the table scrolls inside its own box (never the page).
  const moderator = grid.getByRole('columnheader', { name: 'Moderator' });
  await moderator.scrollIntoViewIfNeeded();
  const box = (await moderator.boundingBox())!;
  expect(box.x + box.width).toBeLessThanOrEqual(390);
  await page.context().close();
});

// ---------------------------------------------------------------- extra: About, Help and the language in the phone drawer

test('phone drawer: About and Help are in it, the language is in the account menu; About shows the version; the desktop keeps its header links', async ({ browser }) => {
  const member = await newMember(browser, await adminPage(browser), 'mui3d');
  const page = await phone(browser, member.page);
  await page.goto('/');
  // The header's util links are not shown on a phone.
  await expect(page.getByTestId('util-about')).toBeHidden();
  await page.getByRole('button', { name: 'Navigation', exact: true }).tap();
  const about = page.getByTestId('drawer-about');
  const help = page.getByTestId('drawer-help');
  await expect(about).toBeVisible();
  await expect(help).toBeVisible();
  expect((await about.boundingBox())!.height).toBeGreaterThanOrEqual(44);
  expect((await help.boundingBox())!.height).toBeGreaterThanOrEqual(44);
  // UIMOB2: the language is no longer at the bottom of the drawer; it is the first row of the account menu.
  await expect(page.getByTestId('drawer-language')).toHaveCount(0);
  await about.tap();
  await expect(page).toHaveURL(/\/about$/);
  const version = page.getByTestId('app-version');
  await expect(version).toBeVisible();
  await expect(version).toHaveText(/^Version \d+\.\d+\.\d+/);
  expect(await noSidewaysScroll(page)).toBe(true);
  await page.getByRole('button', { name: 'Navigation', exact: true }).tap();
  await page.getByTestId('drawer-help').tap();
  await expect(page).toHaveURL(/\/help$/);
  await page.context().close();

  // A desktop: the header's links as before, the drawer's copy is not shown.
  const desktop = await (await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', storageState: await member.page.context().storageState(), viewport: { width: 1280, height: 900 } })).newPage();
  await desktop.goto('/');
  await expect(desktop.getByTestId('util-about')).toBeVisible();
  await expect(desktop.getByTestId('util-help')).toBeVisible();
  await expect(desktop.getByTestId('drawer-util')).toBeHidden();
  await desktop.context().close();
});
