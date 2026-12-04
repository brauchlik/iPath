import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';
import { e2e } from './ports.mjs';

// Admin P1 smoke: every page of the new frame and of the admin area opens for the seeded admin (who is also a developer), the
// profile panel saves, and the user page shows its four groups. With IPATH_SCREENS_DIR set it takes one screenshot per page.
const dir = process.env.IPATH_SCREENS_DIR;
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });

async function shot(page: Page, name: string) {
  if (!dir) return;
  mkdirSync(dir, { recursive: true });
  await page.screenshot({ path: join(dir, `${name}.png`), fullPage: true });
}

test('admin p1: every page of the frame and the admin area opens', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();

  const side = page.getByTestId('sidebar');
  await expect(side.getByTestId('nav-heading-me')).toHaveText('Me');
  await expect(side.getByTestId('nav-heading-admin')).toBeVisible();
  await expect(side.getByTestId('nav-heading-dev')).toBeVisible();
  await expect(page.getByTestId('util-tab')).toBeVisible();
  await expect(side.locator('.side-groups')).toHaveCount(0);
  await shot(page, 'p1-00-home-frame');

  await page.getByTestId('nav-groups').click();
  await expect(page.getByTestId('my-groups-table')).toBeVisible();
  await shot(page, 'p1-01-my-groups');
  await page.getByTestId('nav-new-cases').click();
  await expect(page.getByRole('heading', { level: 1, name: 'New cases' })).toBeVisible();
  await expect(page.getByTestId('case-list').or(page.getByTestId('case-empty'))).toBeVisible();
  await shot(page, 'p1-02-new-cases');
  await page.getByTestId('nav-new-comments').click();
  await expect(page.getByTestId('case-list').or(page.getByTestId('case-empty'))).toBeVisible();
  await shot(page, 'p1-03-new-comments');
  await page.getByTestId('nav-my-cases').click();
  await expect(page.getByTestId('case-list').or(page.getByTestId('case-empty'))).toBeVisible();
  await shot(page, 'p1-04-my-cases');
  await page.getByTestId('nav-drafts').click();
  await expect(page.getByRole('heading', { level: 1, name: 'My drafts & unpublished' })).toBeVisible();
  await shot(page, 'p1-05-my-drafts');

  await page.getByTestId('nav-profile').click();
  await expect(page.getByTestId('profile-panel')).toBeVisible();
  await page.getByTestId('profile-phone').fill('000 00 00');
  await page.getByTestId('profile-save').click();
  await expect(page.getByTestId('profile-message')).toHaveText('Profile saved.');
  await shot(page, 'p1-06-my-profile');

  await page.getByTestId('nav-admin-users').click();
  await expect(page.getByTestId('admin-users-table')).toBeVisible();
  await expect(page.getByTestId('chip-all')).toBeVisible();
  await expect(page.getByTestId('admin-users-search')).toBeVisible();
  await page.getByTestId('admin-users-search').fill('zzz-no-such-user');
  await expect(page.getByTestId('admin-users-empty')).toBeVisible();
  await page.getByTestId('admin-users-search').fill('');
  await expect(page.getByTestId('admin-users-table')).toBeVisible();
  await shot(page, 'p1-07-users');
  await page.getByTestId('chip-admin').click();
  await expect(page).toHaveURL(/f=admin/);
  await expect(page.getByTestId('admin-users-table')).toBeVisible();
  await page.getByTestId('admin-users-table').getByRole('link').first().click();
  await expect(page.getByTestId('tab-account')).toHaveText('Account & profile');
  for (const group of ['account', 'profile']) {
    await expect(page.getByTestId(`group-${group}`)).toBeVisible();
  }
  await expect(page.getByTestId('profile-panel')).toBeVisible();
  await shot(page, 'p1-08-user-detail');
  await page.getByTestId('tab-communities').click();
  await expect(page).toHaveURL(/\/admin\/users\/[^/]+\/communities$/);
  await expect(page.getByTestId('user-communities-grid')).toBeVisible();
  await shot(page, 'p1-08b-user-communities');
  await page.getByTestId('tab-groups').click();
  await expect(page).toHaveURL(/\/groups$/);
  await expect(page.getByTestId('user-groups-grid')).toBeVisible();
  await shot(page, 'p1-08c-user-groups');
  await page.getByTestId('tab-notifications').click();
  await expect(page.getByTestId('not-built')).toBeVisible();
  await page.reload();
  await expect(page.getByTestId('panel-notifications')).toBeVisible();

  await page.getByTestId('nav-admin-groups').click();
  await expect(page.getByTestId('admin-groups-table')).toBeVisible();
  await expect(page.getByTestId('admin-groups-search')).toBeVisible();
  await page.getByTestId('admin-groups-search').fill('zzz-no-such-group');
  await expect(page.getByTestId('admin-groups-empty')).toBeVisible();
  await page.getByTestId('admin-groups-search').fill('');
  await expect(page.getByTestId('admin-groups-table')).toBeVisible();
  await shot(page, 'p1-09-groups');
  await page.getByTestId('admin-groups-table').getByRole('link').first().click();
  await expect(page.getByTestId('admin-group-title')).toBeVisible();

  await page.getByTestId('nav-admin-communities').click();
  await expect(page.getByTestId('admin-communities-table')).toBeVisible();
  await shot(page, 'p1-10-communities');
  await page.getByTestId('admin-communities-table').getByRole('link').first().click();
  await expect(page.getByTestId('admin-community-title')).toBeVisible();

  await page.getByTestId('nav-admin-questionnaires').click();
  await expect(page.getByTestId('admin-questionnaires-count')).toBeVisible();
  await shot(page, 'p1-11-questionnaires');

  await page.getByTestId('nav-heading-dev').click();
  await expect(page.getByTestId('nav-mailbox')).toHaveAttribute('href', new RegExp(`:${e2e.mailpitHttpPort}`));
  await page.getByTestId('nav-dev').click();
  await expect(page.getByRole('heading', { level: 1, name: 'Developer tools' })).toBeVisible();

  await page.getByTestId('util-about').click();
  await expect(page.getByRole('heading', { level: 1, name: 'About iPath' })).toBeVisible();
  await page.getByTestId('util-help').click();
  await expect(page.getByRole('heading', { level: 1, name: 'Help and news' })).toBeVisible();
});
