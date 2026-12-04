import { expect, request as apiRequest, test, type Page, type Route } from '@playwright/test';
import { adminPage, newGroup, newMember } from './d1Helpers';
import type { Browser } from '@playwright/test';
import { e2e } from './ports.mjs';

// UI-POLISH2 in the browser (Chromium): the shared loading state of the tables and lists (R45), the floating Save bar in the membership grid
// (R46, R46b) and the "My devices" page (R48). All people and groups are synthetic; the answers are held with page.route to see the loading state.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

// Holds the answers of the requests that match until `release()`; the held requests are then passed on to the real Api.
async function hold(page: Page, matches: (url: URL, method: string) => boolean) {
  let release!: () => void;
  const gate = new Promise<void>((resolve) => { release = resolve; });
  let held = 0;
  const handler = async (route: Route) => {
    const request = route.request();
    if (!matches(new URL(request.url()), request.method())) return route.fallback();
    held++;
    await gate;
    return route.fallback();
  };
  await page.route('**/api/**', handler);
  return { release, held: () => held, stop: () => page.unroute('**/api/**', handler) };
}

const adminGroupsList = (url: URL, method: string) => method === 'GET' && url.pathname === '/api/admin/groups';

test('admin Groups: the first answer is awaited with a line and skeleton rows, never an empty state; a reload keeps the rows; "no results" only for a real empty answer', async ({ browser }) => {
  const admin = await adminPage(browser);
  await newGroup(admin, `UP2 table ${Date.now().toString(36)}`);

  const first = await hold(admin, adminGroupsList);
  await admin.goto('/admin/groups');
  const grid = admin.getByTestId('admin-groups-grid');
  await expect(grid).toHaveAttribute('aria-busy', 'true');
  await expect(admin.getByTestId('admin-groups-busy-line')).toBeVisible();
  await expect(admin.getByTestId('admin-groups-busy-skeleton').locator('[data-skeleton-row]')).toHaveCount(6);
  await expect(admin.getByTestId('admin-groups-busy-status')).toHaveText('Loading…');
  await expect(admin.getByTestId('admin-groups-empty')).toHaveCount(0);
  await expect(admin.getByTestId('admin-groups-table')).toBeHidden();
  const skeleton = (await admin.getByTestId('admin-groups-busy-skeleton').locator('[data-skeleton-row]').first().boundingBox())!;

  first.release();
  await expect(grid).toHaveAttribute('aria-busy', 'false');
  await expect(admin.getByTestId('admin-groups-busy-line')).toHaveCount(0);
  await expect(admin.getByTestId('admin-groups-busy-skeleton')).toHaveCount(0);
  const rows = admin.getByTestId('admin-groups-table').locator('tbody tr');
  await expect(rows.first()).toBeVisible();
  // No layout jump: the placeholder rows have the height of the real rows (one line of text), within a pixel or two.
  const real = (await rows.first().boundingBox())!;
  expect(Math.abs(real.height - skeleton.height), `skeleton ${skeleton.height}, real ${real.height}`).toBeLessThanOrEqual(2);
  await first.stop();

  // A reload (the search changes) keeps the rows and shows only the line.
  const again = await hold(admin, adminGroupsList);
  await admin.getByTestId('admin-groups-search').fill('UP2 table');
  await expect(grid).toHaveAttribute('aria-busy', 'true');
  await expect(admin.getByTestId('admin-groups-busy-line')).toBeVisible();
  await expect(admin.getByTestId('admin-groups-busy-skeleton')).toHaveCount(0);
  await expect(rows.first()).toBeVisible();
  again.release();
  await expect(admin.getByTestId('admin-groups-busy-line')).toHaveCount(0);
  await again.stop();

  // A real empty answer (nothing matches) shows the empty state, and no loading state with it.
  await admin.getByTestId('admin-groups-search').fill(`nothing-${Date.now().toString(36)}-nothing`);
  await expect(admin.getByTestId('admin-groups-empty')).toBeVisible();
  await expect(admin.getByTestId('admin-groups-busy-skeleton')).toHaveCount(0);
  await expect(grid).toHaveAttribute('aria-busy', 'false');
});

test('admin Groups: a failed answer is an error, not a loading state and not an empty state', async ({ browser }) => {
  const admin = await adminPage(browser);
  await admin.route((url) => url.pathname === '/api/admin/groups', (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{"status":500}' }));
  await admin.goto('/admin/groups');
  await expect(admin.getByRole('alert').filter({ hasText: /./ }).first()).toBeVisible();
  await expect(admin.getByTestId('admin-groups-grid')).toHaveAttribute('aria-busy', 'false');
  await expect(admin.getByTestId('admin-groups-busy-line')).toHaveCount(0);
  await expect(admin.getByTestId('admin-groups-busy-skeleton')).toHaveCount(0);
  await expect(admin.getByTestId('admin-groups-empty')).toHaveCount(0);
});

test('case list (My cases): line and skeleton rows while the first answer is held, then the real empty answer of a new member', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'up2list');
  const page = member.page;

  const first = await hold(page, (url, method) => method === 'GET' && url.pathname === '/api/cases');
  await page.goto('/my/cases');
  const loading = page.getByTestId('case-list-loading');
  await expect(loading).toHaveAttribute('aria-busy', 'true');
  await expect(page.getByTestId('case-busy-line')).toBeVisible();
  await expect(loading.locator('[data-skeleton-row]')).toHaveCount(6);
  await expect(page.getByTestId('case-empty')).toHaveCount(0);
  await expect(page.getByTestId('case-busy-status')).toHaveText('Loading…');

  first.release();
  await expect(page.getByTestId('case-empty')).toBeVisible();
  await expect(page.getByTestId('case-list-loading')).toHaveCount(0);
  await expect(page.getByTestId('case-busy-line')).toHaveCount(0);
});

test('case list (New cases): rows, then a reload keeps the rows and shows only the line', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'up2rows');
  const page = member.page;

  await page.goto('/my/new-cases');
  const rows = page.getByTestId('case-list').locator('[data-case]');
  await expect(rows.first()).toBeVisible();
  await expect(page.getByTestId('case-busy-line')).toHaveCount(0);
  const count = await rows.count();

  const again = await hold(page, (url, method) => method === 'GET' && url.pathname === '/api/cases');
  await page.getByTestId('case-sort').selectOption({ index: 1 });
  await expect(page.getByTestId('case-busy-line')).toBeVisible();
  await expect(page.locator('.rowlist')).toHaveAttribute('aria-busy', 'true');
  await expect(page.locator('[data-skeleton-row]')).toHaveCount(0);
  await expect(rows).toHaveCount(count);
  again.release();
  await expect(page.getByTestId('case-busy-line')).toHaveCount(0);
  await expect(rows).toHaveCount(count);
});

test('the loading line and the skeleton stand still with reduced motion', async ({ browser }) => {
  const admin = await adminPage(browser);
  await admin.emulateMedia({ reducedMotion: 'reduce' });
  const first = await hold(admin, adminGroupsList);
  await admin.goto('/admin/groups');
  await expect(admin.getByTestId('admin-groups-busy-line')).toBeVisible();
  const moving = await admin.evaluate(() => [...document.querySelectorAll('[data-testid="admin-groups-busy-line"] span, [data-skeleton-row] .sk')]
    .some((el) => getComputedStyle(el).animationName !== 'none'));
  expect(moving).toBe(false);
  first.release();
});

test('My devices: a centred readable column, padded cards, an SVG phone icon; nothing wider than the shared reading width', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'up2dev');
  const page = member.page;

  // Pair a device the way the phone does (the code from the page's own session, the redeem without a cookie).
  await page.goto('/account/devices');
  await page.getByTestId('devices-pair').click();
  const code = (await page.getByTestId('pairing-code').innerText()).replaceAll(' ', '');
  const app = await apiRequest.newContext({ baseURL: e2e.uiUrl, extraHTTPHeaders: { Origin: 'https://localhost' } });
  expect((await app.post('/api/devices/pair', { data: { code, deviceName: 'E2E phone' } })).status()).toBe(200);
  await app.dispose();
  await expect(page.getByTestId('pairing-done')).toBeVisible();

  const column = page.getByTestId('devices-page');
  const box = (await column.boundingBox())!;
  const content = (await page.locator('.shell-content').boundingBox())!;
  expect(box.width).toBeLessThanOrEqual(720 + 1);
  expect(box.width).toBeLessThan(content.width);
  expect(Math.abs((box.x - content.x) - (content.x + content.width - box.x - box.width))).toBeLessThanOrEqual(2);

  // Card padding: the green note and the button do not touch the card edges.
  const card = (await page.locator('section.grp').first().boundingBox())!;
  const note = (await page.getByTestId('pairing-done').boundingBox())!;
  expect(note.x - card.x).toBeGreaterThanOrEqual(12);
  expect(card.x + card.width - (note.x + note.width)).toBeGreaterThanOrEqual(12);
  await page.getByTestId('pairing-done').waitFor();
  await expect(page.getByTestId('devices-pair')).toBeVisible();
  const pair = (await page.getByTestId('devices-pair').boundingBox())!;
  expect(pair.x - card.x).toBeGreaterThanOrEqual(12);

  // The device row: an SVG icon (not a text glyph) inside the card, which the row does not poke out of.
  const row = page.getByTestId('devices-list').locator('li').first();
  await expect(row.getByTestId('device-icon')).toBeVisible();
  expect(await row.getByTestId('device-icon').evaluate((el) => el.tagName.toLowerCase())).toBe('svg');
  const list = (await page.getByTestId('devices-list').boundingBox())!;
  const second = (await page.locator('section.grp').nth(1).boundingBox())!;
  expect(list.x).toBeGreaterThanOrEqual(second.x);
  expect(list.x + list.width).toBeLessThanOrEqual(second.x + second.width + 1);

  // A phone: no sideways scrolling.
  await page.setViewportSize({ width: 390, height: 844 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
});

// A group of its own with two published cases that carry an accession number and a body site (made through the API; ids from the answers),
// and a reader who is a member of it: the case-list specs below do not depend on any other spec's data.
async function groupWithAccessionCases(browser: Browser, tag: string) {
  const admin = await adminPage(browser);
  const sender = await newMember(browser, admin, `${tag}s`);
  const reader = await newMember(browser, admin, `${tag}r`);
  const groupId = await newGroup(admin, `UP2 ${tag} ${Date.now().toString(36)}`);
  for (const [i, site] of [[1, 'C41.3'], [2, 'C40.2']] as const) {
    await sender.page.evaluate(async ({ groupId, i, site }) => {
      const send = (method: string, path: string, body: unknown) =>
        fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      const started = (await (await send('POST', `/api/groups/${groupId}/cases`, { title: `UP2 case ${i}, synthetic`, accessionNo: `U26.000${i}`, caseType: 'biopsy', bodySiteCode: site })).json()) as { id: string; version: number };
      const published = await send('POST', `/api/cases/${started.id}/publish`, { version: started.version });
      if (!published.ok) throw new Error(`publish answered ${published.status}`);
    }, { groupId, i, site });
  }
  return { reader: reader.page, groupId };
}

test('case list: a row with accession number and body site has a normal height, the body site is text, not a square tile', async ({ browser }) => {
  const { reader: page, groupId } = await groupWithAccessionCases(browser, 'up2row');

  for (const width of [1280, 390]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/groups/${groupId}`);
    const row = page.getByTestId('case-list').locator('[data-case]').filter({ has: page.locator('.acc') }).first();
    await expect(row).toBeVisible();
    expect((await row.boundingBox())!.height, `row height at ${width}`).toBeLessThan(100);
    const site = row.locator('.st');
    if (width > 900) {
      await expect(site).toBeVisible();
      const box = (await site.boundingBox())!;
      expect(box.height, 'body site height').toBeLessThan(40);
      expect(box.width / box.height, 'body site is not square').toBeGreaterThan(1.5);
    }
  }
});

test('case list: a skeleton row has the height of a group-list row with accession number and body site', async ({ browser }) => {
  const { reader: page, groupId } = await groupWithAccessionCases(browser, 'up2skel');

  const first = await hold(page, (url, method) => method === 'GET' && url.pathname === `/api/groups/${groupId}/cases`);
  await page.goto(`/groups/${groupId}`);
  const skeleton = (await page.locator('[data-skeleton-row]').first().boundingBox())!;
  first.release();
  const row = page.getByTestId('case-list').locator('[data-case]').filter({ has: page.locator('.acc') }).first();
  await expect(row).toBeVisible();
  expect(Math.abs((await row.boundingBox())!.height - skeleton.height)).toBeLessThanOrEqual(3);
});

test('My devices: a list read just before the phone first calls the server is brought up to date, "last used" shows without a reload', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'up2used');
  const page = member.page;
  let phoneUsed!: () => void;
  const used = new Promise<void>((resolve) => { phoneUsed = resolve; });
  let held = false;
  // The page's first list read that already holds the new device is taken at once but answered only after the phone has used its token:
  // that is the snapshot a slow machine gives the page (device there, "not used yet").
  await page.route('**/api/devices', async (route) => {
    if (route.request().method() !== 'GET' || held) return route.fallback();
    const response = await route.fetch();
    const body = (await response.json()) as { name: string; lastUsedOn: string | null }[];
    if (!body.some((d) => d.name === 'E2E phone' && d.lastUsedOn === null)) return route.fulfill({ response, json: body });
    held = true;
    await used;
    return route.fulfill({ response, json: body });
  });

  await page.goto('/account/devices');
  await page.getByTestId('devices-pair').click();
  const code = (await page.getByTestId('pairing-code').innerText()).replaceAll(' ', '');
  const app = await apiRequest.newContext({ baseURL: e2e.uiUrl, extraHTTPHeaders: { Origin: 'https://localhost' } });
  const paired = await app.post('/api/devices/pair', { data: { code, deviceName: 'E2E phone' } });
  expect(paired.status()).toBe(200);
  const { token } = (await paired.json()) as { token: string };
  await expect.poll(() => held, { timeout: 15_000 }).toBe(true);
  const asDevice = await apiRequest.newContext({ baseURL: e2e.uiUrl, extraHTTPHeaders: { Authorization: `Bearer ${token}` } });
  expect((await asDevice.get('/api/devices/self')).status()).toBe(200);
  phoneUsed();

  const row = page.getByTestId('devices-list').locator('li');
  await expect(row).toContainText('E2E phone');
  await expect(row).toContainText('last used');
  await app.dispose();
  await asDevice.dispose();
});
