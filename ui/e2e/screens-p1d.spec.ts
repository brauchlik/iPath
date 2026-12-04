import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';
import { addLongGroup, dressCase, findCaseIdWithImages } from './p1dCase';

// P1d screenshots for the design review, not a test: runs only with IPATH_SCREENS_DIR set (a folder outside the repo).
// npx playwright test screens-p1d --project=chromium   (with IPATH_SCREENS_DIR=...)
const dir = process.env.IPATH_SCREENS_DIR;
const widths = [390, 1280];
const schemes = ['light', 'dark'] as const;

test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'en-GB' });
test.setTimeout(5 * 60_000);

async function shoot(page: Page, name: string, prepare: (width: number) => Promise<void>) {
  for (const scheme of schemes) {
    await page.emulateMedia({ colorScheme: scheme });
    for (const width of widths) {
      await page.setViewportSize({ width, height: width === 390 ? 844 : 800 });
      await prepare(width);
      await page.screenshot({ path: join(dir as string, `${name}-${width}-${scheme}.png`), fullPage: true });
    }
  }
}

test('screens P1d', async ({ page }) => {
  mkdirSync(dir as string, { recursive: true });
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  const caseId = await findCaseIdWithImages(page);
  await addLongGroup(page);
  await dressCase(page, caseId);

  await shoot(page, 'p1d-01-case-links-slide-placeholder', async () => {
    await page.goto(`/cases/${caseId}`);
    await expect(page.getByTestId('slide-tile')).toBeVisible();
  });
  await shoot(page, 'p1d-02-my-groups-long-name', async () => {
    await page.goto('/my/groups');
    await expect(page.getByTestId('my-groups-table')).toBeVisible();
  });
  await page.unroute(`**/api/cases/${caseId}`);
  await dressCase(page, caseId, { blind: true });
  await shoot(page, 'p1d-03-blind-discussion', async () => {
    await page.goto(`/cases/${caseId}`);
    await expect(page.getByTestId('comments-hidden')).toBeVisible();
  });
});
