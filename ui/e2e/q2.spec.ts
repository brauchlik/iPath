import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';

// Q2: the questionnaire admin (mockups 15 + 16) with the synthetic form only. Create by upload, the LHC-Forms preview (sanitised:
// the form's hostile xhtml never runs, nothing loads from another origin), Preview text in both modes, the unknown-placeholder
// warning, the answer list for a reader language without template, and a new version with another FHIR id through the dialog.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

const fixture = JSON.parse(readFileSync(join(import.meta.dirname, 'fixtures', 'q2-synthetic.json'), 'utf8')) as Record<string, unknown>;
const fileOf = (id: string, title = 'Synthetic lymph node form') => ({
  name: `${id}.json`, mimeType: 'application/json', buffer: Buffer.from(JSON.stringify({ ...fixture, id, title })),
});

function watchOrigins(page: Page) {
  const foreign: string[] = [];
  const origin = new URL(page.url()).origin;
  page.on('request', (r) => {
    const url = r.url();
    if (!url.startsWith(origin) && !url.startsWith('data:') && !url.startsWith('blob:')) foreign.push(url);
  });
  return foreign;
}

async function fillAge(page: Page, age: string) {
  await expect(page.getByTestId('q-preview-form')).toHaveAttribute('data-status', 'ready');
  const input = page.locator('wc-lhc-form').getByRole('textbox', { name: 'Age', exact: true });
  await input.fill(age);
  await input.press('Tab');
}

test('questionnaire admin: create, preview, readable text, new version with another id', async ({ browser }) => {
  const page = await adminPage(browser);
  const foreign = watchOrigins(page);
  const id = `synthetic-q2-${Date.now().toString(36)}`;

  await page.goto('/admin/questionnaires');
  await expect(page.getByTestId('admin-crumb')).toContainText('Administration');
  await expect(page.getByTestId('chip-active')).toBeVisible();
  await page.getByTestId('new-questionnaire-file').setInputFiles(fileOf(id));
  await expect(page.getByTestId('new-questionnaire-id')).toHaveValue(id);
  await expect(page.getByTestId('new-questionnaire-name')).toHaveValue('Synthetic lymph node form');
  await expect(page.getByTestId('new-questionnaire-usage')).toHaveValue('');
  await expect(page.getByTestId('new-questionnaire-create')).toBeDisabled();
  await page.getByTestId('new-questionnaire-usage').selectOption('CaseDescription');
  await page.getByTestId('new-questionnaire-create').click();

  await expect(page.getByTestId('admin-questionnaire-title')).toHaveText('Synthetic lymph node form');
  await expect(page.getByTestId('admin-questionnaire-sub')).toContainText(id);
  await expect(page.getByTestId('q-active')).toContainText('Active');
  await expect(page.getByTestId('q-delete')).toBeDisabled();
  await expect(page.getByTestId('tab-concepts')).toContainText('preview');

  // The preview renders the form, sanitised: the img onerror, script and javascript: link of the fixture never run.
  await fillAge(page, '54');
  await expect(page.locator('wc-lhc-form')).toContainText('Note');
  expect(await page.evaluate(() => (window as unknown as { __q2xss?: number }).__q2xss)).toBeUndefined();
  await expect(page.locator('wc-lhc-form script, wc-lhc-form img, wc-lhc-form a[href^="javascript"], wc-lhc-form [style*="url("]')).toHaveCount(0);
  // The cleaned xhtml is what LHC-Forms shows: the bold label survives. Unsanitised, LHC-Forms refuses the whole xhtml and shows plain text.
  await expect(page.locator('wc-lhc-form b', { hasText: /^Note$/ })).toHaveCount(1);

  // Answer list.
  await page.getByTestId('q-preview-text').click();
  await expect(page.getByTestId('q-generated-text')).toHaveText('Age: 54');

  // Template, with markup and an unknown placeholder: the warning shows, the output is text (never HTML) and the empty line goes.
  await page.getByTestId('q-mode').selectOption('Template');
  await page.getByTestId('template-text').fill('<b>Age</b> {age}\nGone: {gone}');
  await expect(page.getByTestId('template-warning')).toContainText('{gone}');
  await page.getByTestId('template-find').fill('age');
  await expect(page.getByTestId('template-chip')).toHaveText(['{age}']);
  await page.getByTestId('q-preview-text').click();
  await expect(page.getByTestId('q-generated-text')).toHaveText('<b>Age</b> 54');
  await expect(page.getByTestId('q-generated-text').locator('b')).toHaveCount(0);
  await page.getByTestId('q-save').click();
  await expect(page.getByTestId('q-message')).toHaveText('Saved.');

  // A reader language without a template gets the answer list.
  await page.evaluate(() => localStorage.setItem('ipath.locale', 'de'));
  await page.reload();
  await expect(page.getByTestId('q-mode')).toHaveValue('Template');
  await expect(page.getByTestId('template-text')).toHaveValue('<b>Age</b> {age}\nGone: {gone}');
  await fillAge(page, '61');
  await page.getByTestId('q-preview-text').click();
  await expect(page.getByTestId('q-generated')).toContainText('Keine Vorlage');
  await expect(page.getByTestId('q-generated-text')).toHaveText('Age: 61');
  await page.evaluate(() => localStorage.setItem('ipath.locale', 'en'));
  await page.reload();

  // A new version whose file has another FHIR id: the dialog, then Import anyway stores it as version 2 under this id.
  await page.getByTestId('q-upload-file').setInputFiles(fileOf(`${id}-other`));
  await expect(page.getByTestId('fhirid-dialog')).toContainText(`${id}-other`);
  await page.getByTestId('fhirid-import').click();
  await expect(page.getByTestId('fhirid-dialog')).toHaveCount(0);
  await expect(page.getByTestId('q-version-badge')).toHaveText('version 2 · active');
  await expect(page.getByTestId('template-warning')).toContainText('{gone}');
  await page.getByTestId('tab-usage').click();
  await expect(page.getByTestId('q-usage-count')).toHaveCount(4);
  await expect(page.getByTestId('q-used-by-none')).toBeVisible();
  await expect(page.getByTestId('q-usage-preview')).toHaveCount(0);
  await expect(page.getByTestId('q-version-row')).toHaveCount(2);

  expect(foreign, 'no request leaves the site (no CDN, no external loads)').toEqual([]);
});
