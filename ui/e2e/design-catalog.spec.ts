import { expect, test } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';

test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });

const sections = ['shell', 'window', 'grid', 'settings', 'members', 'profile', 'person', 'badges', 'pairing', 'loading', 'savebar'];

test('/dev/design: the catalog loads and shows every section, light and dark', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();

  await page.goto('/dev/design');

  await expect(page.getByRole('heading', { level: 1, name: 'Design catalog' })).toBeVisible();
  for (const id of sections) {
    await expect(page.getByTestId(`cat-${id}`)).toBeVisible();
  }
  await expect(page.getByTestId('catalog-grid')).toContainText('Ada Lovelace');
  await expect(page.getByTestId('cat-members')).toContainText('Grace Hopper');
  await expect(page.getByTestId('cat-user-groups-grid')).toContainText('Sample consultations');
  await expect(page.getByTestId('cat-user-groups-grid').getByTestId('banned-in-community')).toBeVisible();
  await expect(page.getByTestId('cat-community-members-grid')).toContainText('Ada Lovelace');
  await expect(page.getByTestId('cat-profile').getByRole('textbox').first()).toHaveValue('Grace');

  const shots = process.env.IPATH_DS0_SHOTS;
  for (const theme of ['light', 'dark']) {
    await page.getByTestId('theme-toggle').getByRole('button', { name: theme === 'light' ? 'Light' : 'Dark' }).click();
    await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
    if (shots) await page.screenshot({ path: `${shots}/design-${theme}-1280.png`, fullPage: true });
  }
});

test('/dev/design: a signed-out visitor gets "page not found"', async ({ page }) => {
  await page.goto('/dev/design');

  await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
});
