import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';

// Q2 pair screenshots at 1280 (mockup vs built), written only when IPATH_SCREENS_DIR (a folder outside the repo) is set. The built
// side uses the form named by IPATH_Q2_FORM (a local file, read at run time, never committed); IPATH_MOCKUP_BASE is the address of
// a static server rooted at the folder that holds the iPath checkout and iPath.NET, which mockup 16 needs for its LHC-Forms copy.
const dir = process.env.IPATH_SCREENS_DIR;
const form = process.env.IPATH_Q2_FORM;
const mockups = process.env.IPATH_MOCKUP_BASE;
test.skip(!dir || !form || !mockups, 'pair screenshots only with IPATH_SCREENS_DIR, IPATH_Q2_FORM and IPATH_MOCKUP_BASE');
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(5 * 60_000);

const shot = (page: Page, name: string) => page.screenshot({ path: join(dir!, `${name}.png`), fullPage: true });

async function mockup(page: Page, file: string, ready?: (p: Page) => Promise<void>) {
  await page.goto(`${mockups}/iPath/the project archive${file}`);
  await page.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
  if (ready) await ready(page);
}

test('Q2 pair screenshots', async ({ browser }) => {
  mkdirSync(dir!, { recursive: true });
  const ref = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  await mockup(ref, '15-admin-anatomy.html');
  await shot(ref, 'm15-list-mockup');
  await ref.locator('[data-v="detail"]').evaluate((b: HTMLElement) => b.click());
  await shot(ref, 'm15-detail-mockup');
  await mockup(ref, '13-admin-users.html');
  await shot(ref, 'frame-mockup13');
  await mockup(ref, '16-questionnaire.html', async (p) => {
    await expect(p.locator('#lhcform wc-lhc-form')).toBeVisible({ timeout: 30_000 });
  });
  await ref.locator('[data-gen]').click();
  await shot(ref, 'm16-settings-mockup');
  await ref.locator('[data-tab="u"]').click();
  await shot(ref, 'm16-usage-mockup');
  await ref.locator('[data-tab="c"]').click();
  await shot(ref, 'm16-concepts-mockup');
  await ref.locator('[data-tab="s"]').click();
  await ref.locator('[data-warn]').evaluate((b: HTMLElement) => b.click());
  await shot(ref, 'm16-dialog-mockup');

  const page = await adminPage(browser);
  await page.goto('/admin/questionnaires');
  await page.getByTestId('new-questionnaire-file').setInputFiles(form!);
  await page.getByTestId('new-questionnaire-usage').selectOption('CaseDescription');
  await page.getByTestId('new-questionnaire-create').click();
  await expect(page.getByTestId('q-preview-form')).toHaveAttribute('data-status', 'ready', { timeout: 30_000 });
  const detailUrl = page.url();
  await page.goto('/admin/questionnaires');
  await expect(page.getByTestId('admin-questionnaires-table')).toBeVisible();
  await shot(page, 'm15-list-built');
  await page.goto(detailUrl);
  // Tall enough that the fixed shell is drawn once in a full-page shot.
  await page.setViewportSize({ width: 1280, height: 2200 });
  await expect(page.getByTestId('q-preview-form')).toHaveAttribute('data-status', 'ready', { timeout: 30_000 });
  await shot(page, 'm15-detail-built');

  // Fill a few fields of the real form, then the readable text in both modes.
  const lhc = page.locator('wc-lhc-form');
  const boxes = lhc.getByRole('textbox');
  for (let i = 0; i < Math.min(3, await boxes.count()); i++) await boxes.nth(i).fill(`${40 + i}`).catch(() => undefined);
  const radios = lhc.getByRole('radio');
  if (await radios.count()) await radios.first().check().catch(() => undefined);
  await page.getByTestId('q-preview-text').click();
  await shot(page, 'm16-settings-list-built');
  await page.getByTestId('q-mode').selectOption('Template');
  await page.getByTestId('template-text').fill('Findings: ');
  const chips = page.getByTestId('template-chip');
  for (let i = 0; i < Math.min(2, await chips.count()); i++) await chips.nth(i).click();
  await page.getByTestId('template-text').press('End');
  await page.getByTestId('template-text').pressSequentially('\nNot in the form: {old.item}');
  await page.getByTestId('q-preview-text').click();
  await expect(page.getByTestId('template-warning')).toBeVisible();
  await shot(page, 'm16-settings-built');
  await page.getByTestId('q-save').click();
  await expect(page.getByTestId('q-message')).toBeVisible();

  await page.getByTestId('q-upload-file').setInputFiles({ name: 'other.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify({ resourceType: 'Questionnaire', id: 'other-id', item: [{ linkId: 'a', type: 'string', text: 'A' }] })) });
  await expect(page.getByTestId('fhirid-dialog')).toBeVisible();
  await page.screenshot({ path: join(dir!, 'm16-dialog-built.png') });
  await page.getByTestId('fhirid-cancel').click();
  await page.getByTestId('tab-usage').click();
  await expect(page.getByTestId('q-versions')).toBeVisible();
  await shot(page, 'm16-usage-built');
  await page.getByTestId('tab-concepts').click();
  await shot(page, 'm16-concepts-built');
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/admin/users');
  await expect(page.getByTestId('admin-users-table')).toBeVisible();
  await shot(page, 'frame-built');
  await page.goto('/dev/design');
  await expect(page.getByTestId('cat-anatomy')).toBeVisible();
  await page.getByTestId('cat-anatomy').screenshot({ path: join(dir!, 'catalog-anatomy-built.png') });
});
