import { expect, type Page, test } from '@playwright/test';
import { adminPage, muteToasts, newGroup, newMember, ownPublishedCase } from './d1Helpers';

// K1c in the browser (Chromium), on the synthetic value sets the run's server loads from test/iPath.Api.Tests/Fixtures/ValueSets (made-up codes and
// titles; no ICD-O data): a flat morphology pick on a comment, a topography tree pick in the Forms wizard, and the toggle and value set selects of
// the group settings. Fresh synthetic member and case; the group's settings are put back at the end.
test.use({ locale: 'en-GB' });
test.setTimeout(3 * 60_000);

const call = <T>(page: Page, path: string, method = 'GET', body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, { method: m, headers: b === undefined ? {} : { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    const type = response.headers.get('Content-Type') ?? '';
    return { status: response.status, body: type.includes('json') ? await response.json() : null };
  }, { p: path, m: method, b: body }) as Promise<{ status: number; body: T }>;

async function saveSettings(admin: Page, groupId: string, changes: Record<string, unknown>) {
  const group = await call<{ version: number }>(admin, `/api/groups/${groupId}`);
  const saved = await call(admin, `/api/groups/${groupId}/settings`, 'PUT', { version: group.body.version, ...changes });
  expect(saved.status).toBe(200);
}

test('a flat morphology pick on a comment: search, pick by keyboard, the code with its title on the thread', async ({ browser }) => {
  const admin = await adminPage(browser);
  const groupId = await newGroup(admin, `K1c comment ${Date.now().toString(36)}`);
  const member = await newMember(browser, admin, 'k1c');
  await muteToasts(member.page);
  const caseId = await ownPublishedCase(member.page, groupId, `K1c case ${Date.now()}`);
  await saveSettings(admin, groupId, { morphologyField: { Comment: 'on' } });
  try {
    await member.page.goto(`/cases/${caseId}`);
    const discussion = member.page.getByTestId('discussion');
    const search = discussion.getByTestId('morphology-search');
    await search.click();
    await expect(discussion.getByTestId('morphology-option')).toHaveText([
      /9901\/3\s*Sample neoplasm A, malignant/, /9902\/0/, /9903\/1/, /9904\/2/, /9905\/6/,
    ]);
    await search.fill('metastatic');
    await expect(discussion.getByTestId('morphology-option')).toHaveCount(1);
    await search.press('Enter');
    await expect(discussion.getByTestId('morphology-chosen')).toContainText('9905/6 Sample neoplasm E, metastatic');

    const text = `Coded comment ${Date.now()}`;
    await discussion.getByLabel('Write a comment').fill(text);
    await discussion.getByRole('button', { name: 'Send' }).click();
    const posted = discussion.getByTestId('comment').filter({ hasText: text });
    await expect(posted.getByTestId('comment-morphology')).toContainText('9905/6 Sample neoplasm E, metastatic');
    await member.page.reload();
    await expect(discussion.getByTestId('comment').filter({ hasText: text }).getByTestId('comment-morphology')).toContainText('9905/6');
  } finally {
    await saveSettings(admin, groupId, { morphologyField: { Comment: 'inherit' } });
  }
});

test('a topography tree pick in the case wizard: heading, site, sub-site; and a search hit at any level', async ({ browser }) => {
  const admin = await adminPage(browser);
  const groupId = await newGroup(admin, `K1c wizard ${Date.now().toString(36)}`);
  const member = await newMember(browser, admin, 'k1ct');
  await member.page.goto(`/groups/${groupId}/new`);
  await member.page.getByTestId('wizard-next').click();
  await expect(member.page.getByTestId('site-picker')).toBeVisible();
  await member.page.getByTestId('site-regions').getByRole('button', { name: 'Sample region' }).click();
  await member.page.getByTestId('site-level').getByRole('button', { name: /^Sample site two/ }).click();
  await member.page.getByTestId('site-level').getByRole('button', { name: /^Sample site two, part one/ }).click();
  await expect(member.page.getByTestId('site-chosen')).toContainText('Sample site two, part one C92.1');
  await member.page.getByTestId('site-clear').click();

  await member.page.getByTestId('site-search').fill('part zero');
  const hit = member.page.getByTestId('site-results').getByRole('button', { name: /Sample site two, part zero\s*C92\.0/ });
  await expect(hit).toContainText('Sample region › Sample site two');
  await hit.click();
  await expect(member.page.getByTestId('wizard-images').or(member.page.getByTestId('wizard-lhc')).first()).toBeVisible();
});

test('group settings: the morphology switch and the value set selects are saved with ONE request and shown again', async ({ browser }) => {
  const admin = await adminPage(browser);
  const groupId = await newGroup(admin, `K1c settings ${Date.now().toString(36)}`);
  const puts: string[] = [];
  admin.on('request', (request) => {
    if (request.method() === 'PUT' && request.url().includes(`/api/groups/${groupId}`)) puts.push(new URL(request.url()).pathname);
  });

  await admin.goto(`/admin/groups/${groupId}`);
  await expect(admin.locator('#set-morphologyValueSet')).toBeEnabled();
  expect(await admin.locator('#set-morphologyValueSet option').allTextContents()).toEqual(['As the community', 'Sample morphology set', 'Sample morphology set 4']);
  await admin.locator('#set-morphologyValueSet').selectOption('icdo-morpho-4');
  await admin.locator('#set-topographyValueSet').selectOption('icdo-topo-bones');
  await admin.locator('[data-setting="morphologyField.FollowUp"] button[data-value="on"]').click();
  await admin.getByTestId('settings-save').click();
  await expect(admin.getByTestId('settings-saved')).toBeVisible();
  expect(puts).toEqual([`/api/groups/${groupId}/settings`]);

  await admin.reload();
  await expect(admin.locator('#set-morphologyValueSet')).toHaveValue('icdo-morpho-4');
  await expect(admin.locator('#set-topographyValueSet')).toHaveValue('icdo-topo-bones');
  await expect(admin.locator('[data-setting="morphologyField.FollowUp"] button.on')).toHaveAttribute('data-value', 'on');

  await admin.locator('#set-morphologyValueSet').selectOption('');
  await admin.locator('#set-topographyValueSet').selectOption('');
  await admin.locator('[data-setting="morphologyField.FollowUp"] button[data-value="inherit"]').click();
  await admin.getByTestId('settings-save').click();
  await expect(admin.getByTestId('settings-saved')).toBeVisible();
  const group = await call<{ valueSets: { morphology: string | null; topography: string | null }; commentTypes: { type: string; ownMorphology: boolean | null }[] }>(admin, `/api/groups/${groupId}`);
  expect(group.body.valueSets).toMatchObject({ morphology: null, topography: null });
  expect(group.body.commentTypes.find((t) => t.type === 'FollowUp')?.ownMorphology).toBeNull();
});
