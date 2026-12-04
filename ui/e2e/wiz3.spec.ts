import { expect, test, type Page } from '@playwright/test';
import { api, memberPage, sceneFor, template } from './w2Scene';

// WIZ3: the one case wizard in the browser (Case, Body site, Questionnaire when one matches, Images & publish), for a Simple and a Forms group.
// Synthetic forms only; the scene is w2Scene.ts. The sites are the made-up ones of the value-set fixture the E2E server loads (C91 to C93).

// A radio of the questionnaire form (a web component). Right after the form says "ready" it can still re-render and swallow a click (seen in
// Firefox: the radio stayed unchecked and no answer was saved), so the click is repeated until the radio is checked.
async function chooseAnswer(page: Page, label: string) {
  const form = page.locator('wc-lhc-form');
  await expect(async () => {
    await form.getByText(label, { exact: true }).click({ timeout: 5_000 });
    await expect(form.getByRole('radio', { name: label, exact: true })).toBeChecked({ timeout: 3_000 });
  }).toPass({ timeout: 30_000 });
}

test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const caseIdOf = (page: Page) => /\/cases\/([0-9a-f-]+)\/wizard$/.exec(page.url())?.[1] as string;
const steps = (page: Page) => page.getByRole('navigation', { name: 'Steps' }).getByRole('listitem');
const next = (page: Page) => page.getByTestId('wizard-next');
type Rows = { questionnaireId: string; response: string }[];

test('a site with forms adds the questionnaire page; its case type wins; the summary; another site switches the form; publish', async ({ browser }) => {
  const { group, forms } = await sceneFor(browser);
  const member = await memberPage(browser);
  const foreign: string[] = [];
  const origin = new URL(member.url()).origin;
  member.on('request', (r) => {
    const url = r.url();
    if (!url.startsWith(origin) && !url.startsWith('data:') && !url.startsWith('blob:')) foreign.push(url);
  });

  // Page 1 never blocks: nothing is typed except a chip and a text; no title.
  await member.goto(`/groups/${group}/new`);
  await expect(member.getByTestId('wizard-case')).toBeVisible();
  await expect(steps(member)).toHaveText([/Case/, /Body site/, /Images & publish/]);
  await expect(next(member)).toBeEnabled();
  await member.getByTestId('wizard-types').getByRole('button', { name: 'Excision' }).click();
  await member.getByTestId('wizard-text').fill('Patient: 61 y\nQuestion: reactive?');
  await next(member).click();
  await expect(member.getByTestId('wizard-site')).toBeVisible();
  const caseId = caseIdOf(member);
  expect((await api<{ state: string; caseType: string; bodySiteCode: string | null }>(member, `/api/cases/${caseId}`)).body).toMatchObject({ state: 'Draft', caseType: 'Excision', bodySiteCode: null });

  // Page 2: a site with a form; the header gets the questionnaire page once the site is saved.
  await expect(next(member)).toBeEnabled();
  await member.getByTestId('site-regions').getByRole('button', { name: 'Sample region' }).click();
  await member.getByTestId('site-level').getByRole('button', { name: /^Sample site two/ }).click();
  await member.getByTestId('site-level').getByRole('button', { name: /^Sample site two, part zero/ }).click();
  await expect(member.getByTestId('site-chosen')).toContainText('Selected: Sample site two, part zero C92.0 · form “Synthetic head and neck node”');
  await member.getByTestId('site-accept').click();

  // Page 3: the nearest level's form (C92.0, not the C92 one); it asks the case type and says it replaces the chip of page 1.
  await expect(member.getByTestId('form-title')).toHaveText('Synthetic head and neck node');
  await expect(steps(member)).toHaveText([/Case/, /Body site/, /Questionnaire/, /Images & publish/]);
  await expect(member.getByTestId('form-type-line')).toHaveText('This questionnaire asks for the case type; its answer replaces “Excision” from the first page.');
  await expect(member.getByTestId('wizard-lhc')).toHaveAttribute('data-status', 'ready', { timeout: 30_000 });
  expect((await api<{ bodySiteCode: string }>(member, `/api/cases/${caseId}`)).body.bodySiteCode).toBe('C92.0');
  await chooseAnswer(member, 'FNA');
  await member.locator('wc-lhc-form').getByRole('textbox', { name: 'Age', exact: true }).fill('61');
  await next(member).click();

  // Page 4: the summary line (no title: the body site and the case type), the answers and the questionnaire's type saved.
  await expect(member.getByTestId('wizard-images')).toBeVisible();
  await expect(member.getByTestId('wizard-summary')).toHaveText('Sample site two, part zero · fna');
  let rows = (await api<Rows>(member, `/api/cases/${caseId}/responses`)).body;
  expect(rows.map((r) => r.questionnaireId)).toEqual([forms.neck]);
  expect((await api<{ caseType: string }>(member, `/api/cases/${caseId}`)).body.caseType).toBe('fna');

  // Another site, found by search: two thyroid forms in admin order; switching forms removes the left form's answers.
  await member.getByRole('button', { name: /Back/ }).click();
  await member.getByRole('button', { name: /Back/ }).click();
  await member.getByTestId('site-search').fill('site three');
  await member.getByTestId('site-results').getByRole('button', { name: /Sample site three\s*C93/ }).click();
  await expect(member.getByTestId('form-title')).toHaveText('Synthetic thyroid FNA');
  await member.getByTestId('form-menu').click();
  await expect(member.getByRole('menuitemradio')).toHaveText([/Synthetic thyroid FNA/, /Synthetic thyroid resection/, /Synthetic head and neck node/]);
  await member.getByRole('menuitemradio', { name: /Synthetic thyroid resection/ }).click();
  await expect(member.getByTestId('form-title')).toHaveText('Synthetic thyroid resection');
  await expect(member.getByTestId('wizard-lhc')).toHaveAttribute('data-status', 'ready', { timeout: 30_000 });
  await chooseAnswer(member, 'Excision');
  await next(member).click();
  await expect(member.getByTestId('wizard-images')).toBeVisible();
  rows = (await api<Rows>(member, `/api/cases/${caseId}/responses`)).body;
  expect(rows.map((r) => r.questionnaireId)).toEqual([forms.resection]);
  expect((await api<{ bodySiteCode: string; caseType: string }>(member, `/api/cases/${caseId}`)).body).toMatchObject({ bodySiteCode: 'C93', caseType: 'excision' });

  await member.getByRole('button', { name: 'Publish' }).click();
  await expect(member).toHaveURL(new RegExp(`/cases/${caseId}$`));
  await expect(member.getByTestId('form-source')).toContainText('Synthetic thyroid resection');
  expect(foreign).toEqual([]);
});

test('a subsite without its own form gets the parent level form, said in the title', async ({ browser }) => {
  const { group } = await sceneFor(browser);
  const member = await memberPage(browser);
  await member.goto(`/groups/${group}/new`);
  await next(member).click();
  await member.getByTestId('site-search').fill('C92.1');
  await member.getByTestId('site-results').getByRole('button', { name: /C92\.1/ }).click();
  await expect(member.getByTestId('form-title')).toHaveText('Synthetic lymph node · for all of Sample site two (C92)');
  await expect(member.getByTestId('form-type-line')).toHaveText('This questionnaire asks for the case type.');
});

test('the body site skipped, or a site without a form: no questionnaire page; title only publishes, the summary is the title', async ({ browser }) => {
  const { group } = await sceneFor(browser);
  const member = await memberPage(browser);
  const title = `WIZ3 title only ${Date.now().toString(36)}`;

  await member.goto(`/groups/${group}/new`);
  await member.getByLabel('Title', { exact: true }).fill(title);
  await next(member).click();
  await member.getByTestId('site-skip').click();
  await expect(member.getByTestId('wizard-images')).toBeVisible();
  await expect(steps(member)).toHaveCount(3);
  await expect(member.getByTestId('wizard-summary')).toHaveText(title);
  const caseId = caseIdOf(member);
  expect((await api<{ bodySiteCode: string | null }>(member, `/api/cases/${caseId}`)).body.bodySiteCode).toBeNull();
  expect((await api<unknown[]>(member, `/api/cases/${caseId}/responses`)).body).toEqual([]);
  await member.getByRole('button', { name: 'Publish' }).click();
  await expect(member).toHaveURL(new RegExp(`/cases/${caseId}$`));
  expect((await api<{ state: string; title: string }>(member, `/api/cases/${caseId}`)).body).toMatchObject({ state: 'Published', title });

  // A site no form names (C91): straight to the last page, the summary falls back to the body site.
  await member.goto(`/groups/${group}/new`);
  await next(member).click();
  await member.getByTestId('site-search').fill('C91');
  await member.getByTestId('site-results').getByRole('button', { name: /C91/ }).first().click();
  await expect(member.getByTestId('wizard-images')).toBeVisible();
  await expect(steps(member)).toHaveCount(3);
  await expect(member.getByTestId('wizard-summary')).not.toHaveText('');
});

test('publish is refused while nothing is given, also with the group template alone; own text then publishes', async ({ browser }) => {
  const { group } = await sceneFor(browser);
  const member = await memberPage(browser);

  await member.goto(`/groups/${group}/new`);
  await next(member).click();
  await next(member).click();
  await expect(member.getByTestId('wizard-images')).toBeVisible();
  await expect(member.getByTestId('wizard-summary')).toHaveCount(0);
  const caseId = caseIdOf(member);
  await member.getByRole('button', { name: 'Publish' }).click();
  await expect(member.getByTestId('wizard-case')).toBeVisible();
  await expect(member.getByRole('alert')).toContainText('Give the case a title, some text of your own or answer a questionnaire before it is published.');
  expect((await api<{ state: string }>(member, `/api/cases/${caseId}`)).body.state).toBe('Draft');

  await member.getByTestId('wizard-insert-template').click();
  await expect(member.getByTestId('wizard-text')).toHaveValue(template);
  await next(member).click();
  await next(member).click();
  await member.getByRole('button', { name: 'Publish' }).click();
  await expect(member.getByTestId('wizard-case')).toBeVisible();
  expect((await api<{ state: string }>(member, `/api/cases/${caseId}`)).body.state).toBe('Draft');

  await member.getByTestId('wizard-text').fill('Patient: 47 y\nQuestion: benign?');
  await next(member).click();
  await next(member).click();
  await member.getByRole('button', { name: 'Publish' }).click();
  await expect(member).toHaveURL(new RegExp(`/cases/${caseId}$`));
});

test('the server refuses what the wizard never sends: a chip that is not in the case-type list of the group, and an empty first publication', async ({ browser }) => {
  const { group } = await sceneFor(browser);
  const member = await memberPage(browser);
  const refused = await api<{ code: string }>(member, `/api/groups/${group}/cases`, 'POST', { title: 'WIZ3 crafted', caseType: 'biopsy' });
  expect(refused.status).toBe(400);
  const draft = (await api<{ id: string; version: number }>(member, `/api/groups/${group}/cases`, 'POST', { description: template })).body;
  const publish = await api<{ code: string }>(member, `/api/cases/${draft.id}/publish`, 'POST', { version: draft.version });
  expect(publish.status).toBe(400);
  expect(publish.body.code).toBe('Case.ContentRequired');

  // A draft opens on page 1 with its values.
  await member.goto(`/cases/${draft.id}/wizard`);
  await expect(member.getByTestId('wizard-text')).toHaveValue(template);
  await expect(next(member)).toBeEnabled();
});

test('phone: one list zooming in, the breadcrumb goes back, ✓ picks and the questionnaire page follows', async ({ browser }) => {
  const { group } = await sceneFor(browser);
  const member = await memberPage(browser, 390, 844);
  await member.goto(`/groups/${group}/new`);
  await next(member).click();
  await expect(member.getByTestId('site-regions')).toHaveCount(0);
  await member.getByTestId('site-level').getByRole('button', { name: 'Sample region' }).click();
  await member.getByRole('button', { name: 'All regions' }).click();
  await member.getByTestId('site-level').getByRole('button', { name: 'Sample region' }).click();
  await member.getByRole('button', { name: 'Select Sample site three and continue' }).click();
  await expect(member.getByTestId('form-title')).toHaveText('Synthetic thyroid FNA');
  const width = await member.evaluate(() => document.documentElement.scrollWidth);
  expect(width).toBeLessThanOrEqual(390);
});
