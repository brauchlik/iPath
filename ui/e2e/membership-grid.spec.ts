import { expect, test, type Locator, type Page } from '@playwright/test';
import { adminPage, newMember, type Member } from './d1Helpers';
import { saveGroupRows } from './helpers';

// M1 smoke: the membership grid in its four views, driven through the real UI against the real API. Every person and group is
// synthetic; groups and memberships are made through the API from the admin's page, each test with its own names.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(3 * 60_000);

interface Answer<T = unknown> { status: number; body: T }

async function api<T = unknown>(page: Page, method: string, path: string, body?: unknown): Promise<Answer<T>> {
  return page.evaluate(async ({ method, path, body }) => {
    const response = await fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
    return { status: response.status, body: response.status === 204 ? null : await response.json().catch(() => null) };
  }, { method, path, body }) as Promise<Answer<T>>;
}

async function communityId(admin: Page): Promise<string> {
  return (await api<{ id: string }>(admin, 'GET', '/api/registration')).body.id;
}

async function newGroup(admin: Page, name: string): Promise<string> {
  const made = await api<{ id: string }>(admin, 'POST', `/api/communities/${await communityId(admin)}/groups`, { name, membershipMode: 'Own' });
  expect(made.status).toBe(201);
  return made.body.id;
}

async function manyGroups(admin: Page, prefix: string, count: number): Promise<string[]> {
  const community = await communityId(admin);
  return admin.evaluate(async ({ community, prefix, count }) => Promise.all(Array.from({ length: count }, async (_, i) => {
    const response = await fetch(`/api/communities/${community}/groups`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name: `${prefix} ${String(i + 1).padStart(2, '0')}`, membershipMode: 'Own' }),
    });
    return ((await response.json()) as { id: string }).id;
  })), { community, prefix, count });
}

const row = (page: Page, text: string): Locator => page.locator('tr').filter({ hasText: text });
const message = (page: Page, testid: string) => page.getByTestId(`${testid}-message`);
const save = (page: Page) => page.getByTestId('mg-save');
// The pending counter lives in the shared floating bar, which exists only while there are changes.
const pending = (page: Page) => page.getByTestId('savebar-note');
const noBar = (page: Page) => page.getByTestId('savebar');

async function expectSaved(page: Page, testid: string) {
  await save(page).click();
  await expect(message(page, testid)).toHaveText('Saved.');
}

test('user > Groups: pending changes survive paging, searching and filtering; one Save; ban needs a reason; Add', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mgtarget');
  const prefix = `M1 grid ${Date.now().toString(36)}`;
  const groups = await manyGroups(admin, prefix, 31);
  const items = groups.slice(0, 30).map((groupId) => ({ groupId, role: 'Member', consultant: false, banReason: null }));
  expect((await api(admin, 'PUT', `/api/admin/users/${target.userId}/group-memberships`, { items })).status).toBe(204);

  const page = admin;
  await page.goto(`/admin/users/${target.userId}/groups`);
  const id = 'user-groups';
  await expect(page.getByTestId(`${id}-count`)).toHaveText('30');
  await expect(page.getByTestId(`${id}-table`).locator('tbody tr')).toHaveCount(25);
  await expect(noBar(page)).toHaveCount(0);

  await row(page, `${prefix} 01`).getByTestId('role-Moderator').check();
  await expect(pending(page)).toHaveText('1 change, not saved');
  await expect(row(page, `${prefix} 01`)).toHaveClass(/changed/);

  await page.getByTestId(`${id}-pager`).getByRole('button', { name: '2', exact: true }).click();
  await expect(page.getByTestId(`${id}-table`).locator('tbody tr')).toHaveCount(5);
  await row(page, `${prefix} 28`).getByTestId('role-Banned').check();
  await expect(pending(page)).toHaveText('2 changes, not saved');

  await save(page).click();
  await expect(message(page, id)).toHaveText('A ban needs a reason.');
  await expect(save(page)).toBeEnabled();
  await row(page, `${prefix} 28`).getByTestId('ban-reason').fill('Posted advertising (synthetic).');

  await page.getByTestId(`${id}-pager`).getByRole('button', { name: '1', exact: true }).click();
  await expect(row(page, `${prefix} 01`).getByTestId('role-Moderator')).toBeChecked();
  await page.getByTestId(`${id}-search`).fill(`${prefix} 05`);
  await expect(page.getByTestId(`${id}-table`).locator('tbody tr')).toHaveCount(1);
  await expect(pending(page)).toHaveText('2 changes, not saved');
  await page.getByTestId(`${id}-search`).fill('');
  await expect(page.getByTestId(`${id}-count`)).toHaveText('30');

  await expect(row(page, `${prefix} 02`).getByTestId('consultant')).toBeDisabled();
  await expect(row(page, `${prefix} 02`).getByTestId('consultant')).toHaveAttribute('title', 'not available as consultant (profile)');

  const sent = page.waitForRequest((r) => r.method() === 'PUT' && r.url().endsWith('/group-memberships'));
  await expectSaved(page, id);
  const payload = (await sent).postDataJSON() as { items: { groupId: string; role: string; banReason: string | null }[] };
  expect(payload.items).toHaveLength(2);
  expect(payload.items.map((i) => i.role).sort()).toEqual(['Banned', 'Moderator']);
  expect(payload.items.find((i) => i.role === 'Banned')?.banReason).toBe('Posted advertising (synthetic).');

  await expect(row(page, `${prefix} 01`).getByTestId('role-Moderator')).toBeChecked();
  await page.getByTestId('chip-banned').click();
  await expect(page.getByTestId(`${id}-count`)).toHaveText('1');
  await expect(row(page, `${prefix} 28`).getByTestId('role-Banned')).toBeChecked();
  await expect(row(page, `${prefix} 28`).getByTestId('ban-reason-text')).toContainText('Posted advertising');
  await page.getByTestId('chip-moderator').click();
  await expect(page.getByTestId(`${id}-count`)).toHaveText('1');
  await page.getByTestId('chip-all').click();

  // Add (REVIEW1): pick, confirm in the dialog, saved at once. An edit of another row stays pending, neither saved nor dropped.
  await row(page, `${prefix} 05`).getByTestId('role-Moderator').check();
  const add = page.getByTestId(`${id}-add-input`);
  await add.fill(`${prefix} 31`);
  await page.getByTestId(`${id}-add-option`).filter({ hasText: `${prefix} 31` }).click();
  await expect(page.getByTestId('mg-add-who')).toHaveText(`${prefix} 31`);
  await page.getByTestId('mg-add-confirm').click();
  await expect(page.getByTestId('mg-add-dialog')).toHaveCount(0);
  await expect(page.getByTestId(`${id}-added`)).toHaveText(`${prefix} 31 added.`);
  // REVIEW2 (R10): the list is filtered to the new entry (search set to its name, chip All), so it is visible whatever filter was set. The edit of another row stays pending.
  await expect(page.getByTestId(`${id}-search`)).toHaveValue(`${prefix} 31`);
  await expect(row(page, `${prefix} 31`).getByTestId('role-Member')).toBeChecked();
  await expect(row(page, `${prefix} 31`)).not.toHaveClass(/changed/);
  await expect(pending(page)).toHaveText('1 change, not saved');
  await page.getByTestId(`${id}-search`).fill('');
  await expect(page.getByTestId(`${id}-count`)).toHaveText('31');
  await expect(row(page, `${prefix} 05`)).toHaveClass(/changed/);

  // The search of the add box and the list agree: the new member is "already a member".
  await add.fill(`${prefix} 31`);
  await expect(page.getByTestId(`${id}-add-option`).filter({ hasText: `${prefix} 31` })).toHaveAttribute('data-state', 'listed');
  await expectSaved(page, id);
  await expect(row(page, `${prefix} 05`).getByTestId('role-Moderator')).toBeChecked();
  await page.getByTestId(`${id}-search`).fill(`${prefix} 31`);

  await row(page, `${prefix} 31`).getByTestId('row-remove').click();
  await expect(row(page, `${prefix} 31`)).toHaveClass(/none/);
  await row(page, `${prefix} 31`).getByTestId('row-undo').click();
  await expect(noBar(page)).toHaveCount(0);
});

test('the floating bar (R46): with more rows than fit, a change shows the bar in the viewport without scrolling, with the count; Cancel reverts, Save works', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mgfloat');
  const prefix = `UP2 grid ${Date.now().toString(36)}`;
  const groups = await manyGroups(admin, prefix, 30);
  const items = groups.map((groupId) => ({ groupId, role: 'Member', consultant: false, banReason: null }));
  expect((await api(admin, 'PUT', `/api/admin/users/${target.userId}/group-memberships`, { items })).status).toBe(204);

  const page = admin;
  await page.goto(`/admin/users/${target.userId}/groups`);
  const id = 'user-groups';
  const table = page.getByTestId(`${id}-table`).locator('tbody tr');
  await expect(table).toHaveCount(25);
  await expect(noBar(page)).toHaveCount(0);
  // The table is longer than the window, so the old footer would be below the fold.
  const last = (await table.last().boundingBox())!;
  expect(last.y + last.height).toBeGreaterThan(900);

  await row(page, `${prefix} 01`).getByTestId('role-Moderator').check();
  await expect(noBar(page)).toBeInViewport();
  await expect(save(page)).toBeInViewport();
  await expect(page.getByTestId('mg-cancel')).toBeInViewport();
  await expect(pending(page)).toHaveText('1 change, not saved');
  // Flush at the bottom, from the sidebar's edge to the window's right edge.
  const side = (await page.getByTestId('sidebar').boundingBox())!;
  // The bar slides in for a moment, so it is measured once it stands still.
  await expect.poll(async () => { const b = (await noBar(page).boundingBox())!; return Math.round(b.y + b.height); }).toBe(900);
  const bar = (await noBar(page).boundingBox())!;
  expect(bar.x).toBeCloseTo(side.x + side.width, 0);
  expect(bar.x + bar.width).toBeCloseTo(1280, 0);
  await page.getByTestId(`${id}-pager`).scrollIntoViewIfNeeded();
  await expect(noBar(page)).toBeInViewport();

  await row(page, `${prefix} 02`).getByTestId('role-Banned').check();
  await expect(pending(page)).toHaveText('2 changes, not saved');
  await page.getByTestId('mg-cancel').click();
  await expect(noBar(page)).toHaveCount(0);
  await expect(row(page, `${prefix} 01`).getByTestId('role-Member')).toBeChecked();
  await expect(row(page, `${prefix} 02`).getByTestId('role-Member')).toBeChecked();

  await row(page, `${prefix} 03`).getByTestId('role-Moderator').check();
  await expect(save(page)).toBeInViewport();
  await save(page).click();
  await expect(message(page, id)).toHaveText('Saved.');
  await expect(row(page, `${prefix} 03`).getByTestId('role-Moderator')).toBeChecked();
  await expect(save(page)).toHaveCount(0);
});

async function groupWithPeople(admin: Page, prefix: string, people: { member: Member; moderator: Member; viewer: Member }) {
  const group = await newGroup(admin, prefix);
  await saveGroupRows(admin, group, [
    { userId: people.member.userId, role: 'Member' },
    { userId: people.moderator.userId, role: 'Moderator' },
    { userId: people.viewer.userId, role: 'Moderator' },
  ]);
  return group;
}

test('group > Members as a moderator: Moderator rows are read-only, a ban needs a reason, the Add refuses a banned person', async ({ browser }) => {
  const admin = await adminPage(browser);
  const member = await newMember(browser, admin, 'mgmember');
  const moderator = await newMember(browser, admin, 'mgmoderator');
  const viewer = await newMember(browser, admin, 'mgviewer');
  const group = await groupWithPeople(admin, `M1 members ${Date.now().toString(36)}`, { member, moderator, viewer });

  const page = viewer.page;
  await page.goto(`/groups/${group}`);
  await page.getByTestId('block-actions').locator('[data-action="members"]').click();
  const id = 'group-members';
  await expect(page.getByTestId(`${id}-table`)).toBeVisible();
  await expect(page).not.toHaveURL(/[?&](p|q|f|sort)=/);

  const moderatorRow = row(page, moderator.userName);
  await expect(moderatorRow.getByTestId('role-Moderator')).toBeChecked();
  for (const role of ['Member', 'Moderator', 'Banned']) await expect(moderatorRow.getByTestId(`role-${role}`)).toBeDisabled();
  await expect(moderatorRow.getByTestId('row-remove')).toBeDisabled();
  await expect(row(page, viewer.userName).getByTestId('role-Moderator')).toBeDisabled();

  const memberRow = row(page, member.userName);
  await expect(memberRow.getByTestId('role-Member')).toBeChecked();
  await expect(memberRow.getByTestId('role-Moderator')).toBeDisabled();
  await memberRow.getByTestId('role-Banned').check();
  await memberRow.getByTestId('ban-reason').fill('Rude to other members (synthetic).');
  await expect(pending(page)).toHaveText('1 change, not saved');
  await expectSaved(page, id);
  await expect(row(page, member.userName).getByTestId('role-Banned')).toBeChecked();
  await expect(row(page, member.userName).getByTestId('ban-reason-text')).toContainText('Rude to other members');

  await expect(page.getByTestId(`${id}-add-all`)).toHaveCount(0);
  await page.getByTestId(`${id}-add-input`).fill(member.userName);
  const option = page.getByTestId(`${id}-add-option`).filter({ hasText: member.userName });
  await expect(option).toHaveAttribute('data-state', 'banned');
  await option.click({ force: true });
  await expect(page.getByTestId('mg-add-dialog')).toHaveCount(0);
  await expect(save(page)).toHaveCount(0);

  await memberRow.getByTestId('role-Member').check();
  await expectSaved(page, id);
  await expect(row(page, member.userName).getByTestId('role-Member')).toBeChecked();
});

test('community > Members as a community admin: a ban needs a reason; Admin rows stay with the system admin', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mgcommunity');
  const viewer = await newMember(browser, admin, 'mgcommadmin');
  const community = await communityId(admin);
  const promoted = await api(admin, 'PUT', `/api/communities/${community}/member-rows`, { items: [{ userId: viewer.userId, role: 'Admin', expectedRole: 'Member' }] });
  expect(promoted.status).toBe(204);

  const page = viewer.page;
  await page.goto(`/admin/communities/${community}`);
  await page.getByTestId('tab-members').click();
  const id = 'community-members';
  await page.getByTestId(`${id}-search`).fill(target.userName);
  const targetRow = row(page, target.userName);
  await expect(targetRow).toHaveCount(1);
  await expect(targetRow.getByTestId('role-Admin')).toBeDisabled();
  await targetRow.getByTestId('role-Banned').check();
  await save(page).click();
  await expect(message(page, id)).toHaveText('A ban needs a reason.');
  await targetRow.getByTestId('ban-reason').fill('Left the programme (synthetic).');
  await expectSaved(page, id);
  await expect(row(page, target.userName).getByTestId('role-Banned')).toBeChecked();

  await page.getByTestId(`${id}-add-input`).fill(target.userName);
  await expect(page.getByTestId(`${id}-add-option`).filter({ hasText: target.userName })).toHaveAttribute('data-state', 'banned');

  await page.keyboard.press('Escape');
  await page.getByTestId('chip-banned').click();
  await expect(row(page, target.userName)).toHaveCount(1);
});

test('user > Communities and the community ban: the system admin sets Admin, bans, and the group rows turn read-only', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mgcomm2');
  const group = await newGroup(admin, `M1 banned in community ${Date.now().toString(36)}`);
  await saveGroupRows(admin, group, [{ userId: target.userId, role: 'Member' }]);

  const page = admin;
  await page.goto(`/admin/users/${target.userId}/communities`);
  const id = 'user-communities';
  await expect(page.getByTestId(`${id}-count`)).toHaveText('1');
  const communityRow = page.getByTestId(`${id}-table`).locator('tbody tr').first();
  await communityRow.getByTestId('role-Admin').check();
  await expectSaved(page, id);
  await expect(communityRow.getByTestId('role-Admin')).toBeChecked();
  await communityRow.getByTestId('role-Banned').check();
  await communityRow.getByTestId('ban-reason').fill('Account misuse (synthetic).');
  await expectSaved(page, id);
  await expect(communityRow.getByTestId('role-Banned')).toBeChecked();

  await page.getByTestId('tab-groups').click();
  const groupRow = row(page, 'M1 banned in community');
  await expect(groupRow.getByTestId('banned-in-community')).toBeVisible();
  for (const role of ['Member', 'Moderator', 'Banned']) await expect(groupRow.getByTestId(`role-${role}`)).toBeDisabled();
  await expect(groupRow.getByTestId('row-remove')).toBeDisabled();

  await page.getByTestId('tab-communities').click();
  await expect(page.getByTestId(`${id}-table`)).toBeVisible();
  await expect(page.getByTestId('user-groups-grid')).toHaveCount(0);
  await expect(page).not.toHaveURL(/[?&]p=/);
});

test('group > Members as the system admin: the pure Inherit group lists community members, Banned is not offered, Moderator is', async ({ browser }) => {
  const admin = await adminPage(browser);
  const person = await newMember(browser, admin, 'mginherit');
  const community = await communityId(admin);
  const made = await api<{ id: string }>(admin, 'POST', `/api/communities/${community}/groups`, { name: `M1 inherit ${Date.now().toString(36)}`, membershipMode: 'Inherit' });
  expect(made.status).toBe(201);

  await admin.goto(`/admin/groups/${made.body.id}`);
  await admin.getByTestId('tab-members').click();
  const id = 'group-members';
  await expect(admin.getByTestId('mg-inherit-note')).toBeVisible();
  await admin.getByTestId(`${id}-search`).fill(person.userName);
  const listed = row(admin, person.userName);
  await expect(listed.getByTestId('inherited')).toBeVisible();
  await expect(listed.getByTestId('role-Banned')).toBeDisabled();
  await expect(listed.getByTestId('row-remove')).toHaveCount(0);
  await listed.getByTestId('role-Moderator').check();
  await expectSaved(admin, id);
  await expect(row(admin, person.userName).getByTestId('role-Moderator')).toBeChecked();
  await expect(row(admin, person.userName).getByTestId('inherited')).toHaveCount(0);
});

test('a row banned by someone else after the load: Save is refused as stale, the list reloads and the row stays banned', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mgstale');
  const group = await newGroup(admin, `M1 stale ${Date.now().toString(36)}`);
  await saveGroupRows(admin, group, [{ userId: target.userId, role: 'Member' }]);

  await admin.goto(`/admin/users/${target.userId}/groups`);
  const id = 'user-groups';
  const groupRow = row(admin, 'M1 stale');
  await expect(groupRow.getByTestId('role-Member')).toBeChecked();
  await groupRow.getByTestId('role-Moderator').check();

  const banned = await api(admin, 'PUT', `/api/admin/users/${target.userId}/group-memberships`, {
    items: [{ groupId: group, role: 'Banned', consultant: false, banReason: 'Banned meanwhile (synthetic).', expectedRole: 'Member', expectedConsultant: false }],
  });
  expect(banned.status).toBe(204);

  await save(admin).click();
  await expect(message(admin, id)).toHaveText(/changed by someone else since it was loaded/);
  await expect(row(admin, 'M1 stale').getByTestId('role-Banned')).toBeChecked();
  await expect(save(admin)).toHaveCount(0);
});

test('a row removed by someone else after the load: the stale change is dropped by name and a later Save succeeds', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mgremoved');
  const prefix = `M1 removed ${Date.now().toString(36)}`;
  const [gone, other] = await manyGroups(admin, prefix, 2) as [string, string];
  const items = [gone, other].map((groupId) => ({ groupId, role: 'Member', consultant: false, banReason: null }));
  expect((await api(admin, 'PUT', `/api/admin/users/${target.userId}/group-memberships`, { items })).status).toBe(204);

  await admin.goto(`/admin/users/${target.userId}/groups`);
  const id = 'user-groups';
  await row(admin, `${prefix} 01`).getByTestId('role-Moderator').check();
  await row(admin, `${prefix} 02`).getByTestId('role-Moderator').check();

  const removed = await api(admin, 'PUT', `/api/admin/users/${target.userId}/group-memberships`, {
    items: [{ groupId: gone, role: null, consultant: false, expectedRole: 'Member', expectedConsultant: false }],
  });
  expect(removed.status).toBe(204);

  await save(admin).click();
  await expect(message(admin, id)).toContainText(`${prefix} 01`);
  await expect(message(admin, id)).toContainText('changed by someone else');
  await expect(row(admin, `${prefix} 01`)).toHaveCount(0);
  await expect(row(admin, `${prefix} 02`).getByTestId('role-Moderator')).toBeChecked();

  await expectSaved(admin, id);
  await expect(row(admin, `${prefix} 02`).getByTestId('role-Moderator')).toBeChecked();
});

test('unsaved changes: leaving a tab asks first; cancel keeps the change, confirm leaves', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mgunsaved');
  const group = await newGroup(admin, `M1 unsaved ${Date.now().toString(36)}`);
  await saveGroupRows(admin, group, [{ userId: target.userId, role: 'Member' }]);

  await admin.goto(`/admin/users/${target.userId}/groups`);
  await row(admin, 'M1 unsaved').getByTestId('role-Moderator').check();
  await expect(pending(admin)).toHaveText('1 change, not saved');

  const asked: string[] = [];
  admin.once('dialog', (d) => { asked.push(d.message()); void d.dismiss(); });
  await admin.getByTestId('tab-communities').click();
  expect(asked).toHaveLength(1);
  expect(asked[0]).toContain('1 unsaved change');
  await expect(admin).toHaveURL(/\/groups$/);
  await expect(pending(admin)).toHaveText('1 change, not saved');

  admin.once('dialog', (d) => void d.accept());
  await admin.getByTestId('tab-communities').click();
  await expect(admin).toHaveURL(/\/communities$/);
  await expect(admin.getByTestId('user-communities-table')).toBeVisible();
});

test('unsaved changes: browser Back between tabs asks first, once; dismiss keeps the address and the change', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mgunsavedback');
  const group = await newGroup(admin, `M1 back ${Date.now().toString(36)}`);
  await saveGroupRows(admin, group, [{ userId: target.userId, role: 'Member' }]);

  await admin.goto(`/admin/users/${target.userId}/communities`);
  await expect(admin.getByTestId('user-communities-table')).toBeVisible();
  await admin.getByTestId('tab-groups').click();
  await expect(admin).toHaveURL(/\/groups$/);
  await row(admin, 'M1 back').getByTestId('role-Moderator').check();
  await expect(pending(admin)).toHaveText('1 change, not saved');

  const asked: string[] = [];
  admin.on('dialog', (d) => { asked.push(d.message()); void (asked.length === 1 ? d.dismiss() : d.accept()); });
  await admin.goBack();
  await expect.poll(() => asked.length).toBe(1);
  await expect(admin).toHaveURL(/\/groups$/);
  await expect(pending(admin)).toHaveText('1 change, not saved');
  await expect(row(admin, 'M1 back').getByTestId('role-Moderator')).toBeChecked();

  await admin.goBack();
  await expect(admin).toHaveURL(/\/communities$/);
  await expect(admin.getByTestId('user-communities-table')).toBeVisible();
  expect(asked).toHaveLength(2);
});

test('inherited members: listed from the community, a moderator bans one; the all-users option is for admins only', async ({ browser }) => {
  const admin = await adminPage(browser);
  const target = await newMember(browser, admin, 'mginhtarget');
  const viewer = await newMember(browser, admin, 'mginhviewer');
  const made = await api<{ id: string }>(admin, 'POST', `/api/communities/${await communityId(admin)}/groups`, { name: `M1 delta ${Date.now().toString(36)}`, membershipMode: 'InheritDelta' });
  expect(made.status).toBe(201);
  await saveGroupRows(admin, made.body.id, [{ userId: viewer.userId, role: 'Moderator' }]);

  const page = viewer.page;
  await page.goto(`/groups/${made.body.id}`);
  await page.getByTestId('block-actions').locator('[data-action="members"]').click();
  const id = 'group-members';
  await page.getByTestId(`${id}-search`).fill(target.userName);
  const targetRow = row(page, target.userName);
  await expect(targetRow.getByTestId('inherited')).toBeVisible();
  await expect(targetRow.getByTestId('row-remove')).toHaveCount(0);
  await expect(targetRow.getByTestId('role-Moderator')).toBeDisabled();
  await expect(page.getByTestId(`${id}-add-all`)).toHaveCount(0);
  await targetRow.getByTestId('role-Banned').check();
  await targetRow.getByTestId('ban-reason').fill('Not suitable for this group (synthetic).');
  await expectSaved(page, id);
  await expect(row(page, target.userName).getByTestId('role-Banned')).toBeChecked();
  await expect(row(page, target.userName).getByTestId('inherited')).toHaveCount(0);

  await admin.goto(`/admin/groups/${made.body.id}`);
  await admin.getByTestId('tab-members').click();
  await expect(admin.getByTestId(`${id}-add-all`)).toBeVisible();
});
