import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// FB1 pair screenshots at 1280 (mockup 21 vs built): the dialog with "Show what is sent" open, and Administration › Feedback. Only with
// IPATH_SCREENS_DIR (a folder outside the repo). Synthetic people and texts only.
const dir = process.env.IPATH_SCREENS_DIR;
test.skip(!dir, 'pair screenshots only with IPATH_SCREENS_DIR');
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const mockups = join(import.meta.dirname, '..', '..', 'docs', 'design', 'mockups');
const shot = (page: Page, name: string) => page.screenshot({ path: join(dir!, `${name}.png`) });

const api = (page: Page, path: string, method = 'GET', body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, { method: m, headers: b === undefined ? {} : { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    return response.headers.get('Content-Type')?.includes('json') ? response.json() : null;
  }, { p: path, m: method, b: body });

test('FB1 pair screenshots', async ({ browser }) => {
  mkdirSync(dir!, { recursive: true });
  const ref = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  await ref.goto(pathToFileURL(join(mockups, '21-feedback.html')).href);
  await ref.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
  await ref.locator('#av').click();
  await ref.locator('#givefb').click();
  await ref.locator('#ctxtog').click();
  await shot(ref, 'm21-dialog-mockup');
  await ref.goto(pathToFileURL(join(mockups, '21-feedback.html')).href);
  await ref.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
  await ref.evaluate(() => { (document.querySelector('[data-v="admin"]') as HTMLElement).click(); });
  await shot(ref, 'm21-admin-mockup');

  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'fb1screens');
  const page = member.page;
  await page.setViewportSize({ width: 1280, height: 900 });
  const groups = (await api(page, '/api/groups')) as { id: string; access: { isMember: boolean } }[];
  const group = groups.find((g) => g.access.isMember)!;
  const created = (await api(page, `/api/groups/${group.id}/cases`, 'POST', { title: 'Breast core biopsy, 54 F: lobular vs. ductal?', blindOpinions: false })) as { id: string; version: number };
  await api(page, `/api/cases/${created.id}/publish`, 'POST', { version: created.version });
  const texts = ['Could the list remember my filter when I come back from a case?', 'Upload stops at 80 % with large SVS files.', 'Thanks for the new member list, much faster.'];
  for (const text of texts) await api(page, '/api/feedback', 'POST', { text, context: { browser: 'Chrome 131 · Windows' } });
  const listed = (await api(admin, '/api/admin/feedback/search', 'POST', { text: 'Thanks for the new member list', page: 1, pageSize: 5 })) as { items: { id: string }[] };
  await api(admin, '/api/admin/feedback/export', 'POST', { ids: listed.items.map((i) => i.id).slice(0, 1) });

  await page.goto(`/cases/${created.id}`);
  await page.getByRole('button', { name: 'Account menu' }).click();
  await page.getByTestId('give-feedback').click();
  await page.getByTestId('feedback-text').fill('The p120 image does not open, I only see a grey box.');
  await page.getByTestId('feedback-show').click();
  await shot(page, 'm21-dialog-built');

  await admin.setViewportSize({ width: 1280, height: 900 });
  await admin.goto('/admin/feedback');
  await admin.getByTestId('admin-feedback-table').waitFor();
  await shot(admin, 'm21-admin-built');
});
