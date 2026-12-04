import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Browser, type Page } from '@playwright/test';
import { adminPage } from '../d1Helpers';
import { seededMember, signInThroughUi } from '../helpers';
import { e2e } from '../ports.mjs';

// FLAKE1: this file runs in the project that runs alone after the others (terms-change-global.spec.ts). It links a General form to the whole default community, and
// while that link stands the case wizard of every group of the community has a Questionnaire page after Skip (wizard-images is not the next page): the specs
// that went through the wizard on the other worker at that time failed (wiz3, ui-p3, c4, case-entry).
// W1 (changed by WIZ3: the wizard offers the forms of the body site, not the General form): the General form's answers on a draft, the group's case template, the case page's form text (mockup 09)
// and the community's Questionnaires tab (mockup 18) for the link. Synthetic form only. The whole chain: an admin uploads the form, links
// it to the community through the tab and sets the group's template; a member's draft has answers on it (written through the API), the wizard keeps its
// questionnaire page, "How the case will read" shows the form text, publishing works, and the case page shows the form text. Nothing leaves the
// site's origin.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const fixture = JSON.parse(readFileSync(join(import.meta.dirname, '..', 'fixtures', 'w1-general-form.json'), 'utf8')) as Record<string, unknown>;

interface Group { id: string; name: string; communityId: string; membershipMode: string; access: { isMember: boolean } }

const api = <T>(page: Page, path: string, method = 'GET', body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, {
      method: m,
      headers: b === undefined ? {} : { 'Content-Type': 'application/json' },
      body: b === undefined ? undefined : JSON.stringify(b),
    });
    const type = response.headers.get('Content-Type') ?? '';
    return { status: response.status, body: type.includes('json') ? await response.json() : null };
  }, { p: path, m: method, b: body }) as Promise<{ status: number; body: T }>;

async function memberPage(browser: Browser): Promise<Page> {
  const member = seededMember();
  const page = await (await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', viewport: { width: 1280, height: 900 } })).newPage();
  await page.goto('/login');
  await signInThroughUi(page, member.email, member.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  return page;
}

test('a draft with the General form answers: the wizard keeps the questionnaire page, template, read-as, publish, form text on the case page', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await memberPage(browser);
  const foreign: string[] = [];
  const origin = new URL(member.url()).origin;
  member.on('request', (r) => {
    const url = r.url();
    if (!url.startsWith(origin) && !url.startsWith('data:') && !url.startsWith('blob:')) foreign.push(url);
  });
  const group = ((await api<Group[]>(member, '/api/groups')).body).find((g) => g.membershipMode === 'Own' && g.access.isMember);
  if (!group) throw new Error('dev-member is in no Own group');

  // The admin uploads the synthetic form (usage CaseDescription is the default), gives it a template, and links it through the tab.
  const fhirId = `synthetic-w1-${Date.now().toString(36)}`;
  const created = await admin.evaluate(async ({ id, form }) => {
    const data = new FormData();
    data.append('file', new Blob([JSON.stringify({ ...form, id })], { type: 'application/json' }), `${id}.json`);
    const response = await fetch(`/api/admin/questionnaires?name=${encodeURIComponent('Synthetic patient and case')}`, { method: 'POST', body: data });
    return { status: response.status, body: (await response.json()) as { id: string } };
  }, { id: fhirId, form: fixture });
  expect(created.status).toBe(201);
  const settings = await api(admin, `/api/admin/questionnaires/${created.body.id}/settings`, 'PUT', {
    revision: 0, name: 'Synthetic patient and case', usage: 'CaseDescription', bodySites: [], textMode: 'Template',
    templates: [{ language: 'en', text: '{age}-year-old. Type: {case-type}.\n\nQuestion: {question}\nNot answered: {missing}' }],
  });
  expect(settings.status).toBe(200);

  await admin.goto(`/admin/communities/${group.communityId}`);
  await admin.getByRole('tab', { name: 'Questionnaires' }).click();
  await expect(admin.getByTestId('community-questionnaires')).toBeVisible();
  await admin.getByTestId('gf-select').selectOption({ label: 'Synthetic patient and case' });
  await admin.getByTestId('gf-save').click();
  await expect(admin.getByTestId('gf-message')).toHaveText('General form saved.');
  expect((await api<{ hasGeneralForm: boolean }>(member, `/api/groups/${group.id}`)).body.hasGeneralForm).toBe(true);
  const template = 'Patient: \nAge: \nQuestion:';
  expect((await api(admin, `/api/groups/${group.id}/case-template`, 'PUT', { text: template })).status).toBe(200);

  // WIZ3: with no body site the community's General form is the questionnaire page of a Simple group.
  await member.goto(`/groups/${group.id}/new`);
  await member.getByTestId('wizard-next').click();
  await member.getByTestId('site-skip').click();
  await expect(member.getByTestId('form-title')).toHaveText('Synthetic patient and case');
  await expect(member.getByTestId('wizard-lhc')).toHaveAttribute('data-status', 'ready', { timeout: 30_000 });

  // A draft with answers on the General form (here by the API) shows it too.
  const general = (await api<{ questionnaireId: string; versionId: string }>(member, `/api/groups/${group.id}/general-form`)).body;
  const title = `W1 wizard case ${Date.now().toString(36)}`;
  const draft = (await api<{ id: string; version: number }>(member, `/api/groups/${group.id}/cases`, 'POST', { title, caseType: 'biopsy', description: 'Painless swelling for 3 months.' })).body;
  const answers = {
    resourceType: 'QuestionnaireResponse',
    status: 'in-progress',
    item: [
      { linkId: 'patient', text: 'Patient', item: [{ linkId: 'age', text: 'Age', answer: [{ valueInteger: 54 }] }, { linkId: 'case-type', text: 'Case type', answer: [{ valueCoding: { code: 'biopsy', display: 'Biopsy' } }] }] },
      { linkId: 'question', text: 'Question to the group', answer: [{ valueString: 'Reactive or lymphoma?' }] },
    ],
  };
  expect((await api(member, `/api/cases/${draft.id}/responses/${general.questionnaireId}`, 'PUT', { version: draft.version, versionId: general.versionId, response: answers })).status).toBe(200);
  const caseId = draft.id;
  await member.goto(`/cases/${caseId}/wizard`);
  await expect(member.getByLabel('Title', { exact: true })).toHaveValue(title);
  await member.getByTestId('wizard-next').click();
  await expect(member.getByTestId('wizard-site')).toBeVisible();
  await member.getByTestId('wizard-next').click();
  await expect(member.getByTestId('wizard-lhc')).toHaveAttribute('data-status', 'ready', { timeout: 30_000 });
  await expect(member.locator('wc-lhc-form').getByRole('textbox', { name: 'Age', exact: true })).toHaveValue('54');
  await member.getByTestId('wizard-next').click();
  await expect(member.getByTestId('wizard-images')).toBeVisible();
  expect((await api<{ caseType: string; state: string }>(member, `/api/cases/${caseId}`)).body).toMatchObject({ caseType: 'biopsy', state: 'Draft' });
  const rows = (await api<{ questionnaireId: string; versionNumber: number; response: string }[]>(member, `/api/cases/${caseId}/responses`)).body;
  expect(rows).toHaveLength(1);
  expect(rows[0]).toMatchObject({ questionnaireId: created.body.id, versionNumber: 1 });
  expect(rows[0]!.response).toContain('54');
  // A draft is the sender's own: the admin is no sender, so the answers are not theirs to read.
  expect((await api(admin, `/api/cases/${caseId}/responses`)).status).toBe(404);

  // The last page: "How the case will read" is collapsed; open, it shows the form text, then the free text (empty answers never show).
  await expect(member.getByTestId('wizard-read-as')).not.toHaveAttribute('open', '');
  await member.getByTestId('wizard-read-as').locator('summary').click();
  await expect(member.getByTestId('read-as-form')).toHaveText('54-year-old. Type: Biopsy.\n\nQuestion: Reactive or lymphoma?');
  await expect(member.getByTestId('read-as-text')).toHaveText('Painless swelling for 3 months.');
  await member.getByRole('button', { name: 'Publish' }).click();
  await expect(member).toHaveURL(new RegExp(`/cases/${caseId}$`));

  // The case page: the form's template text, "Show form · n answers" with the grouped list, then the sender's comment.
  await expect(member.getByTestId('form-source')).toHaveText('Synthetic patient and case · form');
  await expect(member.getByTestId('form-readable')).toHaveText('54-year-old. Type: Biopsy.\n\nQuestion: Reactive or lymphoma?');
  await expect(member.getByTestId('show-form')).toHaveText('Show form · 3 answers');
  await member.getByTestId('show-form').click();
  await expect(member.getByTestId('form-answers')).toContainText('Age');
  await expect(member.getByTestId('form-answers')).toContainText('Reactive or lymphoma?');
  await expect(member.getByTestId('sender-comment-label')).toHaveText("Sender's comment");
  await expect(member.getByTestId('description')).toHaveText('Painless swelling for 3 months.');
  await expect(member.getByTestId('case-clinical')).toContainText('Biopsy');

  // The published case is read by the group, form text included; the answers follow the case's read rule.
  expect((await api(admin, `/api/cases/${caseId}/responses`)).status).toBe(200);
  expect(foreign).toEqual([]);
});

// The General form link and template are set for the other specs' sake only for as long as these tests run.
test.afterAll(async ({ browser }) => {
  const admin = await adminPage(browser);
  const registration = await api<{ id: string }>(admin, '/api/registration');
  await api(admin, `/api/communities/${registration.body.id}/general-form`, 'PUT', { questionnaireId: null });
  await admin.close();
});

test('a hostile stored response is shown as text only', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await memberPage(browser);
  const group = ((await api<Group[]>(member, '/api/groups')).body).find((g) => g.membershipMode === 'Own' && g.access.isMember) as Group;
  const form = (await api<{ questionnaireId: string; versionId: string } | null>(member, `/api/groups/${group.id}/general-form`)).body;
  test.skip(!form, 'needs the General form linked by the first test');
  const draft = (await api<{ id: string; version: number }>(member, `/api/groups/${group.id}/cases`, 'POST', { title: `W1 hostile ${Date.now().toString(36)}` })).body;
  const hostile = {
    resourceType: 'QuestionnaireResponse',
    status: 'completed',
    extension: [{ url: 'https://tracker.example/x', valueString: 'x' }],
    item: [
      {
        linkId: 'question',
        text: 'Question to the group',
        answer: [
          { valueString: '<img src=x onerror="window.__w1xss=1"><script>window.__w1xss=2</script>', valueUri: 'javascript:window.__w1xss=3' },
        ],
      },
      {
        linkId: 'patient',
        text: 'Patient',
        item: [
          {
            linkId: 'age',
            text: 'Age',
            answer: [{ valueInteger: 54 }],
          },
          {
            linkId: 'case-type',
            text: 'Case type',
            answer: [{ valueCoding: { code: 'biopsy', display: '<img src=x onerror="window.__w1xss=8">Biopsy' } }],
          },
        ],
      },
      // The hostile item texts sit on items of their own: LHC-Forms does not merge an item whose text differs from the form's, and these are not in the form.
      { linkId: 'not-in-the-form', text: '<img src=x onerror="window.__w1xss=4">', answer: [{ valueString: 'x' }] },
      { linkId: 'attachments-not-in-the-form', answer: [{ valueAttachment: { title: '<img src=x onerror="window.__w1xss=5">', url: 'https://slides.example.org/a' } }, { valueReference: { display: '<img src=x onerror="window.__w1xss=6">', reference: 'https://tracker.example/r' } }] },
      { linkId: 'also-not-in-the-form', text: '<svg onload="window.__w1xss=7">', answer: [{ valueString: 'y' }] },
    ],
  };
  expect((await api(member, `/api/cases/${draft.id}/responses/${form!.questionnaireId}`, 'PUT', { version: draft.version, versionId: form!.versionId, response: hostile })).status).toBe(200);
  expect((await api(member, `/api/cases/${draft.id}/publish`, 'POST', { version: draft.version + 1 })).status).toBe(200);

  await member.goto(`/cases/${draft.id}`);
  await expect(member.getByTestId('form-answers')).toContainText('<script>window.__w1xss=2</script>');
  await expect(member.locator('[data-testid="form-text"] script, [data-testid="form-text"] img, [data-testid="form-text"] a')).toHaveCount(0);
  expect(await member.evaluate(() => (window as unknown as { __w1xss?: number }).__w1xss)).toBeUndefined();

  // The same response in the wizard form of another draft is shown through LhcForm: cleaned first, nothing runs, nothing is fetched.
  const open = (await api<{ id: string; version: number }>(member, `/api/groups/${group.id}/cases`, 'POST', { title: `W1 hostile draft ${Date.now().toString(36)}` })).body;
  expect((await api(member, `/api/cases/${open.id}/responses/${form!.questionnaireId}`, 'PUT', { version: open.version, versionId: form!.versionId, response: hostile })).status).toBe(200);
  const foreign: string[] = [];
  member.on('request', (r) => {
    if (!r.url().startsWith(e2e.uiUrl) && !r.url().startsWith('data:') && !r.url().startsWith('blob:')) foreign.push(r.url());
  });
  await member.goto(`/cases/${open.id}/wizard`);
  await member.getByTestId('wizard-next').click();
  await member.getByTestId('wizard-next').click();
  await expect(member.getByTestId('wizard-lhc')).toHaveAttribute('data-status', 'ready', { timeout: 30_000 });
  // The answers of the items with the form's own text are really merged: the payload sits in the field as plain text.
  await expect(member.locator('wc-lhc-form').getByRole('textbox', { name: 'Question to the group', exact: true })).toHaveValue('<img src=x onerror="window.__w1xss=1"><script>window.__w1xss=2</script>');
  expect(await member.evaluate(() => (window as unknown as { __w1xss?: number }).__w1xss)).toBeUndefined();
  await expect(member.locator('wc-lhc-form img[src="x"], wc-lhc-form svg[onload], wc-lhc-form script')).toHaveCount(0);
  expect(foreign).toEqual([]);
  await admin.close();
});
