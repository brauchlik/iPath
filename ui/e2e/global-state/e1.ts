import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from '../d1Helpers';
import { e2e } from '../ports.mjs';
import { seededAdmin } from '../helpers';

// E2E1: loaded by terms-change-global.spec.ts, which runs in the terms-change project, alone, after the others (playwright.config.ts).
// Pausing the mail queue and changing the mail settings hold back the confirm mails of every spec registering at the same time.
// E1 smoke (Chromium): Administration > Email, Sending and Settings (mockup 19). The sending card (pause, resume, send now), the log, the test
// mail to the admin's own address (it arrives in Mailpit), and the Settings tab with the write-only password. The settings are put back at the
// end. A fake password only; nothing real.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const SECRET = 'Fake-E2E-Smtp-Secret-1!';

const status = (page: Page, path: string, method: string, body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => (await fetch(p, { method: m, headers: { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) })).status, { p: path, m: method, b: body });

async function mailsTo(address: string): Promise<{ ID: string; Subject: string }[]> {
  const search = await fetch(`${e2e.mailpitUrl}/api/v1/search?query=${encodeURIComponent(`to:"${address}"`)}`);
  return ((await search.json()) as { messages: { ID: string; Subject: string }[] }).messages ?? [];
}

test('email page: sending card, pause and resume, log, and the test mail arrives at my own address', async ({ browser }) => {
  const admin = await adminPage(browser);
  await newMember(browser, admin, 'e1log');
  await admin.getByTestId('nav-admin-email').click();
  await expect(admin.getByRole('heading', { level: 1, name: 'Email' })).toBeVisible();
  await expect(admin.getByTestId('admin-email-tabs').getByRole('tab')).toHaveText(['Sending', 'Settings']);
  await expect(admin.getByTestId('mail-card')).toBeVisible();
  await expect(admin.getByTestId('mail-switch')).toHaveAttribute('aria-checked', 'true');

  try {
    await admin.getByTestId('mail-switch').click();
    await expect(admin.getByTestId('mail-paused-band')).toContainText('Sending is paused');
    await expect(admin.getByTestId('mail-switch')).toHaveAttribute('aria-checked', 'false');
    await expect(admin.getByTestId('mail-send-now')).toBeDisabled();

    await admin.getByTestId('mail-part-test').click();
    await admin.getByTestId('mail-test-text').fill('E1 smoke test, sent while paused.');
    await admin.getByTestId('mail-test-send').click();
    await expect(admin.getByTestId('mail-test-result')).toContainText(seededAdmin().email);
    await expect.poll(async () => (await mailsTo(seededAdmin().email)).some((m) => m.Subject === 'iPath test mail'), { timeout: 20_000 }).toBe(true);

    await admin.getByTestId('mail-switch').click();
    await expect(admin.getByTestId('mail-paused-band')).toHaveCount(0);
    await expect(admin.getByTestId('mail-send-now')).toBeEnabled();
    await admin.getByTestId('mail-send-now').click();
    await expect(admin.getByTestId('mail-message')).toContainText('The queue goes out now');

    await admin.getByTestId('mail-part-log').click();
    await expect(admin.getByTestId('mail-log-table')).toBeVisible();
    await admin.getByTestId('chip-Sent').click();
    await expect(admin.getByTestId('mail-log-table')).toContainText('Confirm');
    await admin.getByTestId('mail-part-suspended').click();
    await expect(admin.getByTestId('mail-suspended-none')).toBeVisible();
  } finally {
    await admin.goto('/admin/email/sending');
    if ((await admin.getByTestId('mail-switch').getAttribute('aria-checked')) === 'false') await admin.getByTestId('mail-switch').click();
  }
});

test('email settings: the password is write-only, a save sends one request, and clearing returns to the server configuration', async ({ browser }) => {
  const admin = await adminPage(browser);
  await admin.goto('/admin/email/settings');
  await expect(admin.getByTestId('mail-settings')).toBeVisible();
  const sent: string[] = [];
  admin.on('request', (r) => {
    if (r.url().endsWith('/api/admin/mail/settings') && r.method() === 'PUT') sent.push(r.postData() ?? '');
  });

  try {
    await admin.getByTestId('mail-from-name').fill('E1 Smoke');
    await admin.getByTestId('mail-from-address').fill('e1-smoke@example.com');
    await admin.getByTestId('mail-host').fill('127.0.0.1');
    await admin.getByTestId('mail-port').fill(String(e2e.mailpitSmtpPort));
    await admin.getByTestId('mail-security').selectOption('None');
    await admin.getByTestId('mail-password').fill(SECRET);
    await admin.getByTestId('mail-settings-save').click();
    await admin.getByTestId('confirm-ok').click(); // SETSRC1: page values replace the server configuration
    await expect(admin.getByTestId('mail-settings-message')).toHaveText('Saved.');
    expect(sent).toHaveLength(1);
    expect(sent[0]).toContain(SECRET);

    await admin.reload();
    await expect(admin.getByTestId('mail-from-address')).toHaveValue('e1-smoke@example.com');
    await expect(admin.getByTestId('mail-password-state')).toContainText('set');
    await expect(admin.getByTestId('mail-password')).toHaveCount(0);
    expect(await admin.content()).not.toContain(SECRET);
    const body = await admin.evaluate(async () => (await fetch('/api/admin/mail/settings')).text());
    expect(body).not.toContain(SECRET);
    expect(body).toContain('"passwordSet":true');
    await expect(admin.getByTestId('mail-settings-source')).toContainText('In use: Admin page');

    await admin.getByTestId('mail-password-clear').click();
    await admin.getByTestId('mail-from-name').fill('');
    await admin.getByTestId('mail-from-address').fill('');
    await admin.getByTestId('mail-host').fill('');
    await admin.getByTestId('mail-settings-save').click();
    await expect(admin.getByTestId('mail-settings-message')).toHaveText('Saved.');
    await expect(admin.getByTestId('mail-password-state')).toHaveText('not set');
    await expect(admin.getByTestId('mail-settings-source')).toContainText('In use: Server configuration');
  } finally {
    const body = await admin.evaluate(async () => (await (await fetch('/api/admin/mail/settings')).json()) as { host: string | null; version: string });
    if (body.host !== null) {
      await admin.evaluate(async (version) => fetch('/api/admin/mail/settings', {
        method: 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ version, host: null, port: null, security: null, userName: null, fromAddress: null, fromName: null, replyTo: null, clearPassword: true }),
      }), body.version);
    }
  }
});

test('a member sees no Email link, the page is not found for them, and the server refuses every call', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'e1plain');

  await expect(member.page.getByTestId('nav-admin-email')).toHaveCount(0);
  await member.page.goto('/admin/email');
  await expect(member.page.getByText('Page not found')).toBeVisible();
  expect(await status(member.page, '/api/admin/mail/settings', 'GET')).toBe(403);
  expect(await status(member.page, '/api/admin/mail/pause', 'POST')).toBe(403);
  expect(await status(member.page, '/api/admin/mail/log/search', 'POST', {})).toBe(403);
  expect(await status(member.page, '/api/admin/mail/test', 'POST', {})).toBe(403);
});
