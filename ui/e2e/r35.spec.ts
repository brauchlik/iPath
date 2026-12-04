import { expect, test } from '@playwright/test';
import { seededMember, signInThroughUi } from './helpers';

// R35, the "not set" half: while no front page text exists (the run's database is fresh and only the global-state specs save one, after
// every spec here), the signed-in Home shows no front page block, no heading and no empty card. The "set" half is in global-state/ct1.ts.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(2 * 60_000);

test('signed-in Home: no front page text set, no front page block', async ({ page }) => {
  expect((await page.request.get('/api/pages/front')).status()).toBe(404);
  const member = seededMember();
  await page.goto('/login');
  await signInThroughUi(page, member.email, member.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  await expect(page.getByTestId('communities')).toBeVisible();
  await expect(page.getByTestId('front-block')).toHaveCount(0);
  await expect(page.getByRole('heading', { level: 2, name: 'Welcome to iPath' })).toHaveCount(0);
});
