import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { test, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';

// CT1 pair screenshots at 1280 (mockup 20 vs built): the four Content tabs and the landing page with the admin's in-place tools. Only with
// IPATH_SCREENS_DIR (a folder outside the repo). Synthetic data only.
const dir = process.env.IPATH_SCREENS_DIR;
test.skip(!dir, 'pair screenshots only with IPATH_SCREENS_DIR');
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const mockups = join(import.meta.dirname, '..', '..', 'docs', 'design', 'mockups');
const shot = (page: Page, name: string) => page.screenshot({ path: join(dir!, `${name}.png`), fullPage: true });

test('CT1 pair screenshots', async ({ browser }) => {
  mkdirSync(dir!, { recursive: true });
  const ref = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  await ref.goto(pathToFileURL(join(mockups, '20-admin-content.html')).href);
  await ref.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
  for (const tab of ['news', 'front', 'pages', 'terms']) {
    await ref.evaluate((t) => (document.querySelector(`#ctabs [data-tab="${t}"]`) as HTMLElement).click(), tab);
    await shot(ref, `m20-${tab}-mockup`);
  }

  await ref.evaluate(() => (document.querySelector('[data-v="land"]') as HTMLElement).click());
  await shot(ref, 'm20-landing-mockup');
  await ref.goto(pathToFileURL(join(mockups, '13-admin-users.html')).href);
  await ref.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
  await shot(ref, 'frame-mockup13');

  const admin = await adminPage(browser);
  const send = (method: string, path: string, body: unknown) =>
    admin.evaluate(async ({ m, p, b }) => (await fetch(p, { method: m, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(b) })).status, { m: method, p: path, b: body });
  await send('PUT', '/api/admin/pages/front', { version: '0', title: 'Discuss difficult cases with colleagues and experts worldwide.', body: 'iPath is a non-profit telemedicine platform for pathology and other medical fields, run since 2001.\n\nPhysicians in hospitals with limited resources post cases; experts in volunteer groups answer.' });
  await send('POST', '/api/admin/pages', { name: 'imprint', title: 'Imprint', body: '**iPath Telemedicine Network gGmbH**\n\nExample street 1, 4000 Basel, Switzerland\n\nContact: support@ipath.example' });
  await send('POST', '/api/admin/news', { title: 'Maintenance on Sunday 9 Nov, 06:00-07:00 UTC', body: 'iPath may be slow or offline for up to an hour while we update the database server.', audience: 'SignedIn', pinned: true });
  await send('POST', '/api/admin/news', { title: 'Email working again', body: 'The old address now runs on the new mail server, and notifications are switched on again.', audience: 'Public', pinned: false });
  for (const tab of ['news', 'front', 'pages', 'terms']) {
    await admin.goto(`/admin/content/${tab}`);
    await admin.waitForLoadState('networkidle');
    await shot(admin, `m20-${tab}-built`);
  }

  await admin.goto('/admin/users');
  await admin.waitForLoadState('networkidle');
  await shot(admin, 'frame-built');
  await admin.goto('/admin/content/pages');
  await admin.getByTestId('content-page-row-imprint').getByRole('button').click();
  await shot(admin, 'm20-pages-editor-built');
  await admin.goto('/admin/content/news');
  await admin.getByTestId('content-news-new').click();
  await admin.getByTestId('news-title').fill('Maintenance on Sunday 9 Nov, 06:00-07:00 UTC');
  await admin.getByTestId('news-text').fill('iPath may be slow or offline for up to an hour while we update the database server. **Drafts you are writing are kept.**');
  await shot(admin, 'm20-news-editor-built');
  await admin.goto('/');
  await admin.waitForLoadState('networkidle');
  await shot(admin, 'm20-home-admin-built');
  const anonymous = await (await browser.newContext({ locale: 'en-GB', viewport: { width: 1280, height: 900 } })).newPage();
  await anonymous.goto('/');
  await anonymous.waitForLoadState('networkidle');
  await shot(anonymous, 'm20-landing-built');
  await anonymous.goto('/p/imprint');
  await shot(anonymous, 'm20-page-built');
});
