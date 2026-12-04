import { expect, test, type Browser, type Page } from '@playwright/test';
import { adminPage } from '../d1Helpers';
import { createConfirmedUser, seededMember, signInThroughUi } from '../helpers';

// E2E1: loaded by terms-change-global.spec.ts, which runs in the terms-change project, alone, after the others (playwright.config.ts).
// It saves the front page, which cannot be deleted again and shows its headline on the landing page of every later spec, and it publishes news that every list shows.
// CT1 smoke (Chromium): the Content area (news, front page, pages, terms), in-place news tools for admins only, the audience filter as the
// UI shows it, /p/<name> with hostile Markdown (nothing runs, nothing is loaded), the not-found page for people without the right.
// Synthetic texts only. The run's database is fresh, so every test makes the items it looks at.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

interface Answer<T> {
  status: number;
  json: T;
}

const api = <T = unknown>(page: Page, method: string, path: string, body?: unknown) =>
  page.evaluate(async ({ m, p, b }) => {
    const response = await fetch(p, { method: m, headers: { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    const text = await response.text();
    return { status: response.status, json: text ? JSON.parse(text) : null } as Answer<T>;
  }, { m: method, p: path, b: body });

const unique = (tag: string) => `${tag}-${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`;

async function newUserPage(browser: Browser, tag: string): Promise<Page> {
  const page = await (await browser.newContext({ locale: 'en-GB' })).newPage();
  const user = await createConfirmedUser(page, tag);
  await page.goto('/login');
  await signInThroughUi(page, user.email, user.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  return page;
}

async function memberPage(browser: Browser): Promise<Page> {
  const page = await (await browser.newContext({ locale: 'en-GB' })).newPage();
  const member = seededMember();
  await page.goto('/login');
  await signInThroughUi(page, member.email, member.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  return page;
}

test('front page and news: written in the Content area, shown on the landing page; the in-place tools are the admin\'s alone', async ({ browser }) => {
  const admin = await adminPage(browser);
  const headline = unique('Headline');
  const title = unique('Maintenance');
  await admin.goto('/admin/content/front');
  await expect(admin.getByRole('heading', { level: 1, name: 'Content' })).toBeVisible();
  await expect(admin.getByTestId('admin-content-tabs').getByRole('tab')).toHaveText(['News', 'Front page', 'Pages', 'Terms of use']);

  await admin.getByTestId('content-front-title').fill(headline);
  await admin.getByTestId('content-front-text').fill('Physicians post cases; **experts answer**.\n\n<script>window.__pwned = 1</script>');
  await expect(admin.getByTestId('content-front-preview').locator('strong')).toHaveText('experts answer');
  await expect(admin.getByTestId('content-front-preview').locator('script')).toHaveCount(0);
  await admin.getByTestId('content-front-save').click();
  await expect(admin.getByTestId('content-front-message')).toHaveText('Saved.');

  await admin.getByTestId('tab-news').click();
  await admin.getByTestId('content-news-new').click();
  await admin.getByTestId('news-title').fill(title);
  await admin.getByTestId('news-text').fill('The database server is updated.\n\n- drafts are kept\n- [status](https://status.example.org)');
  await expect(admin.getByTestId('news-preview').locator('li')).toHaveCount(2);
  await admin.getByTestId('news-save').click();
  await expect(admin.getByTestId('content-news-table')).toContainText(title);

  const anonymous = await (await browser.newContext({ locale: 'en-GB' })).newPage();
  await anonymous.goto('/');
  await expect(anonymous.getByTestId('landing-headline')).toHaveText(headline);
  await expect(anonymous.getByTestId('landing-intro').locator('strong')).toHaveText('experts answer');
  expect(await anonymous.evaluate(() => (window as unknown as { __pwned?: number }).__pwned)).toBeUndefined();
  const item = anonymous.locator('.news li.item').filter({ hasText: title });
  await expect(item).toBeVisible();
  await expect(item.locator('a[href="https://status.example.org"]')).toHaveAttribute('rel', 'noopener noreferrer');
  await expect(anonymous.getByTestId('news-add')).toHaveCount(0);
  await expect(anonymous.getByTestId('news-edit')).toHaveCount(0);

  const member = await memberPage(browser);
  await expect(member.locator('.news li.item').filter({ hasText: title })).toBeVisible();
  await expect(member.getByTestId('news-add')).toHaveCount(0);
  await expect(member.getByTestId('news-pin')).toHaveCount(0);

  await admin.goto('/');
  const own = admin.locator('.news li.item').filter({ hasText: title });
  await expect(admin.getByTestId('news-add')).toBeVisible();
  await expect(own.getByTestId('news-pin')).toBeVisible();
  await own.getByTestId('news-pin').click();
  await expect(own.getByTestId('news-pin')).toHaveAttribute('aria-pressed', 'true');
  await expect(admin.locator('.news li.item').first()).toContainText(title);
  await own.getByTestId('news-edit').click();
  await admin.getByTestId('news-title').fill(`${title} (updated)`);
  await admin.getByTestId('news-save').click();
  await expect(admin.locator('.news li.item').first()).toContainText(`${title} (updated)`);
  await expect(admin.getByTestId('news-editor')).toHaveCount(0);
});

test('R35: the signed-in Home shows the front page text above the news, rendered by the one renderer', async ({ browser }) => {
  const admin = await adminPage(browser);
  const headline = unique('Front');
  const saved = await api<{ version: string }>(admin, 'GET', '/api/pages/front');
  const body = { title: headline, body: 'Experts **answer** here.\n\n<script>window.__pwned35 = 1</script>' };
  const result = await api(admin, 'PUT', '/api/admin/pages/front', { ...body, version: saved.status === 200 ? saved.json.version : '0' });
  expect(result.status).toBe(200);

  const member = await memberPage(browser);
  await expect(member.getByTestId('front-block-title')).toHaveText(headline);
  await expect(member.getByTestId('front-block-text').locator('strong')).toHaveText('answer');
  await expect(member.getByTestId('front-block-text').locator('script')).toHaveCount(0);
  expect(await member.evaluate(() => (window as unknown as { __pwned35?: number }).__pwned35)).toBeUndefined();
  const block = (await member.getByTestId('front-block').boundingBox())!;
  const news = (await member.locator('.news').first().boundingBox())!;
  expect(block.y + block.height).toBeLessThanOrEqual(news.y);
});

test('audience: anonymous sees public news only; a signed-in non-member sees signed-in news; a community member sees the community\'s too', async ({ browser }) => {
  const admin = await adminPage(browser);
  const mine = (await api<{ id: string }[]>(admin, 'GET', '/api/communities')).json[0]?.id;
  expect(mine, 'the seeded community').toBeTruthy();
  const memberPageOfCommunity = await newUserPage(browser, 'audm');
  const memberId = (await api<{ account: { id: string } }>(memberPageOfCommunity, 'GET', '/api/account/me')).json.account.id;
  expect((await api(admin, 'POST', `/api/communities/${mine}/members`, { userId: memberId })).status).toBe(201);

  const mark = unique('aud');
  const make = async (kind: string, audience: string, communityId: string | null) =>
    (await api<{ id: string }>(admin, 'POST', '/api/admin/news', { title: `${mark} ${kind}`, body: 'Text', audience, communityId, pinned: false })).json.id;
  const pub = await make('public', 'Public', null);
  const signedIn = await make('signedin', 'SignedIn', null);
  const community = await make('community', 'SignedIn', mine ?? null);
  const publicWithCommunity = await api(admin, 'POST', '/api/admin/news', { title: `${mark} bad`, body: 'x', audience: 'Public', communityId: mine, pinned: false });
  expect(publicWithCommunity.status).toBe(400);

  const anonymous = await (await browser.newContext({ locale: 'en-GB' })).newPage();
  await anonymous.goto('/news');
  await expect(anonymous.locator('.news li.item').filter({ hasText: `${mark} public` })).toBeVisible();
  await expect(anonymous.locator('.news li.item').filter({ hasText: mark })).toHaveCount(1);
  expect((await api(anonymous, 'GET', `/api/news/${signedIn}`)).status).toBe(404);
  expect((await api(anonymous, 'GET', `/api/news/${community}`)).status).toBe(404);
  expect((await api(anonymous, 'GET', `/api/news/${pub}`)).status).toBe(200);

  const outsider = await newUserPage(browser, 'audo');
  await outsider.goto('/news');
  await expect(outsider.locator('.news li.item').filter({ hasText: mark })).toHaveCount(2);
  expect((await api(outsider, 'GET', `/api/news/${community}`)).status).toBe(404);

  await memberPageOfCommunity.goto('/news');
  await expect(memberPageOfCommunity.locator('.news li.item').filter({ hasText: mark })).toHaveCount(3);
  await expect(memberPageOfCommunity.locator('.news li.item').filter({ hasText: `${mark} community` }).locator('.badge')).toContainText('members only');
});

test('pages: /p/<name> shows Markdown; scripts, javascript: links and images are inert; a missing page is "not found"', async ({ browser }) => {
  const admin = await adminPage(browser);
  const name = unique('pg').toLowerCase();
  await admin.goto('/admin/content/pages');
  await admin.getByTestId('content-page-new').click();
  await admin.getByTestId('content-page-name').fill(name);
  await admin.getByTestId('content-page-title').fill('Imprint');
  await admin.getByTestId('content-page-text').fill([
    '**Basel**, Switzerland',
    '<script>window.__pwned = 1</script>',
    '<img src=x onerror="window.__pwned = 2">',
    '[bad](javascript:window.__pwned=3) [good](https://example.org) [inside](/news)',
    '![tracker](https://tracker.example/pixel.gif)',
  ].join('\n\n'));
  await admin.getByTestId('content-page-save').click();
  await expect(admin.getByTestId('content-page-message')).toHaveText('Saved.');
  await expect(admin.getByTestId(`content-page-row-${name}`)).toContainText(`/p/${name}`);

  const anonymous = await (await browser.newContext({ locale: 'en-GB' })).newPage();
  const requests: string[] = [];
  anonymous.on('request', (request) => requests.push(request.url()));
  await anonymous.goto(`/p/${name}`);
  const body = anonymous.getByTestId('content-body');
  await expect(anonymous.getByTestId('content-title')).toHaveText('Imprint');
  await expect(body.locator('strong')).toHaveText('Basel');
  await expect(body.locator('script, img, iframe')).toHaveCount(0);
  await expect(body).toContainText('<script>window.__pwned = 1</script>');
  await expect(body.locator('a[href^="javascript"]')).toHaveCount(0);
  await expect(body.locator('a[href="https://example.org"]')).toHaveAttribute('target', '_blank');
  await expect(body.locator('a[href="/news"]')).not.toHaveAttribute('target', /.+/);
  expect(await anonymous.evaluate(() => (window as unknown as { __pwned?: number }).__pwned)).toBeUndefined();
  expect(requests.filter((url) => url.includes('tracker.example'))).toEqual([]);

  await anonymous.goto('/p/does-not-exist');
  await expect(anonymous.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
  await anonymous.goto('/p/Bad%20Name');
  await expect(anonymous.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
});

test('terms: the tab lists the versions with who accepted; a new version needs the confirmation (cancelled here, so nothing is published)', async ({ browser }) => {
  const admin = await adminPage(browser);
  const before = (await api<unknown[]>(admin, 'GET', '/api/terms')).json.length;
  await admin.goto('/admin/content/terms');

  await expect(admin.getByTestId('content-terms')).toBeVisible();
  await expect(admin.getByTestId('content-terms').locator('tbody tr')).toHaveCount(before);
  await admin.getByTestId('content-terms-text').fill('## New terms\n\nPlain **text**.');
  await expect(admin.getByTestId('content-terms-preview').locator('strong')).toHaveText('text');
  await admin.getByTestId('content-terms-publish').click();
  await expect(admin.getByTestId('confirm-message')).toContainText('must accept');
  await admin.getByTestId('confirm-cancel').click();
  expect((await api<unknown[]>(admin, 'GET', '/api/terms')).json.length).toBe(before);
});

test('access: a member does not see the Content area (not found) and the server refuses their writes', async ({ browser }) => {
  const member = await memberPage(browser);

  await expect(member.getByTestId('nav-admin-content')).toHaveCount(0);
  await member.goto('/admin/content');
  await expect(member.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
  expect((await api(member, 'POST', '/api/admin/news', { title: 'x', body: 'x', audience: 'Public', pinned: false })).status).toBe(403);
  expect((await api(member, 'PUT', '/api/admin/pages/front', { version: '0', title: 'x', body: 'x' })).status).toBe(403);
  expect((await api(member, 'GET', '/api/admin/news')).status).toBe(403);
});
