import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// N1a pair screenshots at 1280 (mockup 09 vs built): the bell's panel and the person card's message box. Only with IPATH_SCREENS_DIR
// (a folder outside the repo). Synthetic people and texts only.
const dir = process.env.IPATH_SCREENS_DIR;
test.skip(!dir, 'pair screenshots only with IPATH_SCREENS_DIR');
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const mockups = join(import.meta.dirname, '..', '..', 'docs', 'design', 'mockups');
const shot = (page: Page, name: string) => page.screenshot({ path: join(dir!, `${name}.png`) });

async function mockup(page: Page, file: string) {
  await page.goto(pathToFileURL(join(mockups, file)).href);
  await page.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
}

const api = (page: Page, path: string, method = 'GET', body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, { method: m, headers: b === undefined ? {} : { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    return response.headers.get('Content-Type')?.includes('json') ? response.json() : null;
  }, { p: path, m: method, b: body });

test('N1a pair screenshots', async ({ browser }) => {
  mkdirSync(dir!, { recursive: true });
  const ref = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  await mockup(ref, '09-case-page.html');
  await ref.locator('#bell').click();
  await shot(ref, 'm09-bell-mockup');
  await ref.mouse.click(5, 880);
  await ref.locator('.who[data-u="meier"]').first().click();
  await ref.locator('#psend').click();
  await shot(ref, 'm09-card-message-mockup');

  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'n1ascreens');
  const page = member.page;
  await page.setViewportSize({ width: 1280, height: 900 });
  const groups = (await api(page, '/api/groups')) as { id: string; access: { isMember: boolean } }[];
  const group = groups.find((g) => g.access.isMember)!;
  const created = (await api(page, `/api/groups/${group.id}/cases`, 'POST', { title: 'Breast core biopsy, 54 F: lobular vs. ductal?', blindOpinions: false })) as { id: string; version: number };
  await api(page, `/api/cases/${created.id}/publish`, 'POST', { version: created.version });
  await api(admin, `/api/cases/${created.id}/comments`, 'POST', { text: 'Agree with lobular pattern.' });
  await api(admin, `/api/users/${member.userId}/messages`, 'POST', { text: 'Could you look at my case from Monday when you have a minute?' });
  await api(admin, `/api/users/${member.userId}/messages`, 'POST', { text: 'Thanks for the p120 tip. I have ordered it, results by Thursday.', caseId: created.id });

  await page.goto(`/cases/${created.id}`);
  await page.getByTestId('bell').click();
  await page.getByTestId('notification').first().waitFor();
  await shot(page, 'm09-bell-built');

  await admin.setViewportSize({ width: 1280, height: 900 });
  await admin.goto(`/cases/${created.id}`);
  await admin.getByTestId('person-name').filter({ hasText: member.userName }).first().click();
  await admin.getByTestId('person-card-message').click();
  await shot(admin, 'm09-card-message-built');
});
