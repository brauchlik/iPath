import { expect, test } from '@playwright/test';
import { adminPage, newGroup, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { saveGroupRows, wizardToImages } from './helpers';

// UI P3 in the browser: the window-style block on the group and case pages, the toolbar (hidden actions, one line with the +n toggle), the person
// card and the blind-opinions option. Fresh synthetic members, so a test never meets the data of another test or browser.
test.use({ locale: 'en-GB' });
test.setTimeout(3 * 60_000);

const buttons = (page: import('@playwright/test').Page) => page.getByTestId('block-actions').getByRole('button');

test('toolbar: each person sees only the actions they may use, and what does not fit sits behind the +n toggle', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'tbsender');
  const reader = await newMember(browser, admin, 'tbreader');
  const title = `Synthetic toolbar case ${Date.now()}`;
  const caseId = await ownPublishedCase(sender.page, groupId, title);

  await reader.page.goto(`/cases/${caseId}`);
  await expect(reader.page.getByRole('heading', { level: 1, name: title })).toBeVisible();
  await expect(buttons(reader.page).evaluateAll((all) => all.map((b) => b.getAttribute('aria-label')))).resolves.toEqual(['Back to List', 'Comment', 'Start a room']);

  await sender.page.goto(`/cases/${caseId}`);
  await expect(sender.page.getByRole('heading', { level: 1, name: title })).toBeVisible();
  await expect(buttons(sender.page).evaluateAll((all) => all.map((b) => b.getAttribute('aria-label')))).resolves.toEqual(['Back to List', 'Comment', 'Edit', 'Add images', 'Start a room', 'Unpublish']);
  await expect(buttons(sender.page).getByText('Images', { exact: true })).toBeVisible();
  await expect(buttons(sender.page).nth(1)).toHaveAttribute('title', 'Comment');
  await expect(sender.page.getByTestId('more-actions')).toBeHidden();

  // Comment: the box of the case gets the focus.
  await buttons(sender.page).nth(1).click();
  await expect(sender.page.getByLabel('Write a comment')).toBeFocused();

  // Squeezed: the buttons keep their order, only line 1 shows; the toggle opens the rest and the last one still works.
  await sender.page.addStyleTag({ content: '.winwrap { max-width: 270px !important; }' });
  const more = sender.page.getByTestId('more-actions');
  const toolbar = sender.page.getByTestId('block-actions').getByRole('toolbar');
  await expect(more).toBeVisible();
  await expect(toolbar.getByRole('button', { name: 'Unpublish' })).toBeHidden();
  await expect(toolbar.getByRole('button', { name: 'Comment' })).toBeVisible();
  await more.click();
  await expect(more).toHaveAttribute('aria-expanded', 'true');
  await expect(toolbar.getByRole('button', { name: 'Unpublish' })).toBeVisible();
  await expect(sender.page).toHaveURL(new RegExp(`/cases/${caseId}$`));
  await toolbar.getByRole('button', { name: 'Unpublish' }).click();
  await sender.page.getByTestId('confirm-ok').click();
  await expect(sender.page.getByTestId('case-header')).toContainText('Unpublished');
});

test('person card: a click on a name opens it, Esc closes it and the focus returns', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'cardsender');
  const reader = await newMember(browser, admin, 'cardreader');
  const caseId = await ownPublishedCase(sender.page, groupId, `Synthetic card case ${Date.now()}`);

  await reader.page.goto(`/cases/${caseId}`);
  const name = reader.page.getByTestId('case-admin').getByTestId('person-name');
  await expect(name).toHaveText(sender.userName);
  await name.click();
  const card = reader.page.getByTestId('person-card');
  await expect(card).toBeVisible();
  await expect(card.getByTestId('person-card-name')).toHaveText('Anna Keller');
  await expect(card.locator('[data-field="institution"]')).toHaveCount(0);
  await expect(card).not.toContainText(sender.userName);
  await expect(card).not.toContainText('@');

  // The focus stays inside the card, and Esc closes it without going up a level.
  for (let i = 0; i < 4; i++) {
    await reader.page.keyboard.press('Tab');
    expect(await reader.page.evaluate(() => document.activeElement?.closest('dialog') !== null)).toBe(true);
  }

  await reader.page.keyboard.press('Escape');
  await expect(card).toBeHidden();
  await expect(reader.page).toHaveURL(new RegExp(`/cases/${caseId}$`));
  await expect(name).toBeFocused();

  // A comment author opens the same card.
  await reader.page.getByTestId('discussion').getByLabel('Write a comment').fill('Synthetic remark');
  await reader.page.getByTestId('discussion').getByRole('button', { name: 'Send' }).click();
  await reader.page.getByTestId('discussion').getByTestId('comment').getByTestId('person-name').click();
  await expect(card.getByTestId('person-card-name')).toHaveText('Anna Keller');
  await card.getByRole('button', { name: 'Close' }).click();
  await expect(card).toBeHidden();
});

test('person card: a card the server refuses says so, without a reason', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'nocardsender');
  const caseId = await ownPublishedCase(sender.page, groupId, `Synthetic no-card case ${Date.now()}`);
  await admin.route('**/api/users/*/card*', (route) =>
    route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ status: 404, code: 'Person.NotFound' }) }));

  await admin.goto(`/cases/${caseId}`);
  await admin.getByTestId('case-admin').getByTestId('person-name').click();
  await expect(admin.getByTestId('person-card-unavailable')).toHaveText('This person\'s card is not available.');
  await admin.keyboard.press('Escape');
  await expect(admin.getByTestId('person-card')).toBeHidden();
});

test('group page: the same block with the group\'s facts, New case for members, moderators open the card', async ({ browser }) => {
  const admin = await adminPage(browser);
  const groupId = await newGroup(admin, `P3 group page ${Date.now().toString(36)}`);
  const moderator = await newMember(browser, admin, 'groupmod');
  await saveGroupRows(admin, groupId, [{ userId: moderator.userId, role: 'Moderator' }]);
  await ownPublishedCase(moderator.page, groupId, `P3 group page case ${Date.now()}`);
  const read = moderator.page.waitForResponse((r) => r.url().endsWith(`/api/groups/${groupId}`) && r.request().method() === 'GET');
  await moderator.page.goto(`/groups/${groupId}`);
  // The page's own answer: other specs register members into the community meanwhile (an Inherit group counts them), and the page does not refresh.
  const details = (await (await read).json()) as { name: string; communityName: string; memberCount: number };
  const block = moderator.page.getByTestId('group-header');
  await expect(block.getByRole('heading', { level: 1, name: details.name })).toBeVisible();
  await expect(block.getByTestId('group-meta')).toHaveCount(0);
  await block.getByRole('button', { name: /^Group info/ }).click();
  const facts = block.getByTestId('group-meta');
  await expect(facts).toContainText(details.communityName);
  await expect(block.getByTestId('member-count')).toHaveText(String(details.memberCount));
  await expect(buttons(moderator.page).evaluateAll((all) => all.map((b) => b.getAttribute('aria-label')))).resolves.toEqual(['Home', 'New case', 'Group info: community, moderators, members, blind opinions, description', 'Settings', 'Members']);
  // ‹ › walk the groups in the sidebar's order, ↑ goes home.
  await expect(block.getByTestId('browse-previous')).toBeVisible();
  await expect(block.getByTestId('browse-next')).toBeVisible();
  await expect(block.getByTestId('browse-up')).toHaveAttribute('href', '/');
  await expect(moderator.page.getByTestId('case-list')).toBeVisible();

  await facts.getByTestId('person-name').filter({ hasText: moderator.userName }).click();
  await expect(moderator.page.getByTestId('person-card-name')).toBeVisible();
  await moderator.page.keyboard.press('Escape');

  await buttons(moderator.page).nth(1).click();
  await expect(moderator.page).toHaveURL(new RegExp(`/groups/${groupId}/new$`));
});

test('blind opinions: ticked in the wizard, changed in Edit by the sender, switching it off shows the opinions', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, 'blindsender');
  const reader = await newMember(browser, admin, 'blindreader');
  const title = `Synthetic blind case ${Date.now()}`;

  await sender.page.goto(`/groups/${groupId}/new`);
  await sender.page.getByLabel('Title', { exact: true }).fill(title);
  const option = sender.page.getByTestId('wizard-blind');
  await expect(option).not.toBeChecked();
  await option.check();
  await wizardToImages(sender.page);
  await expect(sender.page.getByTestId('wizard-images')).toBeVisible();
  await sender.page.getByRole('button', { name: 'Publish' }).click();
  await expect(sender.page).toHaveURL(/\/cases\/[0-9a-f-]+$/);
  const caseId = /\/cases\/([0-9a-f-]+)$/.exec(sender.page.url())?.[1] as string;
  await expect(sender.page.getByTestId('opinions-hint')).toBeVisible();

  // A reader posts an opinion and locks it; the sender, without an opinion of their own, does not see it.
  await reader.page.goto(`/cases/${caseId}`);
  await reader.page.getByTestId('discussion').getByLabel('Your opinion').fill('Synthetic blind opinion');
  await reader.page.getByTestId('discussion').getByRole('button', { name: 'Send' }).click();
  await reader.page.getByTestId('lock-opinion').click();
  await expect(reader.page.getByTestId('opinion-unlocked')).toHaveCount(0);
  await sender.page.reload();
  await expect(sender.page.getByTestId('opinions-hint')).toBeVisible();
  await expect(sender.page.getByTestId('discussion').getByTestId('comment')).toHaveCount(0);
  await expect(reader.page.getByTestId('block-actions').getByRole('button', { name: 'Edit' })).toHaveCount(0);

  // Edit offers the option to the sender; switching it off shows the locked opinion at once.
  await sender.page.getByTestId('block-actions').getByRole('button', { name: 'Edit' }).click();
  const edit = sender.page.getByTestId('edit-blind');
  await expect(edit).toBeChecked();
  await edit.uncheck();
  await sender.page.getByRole('button', { name: 'Save' }).click();
  await expect(sender.page.getByTestId('opinions-hint')).toHaveCount(0);
  await expect(sender.page.getByTestId('discussion').getByTestId('comment').filter({ hasText: 'Synthetic blind opinion' })).toBeVisible();
});

test('group setting: moderators switch blind opinions in the settings dialog, new cases follow it, Never waits for blind cases', async ({ browser }) => {
  const admin = await adminPage(browser);
  const moderator = await newMember(browser, admin, 'blindmod');
  const member = await newMember(browser, admin, 'blindmem');
  const name = `E2E blind group ${Date.now().toString(36)}`;
  const groupId = await admin.evaluate(async ({ name }) => {
    const registration = (await (await fetch('/api/registration')).json()) as { id: string };
    const response = await fetch(`/api/communities/${registration.id}/groups`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name, membershipMode: 'Own' }),
    });
    return ((await response.json()) as { id: string }).id;
  }, { name });
  await saveGroupRows(admin, groupId, [{ userId: moderator.userId, role: 'Moderator' }, { userId: member.userId, role: 'Member' }]);
  const blindMode = (page: import('@playwright/test').Page) => page.getByTestId('blind-mode');
  const setMode = async (mode: string) => {
    await moderator.page.getByRole('button', { name: 'Settings', exact: true }).click();
    const dialog = moderator.page.locator('dialog.mdialog');
    await dialog.locator(`[data-value="${mode}"]`).click();
    await dialog.getByTestId('settings-save').click();
    return dialog;
  };

  // A member sees neither the settings nor the buttons for them.
  await member.page.goto(`/groups/${groupId}`);
  await expect(member.page.getByTestId('group-header')).toBeVisible();
  await expect(member.page.getByRole('button', { name: 'Settings', exact: true })).toHaveCount(0);
  await expect(member.page.getByRole('button', { name: 'Members', exact: true })).toHaveCount(0);

  // The moderator sets Default; the wizard then offers the switch ticked.
  await moderator.page.goto(`/groups/${groupId}`);
  await moderator.page.getByRole('button', { name: /^Group info/ }).click();
  await expect(blindMode(moderator.page)).toHaveText('optional');
  const first = await setMode('Default');
  await expect(first.getByTestId('settings-saved')).toBeVisible();
  await first.getByRole('button', { name: 'Close' }).click();
  await expect(blindMode(moderator.page)).toHaveText('default on');
  await moderator.page.getByTestId('block-actions').getByRole('button', { name: 'New case' }).click();
  await expect(moderator.page.getByTestId('wizard-blind')).toBeChecked();
  await moderator.page.getByLabel('Title', { exact: true }).fill(`Synthetic blind default case ${Date.now()}`);
  await wizardToImages(moderator.page);
  await moderator.page.getByRole('button', { name: 'Publish' }).click();
  await expect(moderator.page.getByTestId('opinions-hint')).toBeVisible();

  // Never is refused with the count, in place, while that case has blind opinions on.
  await moderator.page.goto(`/groups/${groupId}`);
  await moderator.page.getByRole('button', { name: /^Group info/ }).click();
  const refused = await setMode('Never');
  await expect(refused.getByTestId('setting-message')).toHaveText('Not possible: 1 cases in this group still have blind opinions on.');
  await refused.getByRole('button', { name: 'Close' }).click();
  await expect(blindMode(moderator.page)).toHaveText('default on');

  // Optional shows the switch unticked in the wizard.
  const last = await setMode('Optional');
  await expect(last.getByTestId('settings-saved')).toBeVisible();
  await last.getByRole('button', { name: 'Close' }).click();
  await expect(blindMode(moderator.page)).toHaveText('optional');
  await moderator.page.goto(`/groups/${groupId}/new`);
  await expect(moderator.page.getByTestId('wizard-blind')).not.toBeChecked();
});

// Order-dependent: assumes the sample case's first comment is an old seeded one, which other specs' fresh comments break.
// Skipped while the UI is a prototype (the maintainer, 2026-11-01); rewrite with its own case when the design is settled.
test.skip('comment: Edit of a moderator or admin is in the ⋮ menu on the comment, own comments get a plain link', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { normalCaseId } = await sampleCases(admin);
  const author = await newMember(browser, admin, 'cmtauthor');
  const text = `Synthetic remark ${Date.now()}`;
  await author.page.goto(`/cases/${normalCaseId}`);
  await author.page.getByTestId('discussion').getByLabel('Write a comment').fill(text);
  await author.page.getByTestId('discussion').getByRole('button', { name: 'Send' }).click();
  const own = author.page.getByTestId('discussion').getByTestId('comment').filter({ hasText: text });
  await expect(own.getByTestId('edit-comment')).toBeVisible();
  await expect(own.getByTestId('comment-more')).toHaveCount(0);

  // The seeded comments are older than the grace time: the admin's Edit is in the menu, which opens and closes with Esc.
  await admin.goto(`/cases/${normalCaseId}`);
  const old = admin.getByTestId('discussion').getByTestId('comment').first();
  await old.hover();
  await expect(old.getByTestId('edit-comment')).toHaveCount(0);
  await old.getByTestId('comment-more').click();
  await expect(old.getByRole('menuitem', { name: 'Edit' })).toBeVisible();
  await admin.keyboard.press('Escape');
  await expect(old.getByRole('menuitem')).toHaveCount(0);
  await old.getByTestId('comment-more').click();
  await old.getByRole('menuitem', { name: 'Edit' }).click();
  await expect(old.getByRole('textbox')).toBeVisible();
  await old.getByRole('button', { name: 'Cancel' }).click();
  await expect(old.getByRole('textbox')).toHaveCount(0);
});
