import { expect, test, type Page } from '@playwright/test';
import { adminPage, newGroup, newMember } from '../d1Helpers';

// E2E1: loaded by terms-change-global.spec.ts, which runs in the terms-change project, alone, after the others (playwright.config.ts).
// Read-only mode answers 503 to every member write of a spec running at the same time, and the languages and the contact are system-wide.
// S1 smoke (Chromium): the System page (settings, languages, event log, server), read-only mode with its band and the server's 503, the
// group settings panel sending ONE request, and the community's grace time. Fresh synthetic members; the settings are put back at the end.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const status = (page: Page, path: string, method: string, body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => (await fetch(p, { method: m, headers: { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) })).status, { p: path, m: method, b: body });

test('system page: settings save, languages offered, event log and server (secrets masked)', async ({ browser }) => {
  const admin = await adminPage(browser);
  await admin.getByTestId('nav-admin-system').click();
  await expect(admin.getByRole('heading', { level: 1, name: 'System' })).toBeVisible();
  await expect(admin.getByTestId('admin-system-tabs').getByRole('tab')).toHaveText(['Settings', 'Languages', 'Event log', 'Value sets', 'API tokens', 'Server']);

  try {
    await admin.getByTestId('system-contact').fill('help@example.com');
    await admin.getByTestId('system-draft-days').fill('14');
    await admin.getByTestId('system-save').click();
    await expect(admin.getByTestId('system-message')).toHaveText('Saved.');
    await admin.reload();
    await expect(admin.getByTestId('system-contact')).toHaveValue('help@example.com');
    await expect(admin.getByTestId('system-draft-days')).toHaveValue('14');
    await admin.goto('/help');
    await expect(admin.getByTestId('help-contact')).toContainText('help@example.com');
    await admin.goto('/admin/system/languages');

    await admin.getByTestId('tab-languages').click();
    await expect(admin.getByTestId('language-switch-en')).toBeDisabled();
    await expect(admin.getByTestId('language-share-de')).toHaveText(/\d+ %/);
    await admin.getByTestId('language-switch-fr').click();
    await admin.getByTestId('languages-save').click();
    await expect(admin.getByTestId('languages-message')).toHaveText('Saved.');
    await expect(admin.getByTestId('language').filter({ visible: true }).locator('option')).toHaveText(['English', 'Deutsch']);

    await admin.getByTestId('tab-events').click();
    await expect(admin.getByTestId('system-events-table')).toBeVisible();
    await expect(admin.getByTestId('period-30d')).toHaveAttribute('aria-pressed', 'true');
    await admin.getByTestId('period-today').click();
    await expect(admin.getByTestId('period-today')).toHaveAttribute('aria-pressed', 'true');
    await expect(admin.getByTestId('system-events-table')).toBeVisible();
    await expect(admin.getByTestId('system-events-table')).toContainText('SettingsChanged');
    await admin.getByTestId('chip-SystemSettings').click();
    await expect(admin.getByTestId('system-events-table').getByRole('row').nth(1)).toContainText('SettingsChanged');

    await admin.getByTestId('tab-server').click();
    await expect(admin.getByTestId('server-version')).not.toBeEmpty();
    await admin.getByTestId('server-config').locator('summary').click();
    await expect(admin.getByTestId('server-key-Mail:Password')).toBeVisible();
    await expect(admin.getByTestId('server-config')).not.toContainText('Pathology');
  } finally {
    await admin.goto('/admin/system/settings');
    await admin.getByTestId('system-contact').fill('');
    await admin.getByTestId('system-draft-days').fill('30');
    await admin.getByTestId('system-save').click();
    await expect(admin.getByTestId('system-message')).toHaveText('Saved.');
    await admin.getByTestId('tab-languages').click();
    await admin.getByTestId('language-switch-fr').click();
    await admin.getByTestId('languages-save').click();
    await expect(admin.getByTestId('languages-message')).toHaveText('Saved.');
  }
});

test('a member sees no System link and the page is not found for them', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 's1plain');

  await expect(member.page.getByTestId('nav-admin-system')).toHaveCount(0);
  await member.page.goto('/admin/system');
  await expect(member.page.getByText('Page not found')).toBeVisible();
  expect(await status(member.page, '/api/admin/server', 'GET')).toBe(403);
  expect(await status(member.page, '/api/admin/events/search', 'POST', {})).toBe(403);
});

test('read-only mode: the band shows, the server refuses a member, the admin is exempt, and it ends again', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 's1ro');
  await admin.goto('/admin/system/settings');
  try {
    await admin.getByTestId('system-read-only').click();
    await admin.getByTestId('system-band-message').fill('Moving the server until 14:00.');
    await admin.getByTestId('system-save').click();
    await expect(admin.getByTestId('system-message')).toHaveText('Saved.');
    await expect(admin.getByTestId('readonly-band')).toContainText('Moving the server until 14:00.');

    await member.page.reload();
    await expect(member.page.getByTestId('readonly-band')).toContainText('Moving the server until 14:00.');
    expect(await status(member.page, '/api/feedback', 'POST', { text: 'x', context: { commit: 'abc' } })).toBe(503);
    await member.page.goto('/profile');
    await expect(member.page.getByTestId('profile-panel')).toBeVisible();
    await member.page.getByTestId('profile-phone').fill('0123');
    await member.page.getByTestId('profile-save').click();
    await expect(member.page.getByTestId('profile-message')).toBeVisible();
    expect(await status(admin, '/api/feedback', 'POST', { text: 'The admin may still write', context: { commit: 'abc' } })).toBe(204);
  } finally {
    await admin.goto('/admin/system/settings');
    const on = await admin.getByTestId('system-read-only').getAttribute('aria-checked');
    if (on === 'true') await admin.getByTestId('system-read-only').click();
    await admin.getByTestId('system-band-message').fill('');
    await admin.getByTestId('system-save').click();
    await expect(admin.getByTestId('system-message')).toHaveText('Saved.');
  }

  await expect(admin.getByTestId('readonly-band')).toHaveCount(0);
  expect(await status(member.page, '/api/feedback', 'POST', { text: 'works again', context: { commit: 'abc' } })).toBe(204);
});

test('group settings: two settings changed are saved with ONE request', async ({ browser }) => {
  const admin = await adminPage(browser);
  const groupId = await newGroup(admin, `S1 settings ${Date.now().toString(36)}`);
  const puts: string[] = [];
  admin.on('request', (request) => {
    if (request.method() === 'PUT' && request.url().includes(`/api/groups/${groupId}`)) puts.push(new URL(request.url()).pathname);
  });

  await admin.goto(`/admin/groups/${groupId}`);
  await admin.locator('#set-description').fill(`One request ${Date.now()}`);
  await admin.locator('#set-caseTemplate').fill('Patient:\nQuestion:');
  await admin.getByTestId('settings-save').click();
  await expect(admin.getByTestId('settings-saved')).toBeVisible();
  expect(puts).toEqual([`/api/groups/${groupId}/settings`]);

  await admin.locator('#set-description').fill('');
  await admin.locator('#set-caseTemplate').fill('');
  await admin.getByTestId('settings-save').click();
  await expect(admin.getByTestId('settings-saved')).toBeVisible();
  expect(puts).toEqual([`/api/groups/${groupId}/settings`, `/api/groups/${groupId}/settings`]);
});

test('community settings: the grace time is saved with the community in one request and shown again', async ({ browser }) => {
  const admin = await adminPage(browser);
  const registration = await admin.evaluate(async () => (await (await fetch('/api/registration')).json()) as { id: string });
  await admin.goto(`/admin/communities/${registration.id}`);
  await admin.getByTestId('community-grace').fill('2');
  await admin.getByTestId('community-grace-unit').selectOption('hours');
  await admin.getByTestId('community-save').click();
  await expect(admin.getByTestId('admin-message')).toBeVisible();
  await admin.reload();
  await expect(admin.getByTestId('community-grace')).toHaveValue('2');
  await expect(admin.getByTestId('community-grace-unit')).toHaveValue('hours');

  await admin.getByTestId('community-grace').fill('');
  await admin.getByTestId('community-save').click();
  await expect(admin.getByTestId('admin-message')).toBeVisible();
  await admin.reload();
  await expect(admin.getByTestId('community-grace')).toHaveValue('');
});
