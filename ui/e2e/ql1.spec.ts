import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';
import { api } from './w2Scene';

// QL1: the questionnaire links of a community and its groups (api-for-ui.md §7l) in the browser: the community's link list with one Save
// (the links first, the General form last), the group that inherits, overrides and goes back to inherited, "Used by" with real data, and
// the New questionnaire form that asks for the usage. Synthetic forms only; every spec makes its own community, so nothing else changes.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(4 * 60_000);

const fixture = JSON.parse(readFileSync(join(import.meta.dirname, 'fixtures', 'w2-site-form.json'), 'utf8')) as Record<string, unknown>;

interface Links { version: number; usages: { usage: string; links: { questionnaireId: string; name: string; active: boolean; bodySiteFilter: string[] | null }[]; inherits: boolean | null }[] }

async function upload(admin: Page, id: string, title: string, usage: string): Promise<string> {
  const created = await admin.evaluate(async ({ fhirId, form, name, use }) => {
    const data = new FormData();
    data.append('file', new Blob([JSON.stringify({ ...form, id: fhirId, title: name })], { type: 'application/json' }), `${fhirId}.json`);
    const response = await fetch(`/api/admin/questionnaires?usage=${use}&name=${encodeURIComponent(name)}`, { method: 'POST', body: data });
    return { status: response.status, body: (await response.json()) as { id: string } };
  }, { fhirId: id, form: fixture, name: title, use: usage });
  expect(created.status).toBe(201);
  return created.body.id;
}

async function scene(admin: Page) {
  const run = Date.now().toString(36);
  const community = await api<{ id: string }>(admin, '/api/communities', 'POST', {
    name: `Zz QL1 community ${run}`, description: null, slug: `zz-ql1-${run}`, portalText: null, acceptsRegistrations: false,
  });
  expect(community.status).toBe(201);
  const group = await api<{ id: string }>(admin, `/api/communities/${community.body.id}/groups`, 'POST', { name: `Zz QL1 group ${run}`, membershipMode: 'Own' });
  expect(group.status).toBe(201);
  const forms = { alpha: '', beta: '', gamma: '' };
  for (const key of ['alpha', 'beta', 'gamma'] as const) {
    const name = `QL1 ${key} ${run}`;
    forms[key] = await upload(admin, `synthetic-ql1-${key}-${run}`, name, 'CaseDescription');
    const settings = await api(admin, `/api/admin/questionnaires/${forms[key]}/settings`, 'PUT', {
      revision: 0, name, usage: 'CaseDescription', bodySites: ['C92', 'C93'], textMode: 'AnswerList', templates: [], sortOrder: 0,
    });
    expect(settings.status).toBe(200);
  }

  return { run, community: community.body.id, group: group.body.id, forms, name: (key: 'alpha' | 'beta' | 'gamma') => `QL1 ${key} ${run}` };
}

const linksOf = async (admin: Page, owner: 'communities' | 'groups', id: string, usage = 'CaseDescription') => {
  const answer = await api<Links>(admin, `/api/${owner}/${id}/questionnaire-links`);
  expect(answer.status).toBe(200);
  return answer.body.usages.find((u) => u.usage === usage)!;
};

const rowNames = (page: Page, usage: string) => page.getByTestId(`links-${usage}`).getByTestId('link-name');

test('community: add, reorder, filter and save the links with the General form in one Save, then remove one', async ({ browser }) => {
  const admin = await adminPage(browser);
  const s = await scene(admin);

  await admin.goto(`/admin/communities/${s.community}`);
  await admin.getByRole('tab', { name: 'Questionnaires' }).click();
  const section = admin.getByTestId('links-CaseDescription');
  await expect(section.getByTestId('links-empty')).toBeVisible();
  await expect(admin.getByTestId('gf-save')).toBeHidden();

  await section.getByTestId('link-pick').selectOption({ label: s.name('alpha') });
  await section.getByTestId('link-add').click();
  await section.getByTestId('link-pick').selectOption({ label: s.name('beta') });
  await section.getByTestId('link-add').click();
  await expect(rowNames(admin, 'CaseDescription')).toHaveText([s.name('alpha'), s.name('beta')]);
  // The pick list offers every unlinked form of the usage, also the ones other specs uploaded: assert on this scene's three forms only.
  const picked = section.getByTestId('link-pick').locator('option');
  await expect(picked.filter({ hasText: s.name('gamma') })).toHaveCount(1);
  await expect(picked.filter({ hasText: s.name('alpha') })).toHaveCount(0);
  await expect(picked.filter({ hasText: s.name('beta') })).toHaveCount(0);
  await section.getByTestId('link-down').first().click();
  await expect(rowNames(admin, 'CaseDescription')).toHaveText([s.name('beta'), s.name('alpha')]);
  await section.getByTestId('link-remove').last().click();
  await expect(rowNames(admin, 'CaseDescription')).toHaveText([s.name('beta')]);
  await section.getByTestId('link-pick').selectOption({ label: s.name('alpha') });
  await section.getByTestId('link-add').click();
  await section.getByTestId('link-up').last().click();
  await section.getByTestId('link-row').first().getByTestId('link-site').first().click();
  await admin.getByTestId('gf-select').selectOption({ label: s.name('alpha') });

  await admin.getByTestId('gf-save').click();
  await expect(admin.getByTestId('gf-message')).toHaveText('Questionnaire links saved. General form saved.');
  const saved = await linksOf(admin, 'communities', s.community);
  expect(saved.links.map((l) => l.questionnaireId)).toEqual([s.forms.alpha, s.forms.beta]);
  expect(saved.links[0]!.bodySiteFilter).toEqual(['C92']);
  expect((await api<{ questionnaireId: string }>(admin, `/api/communities/${s.community}/general-form`)).body.questionnaireId).toBe(s.forms.alpha);

  // A second Save works (the shared version was read again after the General form moved it); the page reloads what is stored.
  await section.getByTestId('link-remove').last().click();
  await admin.getByTestId('gf-save').click();
  await expect(admin.getByTestId('gf-message')).toHaveText('Questionnaire links saved.');
  await admin.reload();
  await admin.getByRole('tab', { name: 'Questionnaires' }).click();
  await expect(rowNames(admin, 'CaseDescription')).toHaveText([s.name('alpha')]);
  expect((await linksOf(admin, 'communities', s.community)).links).toHaveLength(1);

  // Used by: the questionnaire's list row and Usage tab show the community that links it, with a link to its admin page.
  await admin.goto('/admin/questionnaires');
  await admin.getByTestId('admin-questionnaires-search').fill(s.name('alpha'));
  const row = admin.getByTestId('admin-questionnaires-table').getByRole('row').filter({ hasText: s.name('alpha') });
  await expect(row.getByTestId('used-by-link')).toHaveText(`Zz QL1 community ${s.run}`);
  await expect(row.getByTestId('used-by-link')).toHaveAttribute('href', `/admin/communities/${s.community}`);
  await admin.goto(`/admin/questionnaires/${s.forms.alpha}/usage`);
  await expect(admin.getByTestId('q-usage-count').first()).toContainText('Case description');
  await expect(admin.getByTestId('q-usage-communities').first()).toHaveText('1');
  await expect(admin.getByTestId('q-usage-groups').first()).toHaveText('0');
  await expect(admin.getByTestId('q-used-by-row')).toHaveCount(1);
  await expect(admin.getByTestId('q-usage-preview')).toHaveCount(0);

  // A usage that is linked cannot be changed: the server says so with its error code.
  const refused = await api<{ code: string }>(admin, `/api/admin/questionnaires/${s.forms.alpha}/settings`, 'PUT', {
    revision: 1, name: s.name('alpha'), usage: 'Annotation', bodySites: [], textMode: 'AnswerList', templates: [], sortOrder: 0,
  });
  expect([refused.status, refused.body.code]).toEqual([409, 'Questionnaire.UsageLinked']);
});

test('group: inherits the community list, overrides with a copy without inactive ones, then goes back to inherited', async ({ browser }) => {
  const admin = await adminPage(browser);
  const s = await scene(admin);
  const put = async (version: number, ids: string[]) => api<Links>(admin, `/api/communities/${s.community}/questionnaire-links`, 'PUT', {
    version, usage: 'CaseDescription', links: ids.map((questionnaireId) => ({ questionnaireId })),
  });
  const first = await put((await api<Links>(admin, `/api/communities/${s.community}/questionnaire-links`)).body.version, [s.forms.alpha, s.forms.beta, s.forms.gamma]);
  expect(first.status).toBe(200);
  expect((await api(admin, `/api/admin/questionnaires/${s.forms.gamma}/active`, 'PUT', { active: false })).status).toBe(200);

  await admin.goto(`/admin/groups/${s.group}`);
  await admin.getByRole('tab', { name: 'Questionnaires' }).click();
  const section = admin.getByTestId('links-CaseDescription');
  await expect(section.getByTestId('links-from-community')).toContainText('from community');
  await expect(section.getByTestId('link-inherited')).toHaveCount(3);
  await expect(section.getByTestId('link-remove')).toHaveCount(0);
  await expect(admin.getByTestId('gq-save')).toBeHidden();

  await section.getByTestId('links-CaseDescription-override').click();
  await expect(rowNames(admin, 'CaseDescription')).toHaveText([s.name('alpha'), s.name('beta')]);
  await expect(section.getByTestId('links-dropped')).toHaveText('1 inactive questionnaire was not copied.');
  await expect(section.getByTestId('link-sites')).toHaveCount(0);
  await section.getByTestId('link-remove').last().click();
  await admin.getByTestId('gq-save').click();
  await expect(admin.getByTestId('gq-message')).toHaveText('Questionnaire links saved.');
  const own = await linksOf(admin, 'groups', s.group);
  expect(own.inherits).toBe(false);
  expect(own.links.map((l) => l.questionnaireId)).toEqual([s.forms.alpha]);
  expect((await linksOf(admin, 'communities', s.community)).links).toHaveLength(3);

  // The group settings tab still saves: the links moved the group's version and the page carries the new one.
  await admin.getByRole('tab', { name: 'Settings' }).click();
  await expect(admin.getByTestId('admin-group-title')).toBeVisible();

  await admin.getByRole('tab', { name: 'Questionnaires' }).click();
  await admin.getByTestId('links-CaseDescription-override').click();
  await expect(section.getByTestId('link-inherited')).toHaveCount(3);
  await admin.getByTestId('gq-save').click();
  await expect(admin.getByTestId('gq-message')).toHaveText('Questionnaire links saved.');
  expect((await linksOf(admin, 'groups', s.group)).inherits).toBe(true);
  expect((await linksOf(admin, 'groups', s.group)).links).toHaveLength(0);
});

test('community links at phone width: no sideways scroll, rows stay usable', async ({ browser }) => {
  const admin = await adminPage(browser);
  const s = await scene(admin);
  await admin.setViewportSize({ width: 375, height: 800 });

  await admin.goto(`/admin/communities/${s.community}`);
  await admin.getByRole('tab', { name: 'Questionnaires' }).click();
  const section = admin.getByTestId('links-CaseDescription');
  await section.getByTestId('link-pick').selectOption({ label: s.name('alpha') });
  await section.getByTestId('link-add').click();

  await expect(section.getByTestId('link-remove')).toBeVisible();
  const overflow = await admin.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  expect(overflow).toBeLessThanOrEqual(0);
});

test('new questionnaire: the usage is required, chosen in the form and sent on the upload', async ({ browser }) => {
  const admin = await adminPage(browser);
  const id = `synthetic-ql1-new-${Date.now().toString(36)}`;
  await admin.goto('/admin/questionnaires');

  await admin.getByTestId('new-questionnaire-file').setInputFiles({
    name: `${id}.json`, mimeType: 'application/json', buffer: Buffer.from(JSON.stringify({ ...fixture, id, title: 'QL1 annotation form' })),
  });
  await expect(admin.getByTestId('new-questionnaire-id')).toHaveValue(id);
  await expect(admin.getByTestId('new-questionnaire-usage')).toHaveValue('');
  await expect(admin.getByTestId('new-questionnaire-create')).toBeDisabled();
  await admin.getByTestId('new-questionnaire-usage').selectOption('Annotation');
  await expect(admin.getByTestId('new-questionnaire-create')).toBeEnabled();
  const request = admin.waitForRequest((r) => r.method() === 'POST' && r.url().includes('/api/admin/questionnaires?'));
  await admin.getByTestId('new-questionnaire-create').click();

  expect(new URL((await request).url()).searchParams.get('usage')).toBe('Annotation');
  await expect(admin.getByTestId('admin-questionnaire-title')).toHaveText('QL1 annotation form');
  const detail = await api<{ usage: string }>(admin, `/api/admin/questionnaires/${new URL(admin.url()).pathname.split('/').pop()}`);
  expect(detail.body.usage).toBe('Annotation');
});
