import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, type Browser, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';
import { saveGroupRows, seededMember, signInThroughUi } from './helpers';
import { e2e } from './ports.mjs';

// W2, WIZ3, WIZ4: the scene of the case wizard spec (wiz3.spec.ts). One group of its own (Own, the seeded member in it, sorted last so the other
// specs keep theirs) with a template and a case-type list and four synthetic forms, which carry
// body sites: a form on the synthetic site C92, one on its part C92.0, two on C93 (admin order 1 and 2). The sites are the made-up ones of the value-set fixture
// the E2E server loads (test/iPath.Api.Tests/Fixtures/ValueSets).
const fixture = JSON.parse(readFileSync(join(import.meta.dirname, 'fixtures', 'w2-site-form.json'), 'utf8')) as Record<string, unknown>;
export const template = 'Patient:\nAge:\nQuestion:';

interface Group { id: string; name: string; communityId: string; membershipMode: string; access: { isMember: boolean } }
export interface Scene { group: string; forms: Record<string, string> }

export const api = <T>(page: Page, path: string, method = 'GET', body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, {
      method: m,
      headers: b === undefined ? {} : { 'Content-Type': 'application/json' },
      body: b === undefined ? undefined : JSON.stringify(b),
    });
    const type = response.headers.get('Content-Type') ?? '';
    return { status: response.status, body: type.includes('json') ? await response.json() : null };
  }, { p: path, m: method, b: body }) as Promise<{ status: number; body: T }>;

export async function memberPage(browser: Browser, width = 1280, height = 900): Promise<Page> {
  const member = seededMember();
  const page = await (await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', viewport: { width, height } })).newPage();
  await page.goto('/login');
  await signInThroughUi(page, member.email, member.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  return page;
}

let scene: Promise<Scene> | null = null;

async function createScene(browser: Browser): Promise<Scene> {
  const admin = await adminPage(browser);
  const member = await memberPage(browser);
  const home = ((await api<Group[]>(member, '/api/groups')).body).find((g) => g.membershipMode === 'Own' && g.access.isMember);
  if (!home) throw new Error('dev-member is in no Own group');
  const run = Date.now().toString(36);
  const memberId = (await api<{ account: { id: string } }>(member, '/api/account/me')).body.account.id;
  const makeGroup = async (label: string) => {
    const group = await api<{ id: string }>(admin, `/api/communities/${home.communityId}/groups`, 'POST', { name: `Zz WIZ3 ${label} ${run}`, membershipMode: 'Own' });
    expect(group.status).toBe(201);
    await saveGroupRows(admin, group.body.id, [{ userId: memberId, role: 'Member' }]);
    expect((await api(admin, `/api/groups/${group.body.id}/case-template`, 'PUT', { text: template })).status).toBe(200);
    expect((await api(admin, `/api/groups/${group.body.id}/case-types`, 'PUT', { caseTypes: ['Core biopsy', 'FNA', 'Excision'] })).status).toBe(200);
    return group.body.id;
  };
  const group = await makeGroup('wizard');

  const forms: Record<string, string> = {};
  for (const [key, name, sites, order] of [
    ['node', 'Synthetic lymph node', ['C92'], 1],
    ['neck', 'Synthetic head and neck node', ['C92.0'], 1],
    ['fna', 'Synthetic thyroid FNA', ['C93'], 1],
    ['resection', 'Synthetic thyroid resection', ['C93'], 2],
  ] as const) {
    const fhirId = `synthetic-w2-${key}-${run}`;
    const created = await admin.evaluate(async ({ id, form, title }) => {
      const data = new FormData();
      data.append('file', new Blob([JSON.stringify({ ...form, id, title })], { type: 'application/json' }), `${id}.json`);
      const response = await fetch(`/api/admin/questionnaires?usage=CaseDescription&name=${encodeURIComponent(title)}`, { method: 'POST', body: data });
      return { status: response.status, body: (await response.json()) as { id: string } };
    }, { id: fhirId, form: fixture, title: name });
    expect(created.status).toBe(201);
    const settings = await api(admin, `/api/admin/questionnaires/${created.body.id}/settings`, 'PUT', {
      revision: 0, name, usage: 'CaseDescription', bodySites: sites, textMode: 'AnswerList', templates: [], sortOrder: order,
    });
    expect(settings.status).toBe(200);
    forms[key] = created.body.id;
  }

  // The backend offers only linked questionnaires: the scene group links its four forms (an own list, so no other group or community changes).
  const links = await api<{ version: number }>(admin, `/api/groups/${group}/questionnaire-links`);
  expect(links.status).toBe(200);
  const linked = await api(admin, `/api/groups/${group}/questionnaire-links`, 'PUT', {
    version: links.body.version, usage: 'CaseDescription', links: ['node', 'neck', 'fna', 'resection'].map((key) => ({ questionnaireId: forms[key] })),
  });
  expect(linked.status).toBe(200);

  await admin.context().close();
  await member.context().close();
  return { group, forms };
}

export const sceneFor = (browser: Browser) => (scene ??= createScene(browser));
