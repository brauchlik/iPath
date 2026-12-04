import { readFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// FB1 smoke: avatar menu → dialog → "Show what is sent" → Send → thanks; then the admin's list, the badge, export (selected, then all), the
// exported mark, and delete with a confirmation. A fresh member, so the texts are this test's own.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

interface Group { id: string; access: { isMember: boolean } }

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

test('give feedback, then export and delete it as the admin', async ({ browser, browserName }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'fb1');
  const page = member.page;
  const group = (await api<Group[]>(page, '/api/groups')).body.find((g) => g.access.isMember);
  if (!group) throw new Error('the new member is in no group');
  const title = `FB1 smoke case ${Date.now().toString(36)}`;
  const created = await api<{ id: string; version: number }>(page, `/api/groups/${group.id}/cases`, 'POST', { title, blindOpinions: false });
  expect((await api(page, `/api/cases/${created.body.id}/publish`, 'POST', { version: created.body.version })).status).toBe(200);
  const tag = Date.now().toString(36);
  const text = `The grey box <b>${tag}</b> <img src=x onerror="window.hacked=1">`;

  // The member: avatar menu, the dialog, what is sent, Send, thanks.
  await page.goto(`/cases/${created.body.id}`);
  await page.getByRole('button', { name: 'Account menu' }).click();
  await page.getByTestId('give-feedback').click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByRole('heading', { name: 'Give feedback' })).toBeVisible();
  await expect(dialog.getByTestId('feedback-send')).toBeDisabled();
  await dialog.getByTestId('feedback-text').fill(text);
  await dialog.getByTestId('feedback-show').click();
  const sent = dialog.getByTestId('feedback-context');
  await expect(sent).toContainText(`/cases/${created.body.id}`);
  await expect(sent).toContainText(browserName === 'firefox' ? 'Firefox' : 'Chrome');
  await expect(sent).toContainText('Anna Keller');
  await expect(sent).not.toContainText(title);
  await dialog.getByTestId('feedback-send').click();
  await expect(page.getByTestId('feedback-thanks')).toHaveText("Thanks, we'll look at it.");
  await expect(dialog).toBeHidden({ timeout: 8_000 });
  expect(await page.evaluate(() => (window as unknown as { hacked?: number }).hacked)).toBeUndefined();

  // The member may not read the list.
  expect((await api(page, '/api/admin/feedback/new-count')).status).toBe(403);

  // A developer who is no admin (the architect, 7 Nov): the sidebar entry with the badge, the list, no Groups or Communities links, nothing about replies.
  const grant = await api(admin, `/api/admin/users/${member.userId}/roles/Developer`, 'PUT');
  expect(grant.status).toBe(204);
  await page.goto('/admin/feedback');
  await expect(page.getByTestId('nav-admin-feedback')).toBeVisible();
  await expect(page.getByTestId('nav-admin-groups')).toHaveCount(0);
  await expect(page.getByTestId('nav-admin-communities')).toHaveCount(0);
  await expect(page.getByTestId('new-feedback-count')).toBeVisible();
  await expect(page.getByTestId('admin-crumb').locator('a')).toHaveCount(0);
  await expect(page.getByTestId('feedback-export-all')).toBeEnabled();
  await expect(page.getByTestId('admin-feedback-table')).toContainText(member.userName);
  expect(await page.getByText('may answer').count()).toBe(0);

  // The admin: the badge, the list (plain text, newest first), export selected, the exported mark.
  await admin.goto('/admin/feedback');
  const badge = admin.getByTestId('new-feedback-count');
  await expect(badge).toBeVisible();
  const before = Number(await badge.textContent());
  const searched = admin.waitForResponse((r) => r.url().endsWith('/api/admin/feedback/search') && (r.request().postData() ?? '').includes(tag));
  await admin.getByTestId('admin-feedback-search').fill(tag);
  await searched;
  const rows = admin.getByTestId('admin-feedback-table').locator('tbody tr');
  await expect(rows).toHaveCount(1);
  await expect(rows.first()).toContainText(member.userName);
  await expect(rows.first().getByTestId('feedback-text-cell')).toHaveText(text);
  await expect(rows.first().getByTestId('feedback-text-cell').locator('*')).toHaveCount(0);
  await expect(admin.locator('img[src="x"]')).toHaveCount(0);
  await expect(admin.getByTestId('feedback-export-selected')).toBeDisabled();
  await rows.first().getByTestId('feedback-pick').check();
  await expect(admin.getByTestId('feedback-selinfo')).toHaveText('1 selected');

  const selectedDownload = admin.waitForEvent('download');
  await admin.getByTestId('feedback-export-selected').click();
  const zip = await selectedDownload;
  expect(zip.suggestedFilename()).toMatch(/^feedback-\d{4}-\d{2}-\d{2}\.zip$/);
  expect(readFileSync((await zip.path())!).subarray(0, 2).toString('latin1')).toBe('PK');
  await expect(rows.first().getByTestId('feedback-exported')).toBeVisible();
  if (before - 1 > 0) await expect(badge).toHaveText(String(before - 1));
  else await expect(badge).toBeHidden();

  // Export all not yet exported: the button carries the count.
  if (before - 1 > 0) {
    await expect(admin.getByTestId('feedback-export-all')).toContainText(`· ${before - 1}`);
  }

  // Delete selected… asks first; Cancel keeps the row, Delete removes it.
  await rows.first().getByTestId('feedback-pick').check();
  await admin.getByTestId('feedback-delete').click();
  await expect(admin.getByTestId('confirm-message')).toContainText('Delete 1 selected for good?');
  await admin.getByTestId('confirm-cancel').click();
  await expect(rows).toHaveCount(1);
  await admin.getByTestId('feedback-delete').click();
  await admin.getByTestId('confirm-ok').click();
  await expect(admin.getByTestId('admin-feedback-empty')).toBeVisible();
  await expect(admin.getByTestId('admin-feedback-count')).toHaveText('0');
});
