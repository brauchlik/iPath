import { expect, test } from '@playwright/test';
import { adminPage, newGroup } from './d1Helpers';

// WIZ4 in the browser (Chromium): the group setting "Case wizard (Simple / Forms)" is gone from the settings page; the other settings still save.
test.use({ locale: 'en-GB' });

test('group settings: no Case wizard control; the description and the case types still save in one request', async ({ browser }) => {
  const admin = await adminPage(browser);
  const groupId = await newGroup(admin, `WIZ4 settings ${Date.now().toString(36)}`);
  const puts: string[] = [];
  admin.on('request', (request) => {
    if (request.method() === 'PUT' && request.url().includes(`/api/groups/${groupId}`)) puts.push(new URL(request.url()).pathname);
  });

  await admin.goto(`/admin/groups/${groupId}`);
  await expect(admin.locator('#set-description')).toBeVisible();
  await expect(admin.locator('[data-setting="caseTypes"]')).toBeVisible();
  await expect(admin.locator('[data-setting="wizardKind"]')).toHaveCount(0);
  await expect(admin.getByText('Case wizard', { exact: true })).toHaveCount(0);

  await admin.locator('#set-description').fill('Synthetic description.');
  await admin.locator('#set-caseTypes').fill('Core biopsy\nFNA');
  await admin.getByTestId('settings-save').click();
  await expect(admin.getByTestId('settings-saved')).toBeVisible();
  expect(puts).toEqual([`/api/groups/${groupId}/settings`]);

  await admin.reload();
  await expect(admin.locator('#set-description')).toHaveValue('Synthetic description.');
  await expect(admin.locator('#set-caseTypes')).toHaveValue('Core biopsy\nFNA');
  const group = await admin.evaluate(async (id) => (await fetch(`/api/groups/${id}`)).json() as Promise<Record<string, unknown>>, groupId);
  expect(group).not.toHaveProperty('wizardKind');
});
