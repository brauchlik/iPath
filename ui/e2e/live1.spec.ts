import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// LIVE1 smoke: two members of one group. One publishes a case and comments; the other, on the group's case list, sees the sidebar badges
// move and the quiet "N new cases, reload" line appear without a reload and without the list changing; the line reloads the list.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

interface Group { id: string; membershipMode: string; access: { isMember: boolean } }

const api = <T>(page: Page, path: string, method = 'GET', body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, {
      method: m,
      headers: b === undefined ? {} : { 'Content-Type': 'application/json' },
      body: b === undefined ? undefined : JSON.stringify(b),
    });
    const type = response.headers.get('Content-Type') ?? '';
    return { status: response.status, body: type.includes('json') ? await response.json() : null };
  }, { p: path, m: method, b: body }) as Promise<{ status: number; body: T }>;

const badge = async (page: Page, testId: string) => {
  const element = page.getByTestId(testId);
  return (await element.count()) === 0 ? 0 : Number(await element.textContent());
};

test('live counts: a case and a comment of another member move the badges, the list shows "1 new case, reload"', async ({ browser }) => {
  const admin = await adminPage(browser);
  const poster = await newMember(browser, admin, 'live1a');
  const reader = await newMember(browser, admin, 'live1b');
  const group = (await api<Group[]>(reader.page, '/api/groups')).body.find((g) => g.access.isMember && g.membershipMode === 'Inherit')!;
  await reader.page.goto(`/groups/${group.id}`);
  await expect(reader.page.getByTestId('case-list')).toBeVisible();
  const rowsBefore = await reader.page.getByTestId('case-list').locator('[data-case]').count();
  const newCasesBefore = await badge(reader.page, 'new-cases-count');
  await expect(reader.page.getByTestId('new-cases-line')).toHaveCount(0);
  await reader.page.waitForTimeout(1500);

  const title = `Live1 ${Date.now().toString(36)}`;
  const created = await api<{ id: string; version: number }>(poster.page, `/api/groups/${group.id}/cases`, 'POST', { title, blindOpinions: false });
  expect((await api(poster.page, `/api/cases/${created.body.id}/publish`, 'POST', { version: created.body.version })).status).toBe(200);

  await expect(reader.page.getByTestId('new-cases-count')).toHaveText(String(newCasesBefore + 1), { timeout: 8000 });
  const line = reader.page.getByTestId('new-cases-line');
  await expect(line).toHaveText('1 new case, reload', { timeout: 8000 });
  expect(await reader.page.getByTestId('case-list').locator('[data-case]').count()).toBe(rowsBefore);
  await expect(reader.page.locator('.newline')).toHaveAttribute('aria-live', 'polite');

  await line.click();
  const row = reader.page.locator(`[data-case="${created.body.id}"]`);
  await expect(row).toBeVisible();
  await expect(row.getByTestId('icon-new')).toBeVisible();
  await expect(line).toHaveCount(0);

  // The reader opens the case (the visit moves the badge down); then the poster comments: the "new comments" badge moves up by itself.
  await row.getByRole('link', { name: title }).click();
  await expect(reader.page.getByRole('heading', { level: 1, name: title })).toBeVisible();
  await expect.poll(() => badge(reader.page, 'new-cases-count'), { timeout: 8000 }).toBe(newCasesBefore);
  const commentsBefore = await badge(reader.page, 'new-comments-count');
  await reader.page.waitForTimeout(1000);
  expect((await api(poster.page, `/api/cases/${created.body.id}/comments`, 'POST', { text: 'A live opinion' })).status).toBe(201);

  await expect.poll(() => badge(reader.page, 'new-comments-count'), { timeout: 8000 }).toBe(commentsBefore + 1);
});
