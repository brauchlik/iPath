import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase } from './d1Helpers';

// Case list P2 in the browser: search and chips, paging with Back, endless scroll on the phone, mark all as read, the settings
// and members dialogs as a moderator, the admin page, the drafts page, the back button and the unpublish confirmation.
// Every group and case is synthetic and made through the API from the page; each test makes its own group.
test.use({ locale: 'en-GB' });
test.setTimeout(4 * 60_000);

async function newGroup(admin: Page, name: string, mode: 'Inherit' | 'Own'): Promise<string> {
  return admin.evaluate(async ({ name, mode }) => {
    const registration = (await (await fetch('/api/registration')).json()) as { id: string };
    const response = await fetch(`/api/communities/${registration.id}/groups`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name, membershipMode: mode }),
    });
    if (!response.ok) throw new Error(`group answered ${response.status}`);
    return ((await response.json()) as { id: string }).id;
  }, { name, mode });
}

async function manyCases(page: Page, groupId: string, count: number, prefix: string) {
  for (let i = 1; i <= count; i++) {
    await ownPublishedCase(page, groupId, `${prefix} ${String(i).padStart(2, '0')}`);
  }
}

const rows = (page: Page) => page.getByTestId('case-list').locator('.crow');

test('search and chips: filters live in the address, the server filters, opening a case reads it', async ({ browser }) => {
  const admin = await adminPage(browser);
  const group = await newGroup(admin, `P2 search ${Date.now()}`, 'Inherit');
  const sender = await newMember(browser, admin, 'p2sender');
  const reader = await newMember(browser, admin, 'p2reader');
  await ownPublishedCase(sender.page, group, 'Distal femur lesion, synthetic');
  await ownPublishedCase(sender.page, group, 'Rib, chondroid matrix, synthetic');

  await reader.page.goto(`/groups/${group}`);
  await expect(rows(reader.page)).toHaveCount(2);
  await expect(reader.page.getByTestId('icon-new')).toHaveCount(2);

  await reader.page.getByTestId('case-search').fill('FEMUR');
  await expect(reader.page).toHaveURL(/[?&]q=FEMUR/);
  await expect(rows(reader.page)).toHaveCount(1);
  await expect(rows(reader.page).first()).toContainText('Distal femur lesion');

  await reader.page.getByTestId('case-search').fill('');
  await expect(rows(reader.page)).toHaveCount(2);
  await reader.page.getByTestId('chip-mine').click();
  await expect(reader.page.getByTestId('case-empty')).toBeVisible();
  await reader.page.getByTestId('clear-filters').click();
  await expect(rows(reader.page)).toHaveCount(2);

  const visited = reader.page.waitForResponse((r) => r.url().endsWith('/visit') && r.status() === 204);
  await rows(reader.page).filter({ hasText: 'Rib' }).getByRole('link').click();
  await expect(reader.page.getByRole('heading', { level: 1, name: 'Rib, chondroid matrix, synthetic' })).toBeVisible();
  await visited;
  await reader.page.getByRole('button', { name: /^Back to List/ }).click();
  await reader.page.getByTestId('chip-unread').click();
  await expect(reader.page).toHaveURL(/unread=1/);
  await expect(rows(reader.page)).toHaveCount(1);
  await expect(rows(reader.page).first()).toContainText('Distal femur');
});

test('paging: pages on the desktop, Back restores the page, endless scroll on the phone', async ({ browser }) => {
  const admin = await adminPage(browser);
  const group = await newGroup(admin, `P2 paging ${Date.now()}`, 'Inherit');
  const sender = await newMember(browser, admin, 'p2pager');
  const reader = await newMember(browser, admin, 'p2pagerreader');
  await manyCases(sender.page, group, 27, 'Paging case');
  const page = reader.page;

  await page.goto(`/groups/${group}?sort=title`);
  await expect(rows(page)).toHaveCount(25);
  await expect(page.getByText('1–25 of 27')).toBeVisible();
  await page.getByRole('navigation', { name: 'Pages' }).getByRole('link', { name: /Next/ }).click();
  await expect(page).toHaveURL(/page=2/);
  await expect(rows(page)).toHaveCount(2);
  await rows(page).first().getByRole('link').click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Paging case 26');
  await page.goBack();
  await expect(page).toHaveURL(/sort=title&page=2|page=2&sort=title/);
  await expect(rows(page)).toHaveCount(2);

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(`/groups/${group}?sort=title`);
  await expect(rows(page)).toHaveCount(25);
  await expect(page.getByRole('navigation', { name: 'Pages' })).toHaveCount(0);
  await page.getByTestId('more-load').scrollIntoViewIfNeeded();
  await expect(rows(page)).toHaveCount(27);
});

test('mark all as read: asks first, then clears the unread cases and the sidebar number', async ({ browser }) => {
  const admin = await adminPage(browser);
  const group = await newGroup(admin, `P2 read ${Date.now()}`, 'Inherit');
  const sender = await newMember(browser, admin, 'p2readsender');
  const reader = await newMember(browser, admin, 'p2readreader');
  await manyCases(sender.page, group, 3, 'Unread case');
  const page = reader.page;

  await page.goto(`/groups/${group}`);
  await expect(page.getByTestId('icon-new')).toHaveCount(3);
  // The per-group "new" mark lives on the My groups page (UIMOB3: a symbol without a number); the sidebar has the two totals.
  const groupCount = async () => {
    await page.goto('/my/groups');
    return page.locator(`[data-group="${group}"]`).getByTestId('group-new-cases');
  };
  await expect(await groupCount()).toBeVisible();
  await expect(page.locator(`[data-group="${group}"]`).getByTestId('total-count')).toHaveText('3');
  await page.goto(`/groups/${group}`);
  await page.getByTestId('mark-all').click();
  await expect(page.getByTestId('confirm-message')).toHaveText('Mark all 3 unread cases in this group as read?');
  await page.getByTestId('confirm-cancel').click();
  await expect(page.getByTestId('icon-new')).toHaveCount(3);

  await page.getByTestId('mark-all').click();
  await page.getByTestId('confirm-ok').click();
  await expect(page.getByTestId('icon-new')).toHaveCount(0);
  await expect(page.getByTestId('mark-all')).toBeDisabled();
  await expect(await groupCount()).toHaveCount(0);
  await expect(page.locator(`[data-group="${group}"]`).getByTestId('total-count')).toHaveText('3');
});

test('moderator: the toolbar, the settings dialog with its refusal, the members dialog, and the admin page', async ({ browser }) => {
  const admin = await adminPage(browser);
  const name = `P2 settings ${Date.now()}`;
  const group = await newGroup(admin, name, 'Own');
  const member = await newMember(browser, admin, 'p2memberpanel');

  await admin.goto(`/groups/${group}`);
  await expect(admin.getByRole('heading', { level: 1, name })).toBeVisible();
  const bar = admin.getByTestId('block-actions').getByRole('button');
  await expect(bar.evaluateAll((all) => all.map((b) => b.getAttribute('data-action')))).resolves.toEqual(['home', 'newCase', 'info', 'settings', 'members']);
  await expect(admin.getByTestId('group-meta')).toHaveCount(0);
  await admin.getByRole('button', { name: /^Group info/ }).click();
  await expect(admin.getByTestId('group-meta')).toBeVisible();

  // Settings: rename, with the explanation of every setting; Never is refused while a blind case exists.
  await admin.getByRole('button', { name: 'Settings', exact: true }).click();
  const dialog = admin.locator('dialog.mdialog');
  await expect(dialog.getByTestId('settings-panel')).toBeVisible();
  const fields = dialog.getByTestId('settings-panel').locator('[data-setting]');
  expect(await fields.count()).toBeGreaterThan(0);
  expect(await fields.evaluateAll((all) => all.filter((f) => !f.querySelector('.hint')?.textContent?.trim()).map((f) => f.getAttribute('data-setting')))).toEqual([]);
  const renamed = `${name} renamed`;
  await dialog.getByLabel('Group name').fill(renamed);
  await dialog.getByTestId('settings-save').click();
  await expect(dialog.getByTestId('settings-saved')).toBeVisible();
  await dialog.getByRole('button', { name: 'Close' }).click();
  await expect(admin.getByRole('heading', { level: 1, name: renamed })).toBeVisible();

  const blind = await admin.evaluate(async (g) => {
    const send = (method: string, path: string, body: unknown) =>
      fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    await send('PUT', `/api/groups/${g}/blind-opinions`, { mode: 'Default' });
    return (await send('PUT', `/api/groups/${g}/blind-opinions`, { mode: 'Never' })).status;
  }, group);
  expect(blind).toBe(200);

  // Members (an Own group): the membership grid; add by user name, save, remove, save.
  await admin.getByRole('button', { name: 'Members', exact: true }).click();
  const dialogGrid = admin.locator('dialog.mdialog');
  await dialogGrid.getByTestId('group-members-add-input').fill(member.userName);
  await dialogGrid.getByTestId('group-members-add-option').filter({ hasText: member.userName }).click();
  await dialogGrid.getByTestId('mg-add-confirm').click();
  const added = dialogGrid.locator('tr').filter({ hasText: member.userName });
  await expect(added.getByTestId('role-Member')).toBeChecked();
  await added.getByTestId('row-remove').click();
  await dialogGrid.getByTestId('mg-save').click();
  await expect(dialogGrid.getByTestId('group-members-message')).toHaveText('Saved.');
  await expect(added).toHaveCount(0);
  await admin.keyboard.press('Escape');

  // The admin page: the same panels in tabs, for admins only.
  await admin.getByTestId('admin-link').click();
  await expect(admin.getByTestId('admin-group-title')).toHaveText(renamed);
  await expect(admin.getByTestId('settings-panel')).toBeVisible();
  await admin.getByTestId('tab-members').click();
  await expect(admin.getByTestId('group-members-grid')).toBeVisible();

  await member.page.goto(`/admin/groups/${group}`);
  await expect(member.page.getByTestId('admin-group-title')).toHaveCount(0);
});

test('blind opinions: Never is refused in place while a case has them on', async ({ browser }) => {
  const admin = await adminPage(browser);
  const group = await newGroup(admin, `P2 blind ${Date.now()}`, 'Inherit');
  await admin.evaluate(async (g) => {
    const send = (method: string, path: string, body: unknown) =>
      fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    await send('PUT', `/api/groups/${g}/blind-opinions`, { mode: 'Default' });
    const started = (await (await send('POST', `/api/groups/${g}/cases`, { title: 'Blind synthetic', blindOpinions: true })).json()) as { id: string; version: number };
    await send('POST', `/api/cases/${started.id}/publish`, { version: started.version });
  }, group);

  await admin.goto(`/groups/${group}`);
  await admin.getByRole('button', { name: 'Settings', exact: true }).click();
  const dialog = admin.locator('dialog.mdialog');
  await dialog.locator('[data-value="Never"]').click();
  await dialog.getByTestId('settings-save').click();
  await expect(dialog.getByTestId('setting-message')).toContainText('Not possible: 1 cases in this group still have blind opinions on');
});

test('drafts page: only my own drafts and unpublished cases, with a back button and an unpublish confirmation', async ({ browser }) => {
  const admin = await adminPage(browser);
  const group = await newGroup(admin, `P2 drafts ${Date.now()}`, 'Inherit');
  const sender = await newMember(browser, admin, 'p2drafts');
  const other = await newMember(browser, admin, 'p2draftsother');
  const page = sender.page;
  await page.evaluate(async (g) => {
    await fetch(`/api/groups/${g}/cases`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ title: 'My synthetic draft' }) });
  }, group);
  const published = await ownPublishedCase(page, group, 'My synthetic published');

  await page.goto(`/cases/${published}`);
  await expect(page.getByTestId('block-actions').getByRole('button').first()).toHaveAttribute('aria-label', 'Back to List');
  await page.getByRole('button', { name: 'Unpublish', exact: true }).click();
  await expect(page.getByTestId('confirm-message')).toContainText('Unpublish this case?');
  await page.getByTestId('confirm-cancel').click();
  await expect(page.getByTestId('case-header')).not.toContainText('Unpublished');
  await page.getByRole('button', { name: 'Unpublish', exact: true }).click();
  await page.getByTestId('confirm-ok').click();
  await expect(page.getByTestId('case-header')).toContainText('Unpublished');

  await page.getByTestId('nav-drafts').click();
  await expect(page).toHaveURL(/\/drafts$/);
  await expect(page.getByTestId('drafts-list').locator('li')).toHaveCount(2);
  await expect(page.getByTestId('icon-draft')).toHaveCount(1);
  await expect(page.getByTestId('icon-unpublished')).toHaveCount(1);
  await expect(page.getByTestId('drafts-count')).toContainText('2');

  await other.page.goto('/drafts');
  await expect(other.page.getByTestId('drafts-empty')).toBeVisible();
  await admin.goto('/drafts');
  await expect(admin.getByText('My synthetic')).toHaveCount(0);
});

test('person card: a business card only', async ({ browser }) => {
  const admin = await adminPage(browser);
  const group = await newGroup(admin, `P2 card ${Date.now()}`, 'Inherit');
  const sender = await newMember(browser, admin, 'p2card');
  const reader = await newMember(browser, admin, 'p2cardreader');
  await ownPublishedCase(sender.page, group, 'Card synthetic');

  await reader.page.goto(`/groups/${group}`);
  await rows(reader.page).first().getByTestId('person-name').click();
  const card = reader.page.getByTestId('person-card');
  await expect(card.getByTestId('person-card-name')).toHaveText('Anna Keller');
  await expect(card).not.toContainText('In this group');
  await expect(card).not.toContainText('Member since');
  await expect(card).not.toContainText('Cases sent');
});
