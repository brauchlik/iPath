import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// N1a smoke: the bell's count, the list and its filters, a click marks an item read, "Mark all as read", a message sent from the
// person card on a case page (About this case) that the recipient sees as plain text and deletes, and the profile switch that
// takes "Send message" off the card. A fresh member of the default community, so only this test's messages reach it.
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

test('bell, filters, mark read, mark all, a message from the card, delete, and the preference', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'n1a');
  const page = member.page;
  const groups = (await api<Group[]>(page, '/api/groups')).body;
  const group = groups.find((g) => g.access.isMember);
  if (!group) throw new Error('the new member is in no group');

  // The member's own published case (no blind opinions), a comment by the admin on it: one case event for the member.
  const title = `N1a smoke ${Date.now().toString(36)}`;
  const created = await api<{ id: string; version: number }>(page, `/api/groups/${group.id}/cases`, 'POST', { title, blindOpinions: false });
  expect(created.status).toBe(201);
  expect((await api(page, `/api/cases/${created.body.id}/publish`, 'POST', { version: created.body.version })).status).toBe(200);
  expect((await api(admin, `/api/cases/${created.body.id}/comments`, 'POST', { text: 'A comment by the admin' })).status).toBe(201);

  // The admin opens the case page, clicks the sender's name and sends a message about this case from the card.
  await admin.goto(`/cases/${created.body.id}`);
  await admin.getByTestId('person-name').filter({ hasText: member.userName }).first().click();
  const card = admin.getByTestId('person-card');
  await expect(card).toBeVisible();
  await card.getByTestId('person-card-message').click();
  await expect(card.getByTestId('message-hint')).toHaveText('Messages are not private; for confidential matters use your own channels.');
  await expect(card.getByTestId('message-about')).toBeChecked();
  const text = 'Please look at <b>stain</b> <img src=x onerror="window.hacked=1">';
  await card.getByTestId('message-text').fill(text);
  await card.getByTestId('message-send').click();
  await expect(card.getByTestId('message-sent')).toHaveText('Sent');
  await expect(card).toBeHidden();

  // The recipient: the bell shows the server's unread count; the list holds the message (newest) and the case event. Specs running
  // at the same time may publish cases in the default community's groups (a "new case" for this member too), so counts are relative.
  const unread = async () => (await api<{ total: number }>(page, '/api/notifications/unread-count')).body.total;
  await page.goto('/');
  expect(await unread()).toBeGreaterThanOrEqual(2);
  await expect(page.getByTestId('bell-count')).toHaveText(/^[2-9]\d*$/);
  await page.getByTestId('bell').click();
  const panel = page.getByTestId('notification-panel');
  const items = panel.getByTestId('notification');
  const message = items.filter({ has: page.getByTestId('notification-text') });
  const comment = items.filter({ hasText: `commented on ${title}` });
  // Not items.first(): a "new case" of another spec may have arrived after the message.
  await expect(message).toHaveCount(1);
  await expect(message).toHaveAttribute('data-kind', 'Message');
  await expect(message.getByTestId('notification-text')).toHaveText(text);
  await expect(message.getByTestId('notification-text').locator('*')).toHaveCount(0);
  await expect(panel.locator('img')).toHaveCount(0);
  expect(await page.evaluate(() => (window as unknown as { hacked?: number }).hacked)).toBeUndefined();
  await expect(message.getByRole('link', { name: `About: ${title}` })).toBeVisible();
  await expect(comment).toHaveAttribute('data-kind', 'CaseComment');

  await panel.getByTestId('notifications-filter-Messages').click();
  await expect(items).toHaveCount(1);
  await expect(items.first()).toHaveAttribute('data-kind', 'Message');
  await panel.getByTestId('notifications-filter-Cases').click();
  await expect(comment).toHaveCount(1);
  await expect(message).toHaveCount(0);

  // A click marks it read; the server's count drops by one.
  await panel.getByTestId('notifications-filter-All').click();
  // The message count, not the total: "new case" notes of other specs arrive and add to the total meanwhile.
  const unreadMessages = async () => (await api<{ messages: number }>(page, '/api/notifications/unread-count')).body.messages;
  const messages = await unreadMessages();
  await message.getByTestId('notification-text').click();
  await expect(message).toHaveAttribute('data-read', 'true');
  await expect.poll(unreadMessages).toBe(messages - 1);

  // The recipient deletes the message: gone from the list and from the server.
  await message.getByTestId('notification-delete').click();
  await expect(message).toHaveCount(0);
  expect((await api<{ items: unknown[] }>(page, '/api/notifications?filter=Messages')).body.items).toHaveLength(0);

  await panel.getByTestId('notifications-mark-all').click();
  await expect(comment).toHaveAttribute('data-read', 'true');
  await expect(items.and(page.locator('[data-read="false"]'))).toHaveCount(0);

  // The switch "Allow in-app messages" off: the card no longer offers "Send message", and the server refuses.
  await page.goto('/profile');
  await page.getByTestId('profile-allow-messages').uncheck();
  await page.getByTestId('profile-save').click();
  await expect(page.getByTestId('profile-message')).toHaveText('Profile saved.');
  await admin.goto(`/cases/${created.body.id}`);
  await admin.getByTestId('person-name').filter({ hasText: member.userName }).first().click();
  await expect(card.getByTestId('person-card-name')).toBeVisible();
  await expect(card.locator('[aria-busy="true"]')).toHaveCount(0);
  await expect(card.getByTestId('person-card-message')).toHaveCount(0);
  expect((await api(admin, `/api/users/${member.userId}/messages`, 'POST', { text: 'Hi' })).status).toBe(403);
});
