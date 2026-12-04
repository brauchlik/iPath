import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// E1 pair screenshots at 1280 (mockup 19 vs built): Sending (the card and the log), Sending > Test, and Settings. Only with IPATH_SCREENS_DIR
// (a folder outside the repo). Synthetic data only.
const dir = process.env.IPATH_SCREENS_DIR;
test.skip(!dir, 'pair screenshots only with IPATH_SCREENS_DIR');
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const mockups = join(import.meta.dirname, '..', '..', 'docs', 'design', 'mockups');
const shot = (page: Page, name: string) => page.screenshot({ path: join(dir!, `${name}.png`) });

async function mockup(page: Page, main: string, sub: string | null) {
  await page.goto(pathToFileURL(join(mockups, '19-admin-email.html')).href);
  await page.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
  await page.evaluate(([m, s]) => {
    (document.querySelector(`[data-main="${m}"]`) as HTMLElement | null)?.click();
    if (s) (document.querySelector(`#maintabs ~ * [data-s="${s}"], [data-mp="${m}"] [data-s="${s}"]`) as HTMLElement | null)?.click();
  }, [main, sub]);
}

test('E1 pair screenshots', async ({ browser }) => {
  mkdirSync(dir!, { recursive: true });
  const ref = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  await mockup(ref, 'snd', 'log');
  await shot(ref, 'm19-sending-mockup');
  await mockup(ref, 'snd', 'test');
  await shot(ref, 'm19-test-mockup');
  await mockup(ref, 'set', null);
  await shot(ref, 'm19-settings-mockup');

  const admin = await adminPage(browser);
  await newMember(browser, admin, 'e1shot');
  await admin.setViewportSize({ width: 1280, height: 900 });
  await admin.goto('/admin/email/sending');
  await admin.getByTestId('mail-log-table').waitFor();
  await shot(admin, 'm19-sending-built');
  await admin.getByTestId('mail-part-test').click();
  await admin.getByTestId('mail-test').waitFor();
  await shot(admin, 'm19-test-built');
  await admin.goto('/admin/email/settings');
  await admin.getByTestId('mail-settings').waitFor();
  await shot(admin, 'm19-settings-built');
});
