import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { test, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';

// S1 pair screenshots at 1280 (mockup 18 vs built): the System page (Settings, Languages, Event log, Server), the community settings, and
// the frame (mockup 13 vs the built page). Only with IPATH_SCREENS_DIR (a folder outside the repo). Synthetic data only.
const dir = process.env.IPATH_SCREENS_DIR;
test.skip(!dir, 'pair screenshots only with IPATH_SCREENS_DIR');
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const mockups = join(import.meta.dirname, '..', '..', 'docs', 'design', 'mockups');
const shot = (page: Page, name: string) => page.screenshot({ path: join(dir!, `${name}.png`) });

async function mockup(page: Page, file: string, view: string, tab: string | null, role: 'admin' | 'dev' = 'dev') {
  await page.goto(pathToFileURL(join(mockups, file)).href);
  await page.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
  await page.evaluate(([v, t, r]) => {
    (document.querySelector(`[data-v="${v}"]`) as HTMLElement | null)?.click();
    (document.querySelector(`[data-r="${r}"]`) as HTMLElement | null)?.click();
    if (t) (document.querySelector(`[data-tab="${t}"]`) as HTMLElement).click();
  }, [view, tab, role]);
}

test('S1 pair screenshots', async ({ browser }) => {
  mkdirSync(dir!, { recursive: true });
  const ref = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  await mockup(ref, '18-admin-system.html', 'system', 'set');
  await shot(ref, 'm18-settings-mockup');
  await mockup(ref, '18-admin-system.html', 'system', 'lang');
  await shot(ref, 'm18-languages-mockup');
  await mockup(ref, '18-admin-system.html', 'system', 'events');
  await shot(ref, 'm18-events-mockup');
  await mockup(ref, '18-admin-system.html', 'system', 'srv');
  await shot(ref, 'm18-server-mockup');
  await mockup(ref, '18-admin-system.html', 'community', 'cset');
  await shot(ref, 'm18-community-mockup');
  await ref.goto(pathToFileURL(join(mockups, '13-admin-users.html')).href);
  await ref.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
  await shot(ref, 'frame-mockup13');

  const admin = await adminPage(browser);
  await admin.setViewportSize({ width: 1280, height: 900 });
  await admin.goto('/admin/system/settings');
  await admin.getByTestId('system-settings').waitFor();
  await shot(admin, 'm18-settings-built');
  await admin.getByTestId('tab-languages').click();
  await admin.getByTestId('language-share-de').waitFor();
  await shot(admin, 'm18-languages-built');
  await admin.getByTestId('tab-events').click();
  await admin.getByTestId('system-events-table').waitFor();
  await shot(admin, 'm18-events-built');
  await admin.getByTestId('tab-server').click();
  await admin.getByTestId('server-version').waitFor();
  await admin.getByTestId('server-config').locator('summary').click();
  await shot(admin, 'm18-server-built');
  const registration = await admin.evaluate(async () => (await (await fetch('/api/registration')).json()) as { id: string });
  await admin.goto(`/admin/communities/${registration.id}`);
  await admin.getByTestId('community-grace').waitFor();
  await shot(admin, 'm18-community-built');
  await admin.goto('/admin/users');
  await admin.getByTestId('admin-users-table').waitFor();
  await shot(admin, 'frame-built');
});
