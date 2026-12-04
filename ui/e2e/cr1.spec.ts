import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';

// CR1 smoke: the owner starts a room from a case, a second user joins by the link and follows, the pointer is taken over, the owner
// switches the case, a guest joins by a link and can open nothing else, and the owner's leave warns. Synthetic members only.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

const post = (page: Page, path: string, body?: unknown) =>
  page.evaluate(async ({ p, b }) => {
    const response = await fetch(p, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    return { status: response.status, body: response.headers.get('Content-Type')?.includes('json') ? await response.json() : null };
  }, { p: path, b: body });

test('case room: start, join, take over, switch, guest isolation, owner leave warning', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { normalCaseId, groupId } = await sampleCases(admin);
  const secondId = await ownPublishedCase(admin, groupId, 'Room second case');

  const started = await post(admin, '/api/rooms', { caseId: normalCaseId });
  expect(started.status).toBe(201);
  const roomId = (started.body as { roomId: string }).roomId;
  await admin.goto(`/rooms/${roomId}`);
  await expect(admin.getByTestId('room-count')).toHaveText('1');
  await expect(admin.getByTestId('room-share-note')).toBeVisible();

  const member = await newMember(browser, admin, 'cr1m');
  const memberLink = ((await post(admin, `/api/rooms/${roomId}/invite`)).body as { link: string }).link;
  await member.page.goto(new URL(memberLink).pathname + new URL(memberLink).hash);
  await expect(member.page).toHaveURL(new RegExp(`/rooms/${roomId}$`));
  await expect(member.page.getByTestId('room-count')).toHaveText('2');
  await expect(admin.getByTestId('room-count')).toHaveText('2');
  expect(member.page.url()).not.toContain('token');

  await member.page.getByTestId('room-take').click();
  await expect(member.page.getByTestId('room-take')).toHaveClass(/\bon\b/);
  await member.page.getByTestId('room-members').click();
  await expect(member.page.getByTestId('room-participants').getByTestId('room-presenter')).toBeVisible();
  await expect(admin.getByTestId('room-take')).toBeVisible();

  await admin.getByTestId('room-cases').click();
  await admin.getByTestId('room-case-option').filter({ hasText: 'Room second case' }).click();
  await expect(member.page.getByRole('heading', { level: 1, name: 'Room second case' })).toBeVisible();

  const guestContext = await browser.newContext({ locale: 'en-GB' });
  const guest = await guestContext.newPage();
  const guestLink = ((await post(admin, `/api/rooms/${roomId}/invite`)).body as { link: string }).link;
  await guest.goto(new URL(guestLink).pathname + new URL(guestLink).hash);
  await expect(guest.getByRole('heading', { level: 1, name: 'Room second case' })).toBeVisible();
  const denied = await guest.evaluate(async ({ first, second }) => {
    const statuses: number[] = [];
    for (const path of [`/api/cases/${first}`, `/api/cases/${second}`, '/api/groups', '/api/cases', '/api/account/me', '/api/notifications']) {
      statuses.push((await fetch(path)).status);
    }
    return statuses;
  }, { first: normalCaseId, second: secondId });
  expect(denied).toEqual([401, 401, 401, 401, 401, 401]);
  await expect(guest.locator('a[href]')).toHaveCount(0);

  // The owner ends the share for everyone: the confirmation names what ends, the guest's link is dead and the guest is told.
  await admin.getByTestId('room-close').click();
  await expect(admin.getByTestId('room-close-warning')).toContainText('invitation links');
  await admin.getByTestId('room-close-confirm').click();
  await expect(guest.getByTestId('room-closed')).toBeVisible();
  await expect(member.page.getByTestId('room-closed')).toBeVisible();
  const afterClose = await guest.evaluate(async (id) => (await fetch(`/api/rooms/${id}/case-view`)).status, roomId);
  expect(afterClose).toBe(404);
});
