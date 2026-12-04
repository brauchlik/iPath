import { expect, test, type Browser, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';
import { createConfirmedUser, signInThroughUi } from './helpers';

// N1b smoke: the live bell (a message arrives within seconds, faster than the 60 s poll, so only the stream can pass), the
// "Load more" of the list, and the comment box (one line, c opens it, the keys stay in the text, the draft survives a reload, Cancel
// keeps it, Send clears it, sign-out deletes every draft). Fresh synthetic members of the default community.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

interface Group { id: string; access: { isMember: boolean } }
interface Fresh { page: Page; userId: string; userName: string; email: string; password: string }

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

// grant false: the account stays an applicant. A member of the default community also gets a "new case" note for every case another spec
// publishes meanwhile, and each one replaces the toast the live-bell test is watching; messages need no membership.
async function freshMember(browser: Browser, admin: Page, tag: string, grant = true): Promise<Fresh> {
  const page = await (await browser.newContext({ locale: 'en-GB', viewport: { width: 1280, height: 900 } })).newPage();
  const user = await createConfirmedUser(page, tag);
  const userId = await admin.evaluate(async ({ userName, grant }) => {
    const registration = (await (await fetch('/api/registration')).json()) as { id: string };
    const applications = (await (await fetch(`/api/communities/${registration.id}/applications`)).json()) as { id: string; userId: string; userName: string }[];
    const application = applications.find((a) => a.userName === userName);
    if (!application) throw new Error('no application');
    if (grant) {
      const granted = await fetch(`/api/communities/${registration.id}/applications/${application.id}/grant`, { method: 'POST' });
      if (!granted.ok) throw new Error(`grant answered ${granted.status}`);
    }
    return application.userId;
  }, { userName: user.userName, grant });
  await page.goto('/login');
  await signInThroughUi(page, user.email, user.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  return { page, userId, userName: user.userName, email: user.email, password: user.password };
}

test('live bell: a message arrives within seconds, the bell pulses and a note shows it; Load more', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await freshMember(browser, admin, 'n1blive', false);
  const page = member.page;
  await page.goto('/');
  const before = (await api<{ total: number }>(page, '/api/notifications/unread-count')).body.total;
  await page.waitForTimeout(1000);

  expect((await api(admin, `/api/users/${member.userId}/messages`, 'POST', { text: 'Live from the stream' })).status).toBe(204);

  await expect(page.getByTestId('bell-count')).toHaveText(String(before + 1), { timeout: 5000 });
  const note = page.getByTestId('notification-toast');
  await expect(note).toContainText('sent you a message', { timeout: 5000 });
  await expect(page.getByTestId('bell')).toHaveClass(/ping/);
  await expect(note).toContainText('Live from the stream');
  await expect(note).toBeHidden({ timeout: 8000 });
  await expect(page.getByTestId('notifications-unread-Messages')).toHaveCount(0);
  await page.getByTestId('bell').click();
  await expect(page.getByTestId('notifications-unread-Messages')).toHaveText('1');

  // 55 more messages: the first page holds 50, "Load more" brings the rest.
  for (let i = 0; i < 55; i++) {
    expect((await api(admin, `/api/users/${member.userId}/messages`, 'POST', { text: `Bulk ${i}` })).status).toBe(204);
  }

  // The open list reloads once for every arrival (the first page again), so "Load more" is pressed only after the last arrival's note is gone.
  await expect(page.getByTestId('notification-toast')).toContainText('Bulk 54', { timeout: 15_000 });
  await expect(page.getByTestId('notification-toast')).toBeHidden({ timeout: 15_000 });
  await page.getByTestId('notifications-filter-Messages').click();
  const items = page.getByTestId('notification-panel').getByTestId('notification');
  await expect(items).toHaveCount(50);
  await page.getByTestId('notifications-more').click();
  await expect(items).toHaveCount(56);
  await expect(page.getByTestId('notifications-more')).toHaveCount(0);
});

test('comment box: one line, c, keys in the text, kept draft, Cancel, Send, sign-out deletes the drafts', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await freshMember(browser, admin, 'n1bbox');
  const page = member.page;
  const group = (await api<Group[]>(page, '/api/groups')).body.find((g) => g.access.isMember)!;
  const created = await api<{ id: string; version: number }>(page, `/api/groups/${group.id}/cases`, 'POST', { title: `N1b box ${Date.now().toString(36)}`, blindOpinions: false });
  expect((await api(page, `/api/cases/${created.body.id}/publish`, 'POST', { version: created.body.version })).status).toBe(200);
  const caseUrl = `/cases/${created.body.id}`;
  await page.goto(caseUrl);
  const box = page.getByTestId('discussion').getByTestId('comment-box');
  const text = box.locator('textarea');

  await expect(box).not.toHaveClass(/open/);
  await expect(text).toHaveAttribute('placeholder', 'Add a comment…  (press c)');
  const oneLine = (await text.boundingBox())!.height;
  await page.locator('body').press('c');
  await expect(text).toBeFocused();
  await expect(box).toHaveClass(/open/);
  await expect.poll(async () => (await text.boundingBox())!.height).toBeGreaterThan(oneLine * 2);

  // ← → u f c belong to the text while the box has the focus: the address stays, the letters are typed.
  await text.pressSequentially('ufc');
  await text.press('ArrowLeft');
  await text.press('ArrowRight');
  await expect(page).toHaveURL(new RegExp(`${caseUrl}$`));
  await expect(text).toHaveValue('ufc');
  await text.fill('A synthetic draft');
  await expect(box.getByTestId('draft-kept')).toContainText('Draft kept');

  await page.reload();
  await expect(text).toHaveValue('A synthetic draft');
  await box.getByTestId('comment-cancel').click();
  await expect(box).not.toHaveClass(/open/);
  await expect(box.getByTestId('draft-kept')).toBeVisible();

  await text.click();
  await box.getByTestId('comment-send').click();
  await expect(box.getByTestId('comment-send')).toHaveText('✓ Sent');
  await expect(box).not.toHaveClass(/open/);
  await expect(page.getByTestId('comment').filter({ hasText: 'A synthetic draft' })).toHaveCount(1);
  await expect(box.getByTestId('draft-kept')).toHaveCount(0);

  // A new draft, then an explicit sign-out: nothing of it stays in this browser, and it is not there after signing in again.
  await text.click();
  await text.fill('Never seen again');
  await expect(box.getByTestId('draft-kept')).toBeVisible();
  expect(await page.evaluate(() => Object.keys(localStorage).filter((k) => k.startsWith('ipath.draft.')).length)).toBe(1);
  await page.getByTestId('util-signout').click();
  await expect(page).toHaveURL(/\/$/);
  expect(await page.evaluate(() => Object.keys(localStorage).filter((k) => k.startsWith('ipath.draft.')).length)).toBe(0);
  await page.goto('/login');
  await signInThroughUi(page, member.email, member.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  await page.goto(caseUrl);
  await expect(text).toHaveValue('');
});
