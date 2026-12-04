import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';
import { wizardToImages } from './helpers';

// R34 smoke (Chromium, synthetic data): admins start cases in the groups they manage without being members; "My groups" stays
// membership-only; a plain community member sees no action on a group it is not in. Ids come from API answers.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });

const api = <T = unknown>(page: Page, method: string, path: string, body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, {
      method: m,
      headers: b === undefined ? {} : { 'Content-Type': 'application/json' },
      body: b === undefined ? undefined : JSON.stringify(b),
    });
    const type = response.headers.get('Content-Type') ?? '';
    return { status: response.status, json: (type.includes('json') ? await response.json() : null) as T };
  }, { p: path, m: method, b: body });

const newCaseButton = (page: Page) => page.getByTestId('block-actions').getByRole('button', { name: 'New case' });

test('a non-member system admin and the community admin start cases; a plain member and another community\'s admin cannot; My groups lists memberships only', async ({ browser }) => {
  test.setTimeout(180_000);
  const stamp = Date.now().toString(36);
  const admin = await adminPage(browser);
  const home = (await api<{ id: string }>(admin, 'GET', '/api/registration')).json.id;
  const other = await api<{ id: string }>(admin, 'POST', '/api/communities', { name: `R34 other ${stamp}`, slug: `r34-${stamp}` });
  expect(other.status).toBe(201);
  const homeGroup = (await api<{ id: string }>(admin, 'POST', `/api/communities/${home}/groups`, { name: `R34 home ${stamp}`, membershipMode: 'Own' })).json.id;
  const otherGroup = (await api<{ id: string }>(admin, 'POST', `/api/communities/${other.json.id}/groups`, { name: `R34 other ${stamp}`, membershipMode: 'Own' })).json.id;

  const communityAdmin = await newMember(browser, admin, 'r34ca');
  const plain = await newMember(browser, admin, 'r34pl');
  expect((await api(admin, 'PUT', `/api/communities/${home}/members/${communityAdmin.userId}/role`, { role: 'Admin' })).status).toBe(200);

  // The system admin is no member of the group: the action shows, the wizard opens, the draft is its own.
  expect((await api<{ id: string }[]>(admin, 'GET', '/api/groups')).json.map((g) => g.id)).not.toContain(homeGroup);
  await admin.goto(`/groups/${homeGroup}`);
  await expect(newCaseButton(admin)).toBeVisible();
  await newCaseButton(admin).click();
  await expect(admin).toHaveURL(new RegExp(`/groups/${homeGroup}/new$`));
  await admin.getByLabel('Title', { exact: true }).fill(`R34 admin case ${stamp}`);
  await wizardToImages(admin);
  await expect(admin.getByTestId('wizard-images')).toBeVisible();
  await expect(admin).toHaveURL(/\/cases\/[0-9a-f-]+\/wizard$/);
  const caseId = /\/cases\/([0-9a-f-]+)\/wizard$/.exec(admin.url())?.[1] as string;
  const draft = await api<{ state: string; can: { edit: boolean; publish: boolean } }>(admin, 'GET', `/api/cases/${caseId}`);
  expect(draft.json).toMatchObject({ state: 'Draft', can: { edit: true, publish: true } });
  await admin.goto('/my/groups');
  await expect(admin.getByTestId('my-groups-table').or(admin.getByTestId('groups-empty'))).toBeVisible();
  await expect(admin.locator(`[data-group="${homeGroup}"]`)).toHaveCount(0);

  // The community admin of the group's community: the action in its community's group, none in the other community.
  await communityAdmin.page.goto(`/groups/${homeGroup}`);
  await expect(newCaseButton(communityAdmin.page)).toBeVisible();
  expect((await api<{ id: string }[]>(communityAdmin.page, 'GET', '/api/groups')).json.map((g) => g.id)).not.toContain(homeGroup);
  await communityAdmin.page.goto('/my/groups');
  await expect(communityAdmin.page.locator(`[data-group="${homeGroup}"]`)).toHaveCount(0);
  await communityAdmin.page.goto(`/groups/${otherGroup}`);
  await expect(communityAdmin.page.getByRole('heading', { level: 1 })).toBeVisible();
  await expect(newCaseButton(communityAdmin.page)).toHaveCount(0);
  expect((await api(communityAdmin.page, 'POST', `/api/groups/${otherGroup}/cases`, { title: 'refused' })).status).toBe(404);

  // A plain member of the community is in neither group: no group page, no action, no way in by the API.
  await plain.page.goto(`/groups/${homeGroup}`);
  await expect(newCaseButton(plain.page)).toHaveCount(0);
  expect((await api(plain.page, 'POST', `/api/groups/${homeGroup}/cases`, { title: 'refused' })).status).toBe(404);
});
