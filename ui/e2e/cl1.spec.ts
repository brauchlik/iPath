import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase } from './d1Helpers';

// CL1: the one CaseList component in the browser. Group > cases, My cases, New cases and New comments each render through it
// (case-list rows, search, the chips that list offers) and the Drafts chip shows only the viewer's own drafts. Everything is
// synthetic, made through the API from the pages; each test makes its own group.
test.use({ locale: 'en-GB' });
test.setTimeout(4 * 60_000);

async function newGroup(admin: Page, name: string): Promise<string> {
  return admin.evaluate(async (name) => {
    const registration = (await (await fetch('/api/registration')).json()) as { id: string };
    const response = await fetch(`/api/communities/${registration.id}/groups`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name, membershipMode: 'Inherit' }),
    });
    if (!response.ok) throw new Error(`group answered ${response.status}`);
    return ((await response.json()) as { id: string }).id;
  }, name);
}

async function draftCase(page: Page, groupId: string, title: string): Promise<string> {
  return page.evaluate(async ({ groupId, title }) => {
    const response = await fetch(`/api/groups/${groupId}/cases`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ title }) });
    if (!response.ok) throw new Error(`draft answered ${response.status}`);
    return ((await response.json()) as { id: string }).id;
  }, { groupId, title });
}

async function comment(page: Page, caseId: string, text: string) {
  await page.evaluate(async ({ caseId, text }) => {
    const response = await fetch(`/api/cases/${caseId}/comments`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text }) });
    if (!response.ok) throw new Error(`comment answered ${response.status}`);
  }, { caseId, text });
}

const rows = (page: Page) => page.getByTestId('case-list').locator('.crow');
const chips = (page: Page) => page.locator('.filters .chip[data-testid^="chip-"]');

test('four lists, one component: rows, search, the chips each list offers, and Drafts shows only the own drafts of the viewer', async ({ browser }) => {
  const admin = await adminPage(browser);
  const tag = `${Date.now()}`;
  const group = await newGroup(admin, `CL1 ${tag}`);
  const sender = await newMember(browser, admin, 'cl1sender');
  const reader = await newMember(browser, admin, 'cl1reader');
  const femur = await ownPublishedCase(sender.page, group, `CL1 femur ${tag}`);
  await ownPublishedCase(sender.page, group, `CL1 rib ${tag}`);
  await ownPublishedCase(reader.page, group, `CL1 reader case ${tag}`);
  const senderDraft = await draftCase(sender.page, group, `CL1 sender draft ${tag}`);
  await comment(reader.page, femur, 'A synthetic remark');

  // Group > cases: published cases only; Mine, Unread and Drafts chips; Drafts is off by default.
  await sender.page.goto(`/groups/${group}`);
  await expect(rows(sender.page)).toHaveCount(3);
  await expect(chips(sender.page)).toHaveCount(3);
  await expect(sender.page.getByTestId('chip-drafts')).toHaveAttribute('aria-pressed', 'false');
  await expect(sender.page.getByTestId('case-list')).not.toContainText('sender draft');
  await sender.page.getByTestId('case-search').fill(`femur ${tag}`);
  await expect(rows(sender.page)).toHaveCount(1);
  await sender.page.getByTestId('case-search').fill('');
  await expect(rows(sender.page)).toHaveCount(3);

  // Drafts: the own draft of the sender, opening in the wizard; the other chips are off while it is on.
  await sender.page.getByTestId('chip-drafts').click();
  await expect(sender.page).toHaveURL(/drafts=1/);
  await expect(rows(sender.page)).toHaveCount(1);
  await expect(rows(sender.page).first()).toContainText('sender draft');
  await expect(rows(sender.page).first().getByTestId('icon-draft')).toBeVisible();
  await expect(rows(sender.page).first().getByRole('link', { name: `CL1 sender draft ${tag}` })).toHaveAttribute('href', `/cases/${senderDraft}/wizard`);
  await expect(sender.page.getByTestId('chip-mine')).toBeDisabled();
  await expect(sender.page.getByTestId('chip-unread')).toBeDisabled();
  await sender.page.getByTestId('chip-drafts').click();
  await expect(rows(sender.page)).toHaveCount(3);

  // Another member and the admin never see the draft of the sender, with the chip on.
  for (const viewer of [reader.page, admin]) {
    await viewer.goto(`/groups/${group}?drafts=1`);
    await expect(viewer.getByTestId('chip-drafts')).toHaveAttribute('aria-pressed', 'true');
    await expect(viewer.getByTestId('case-empty')).toBeVisible();
    await expect(viewer.getByText(`sender draft ${tag}`)).toHaveCount(0);
  }

  // My cases: the same component over all groups, no "my cases" chip; Unread and Drafts.
  await sender.page.getByTestId('nav-my-cases').click();
  await expect(sender.page.getByRole('heading', { level: 1, name: 'My cases' })).toBeVisible();
  await expect(sender.page.getByTestId('case-list')).toBeVisible();
  await expect(sender.page.getByTestId('chip-mine')).toHaveCount(0);
  await expect(chips(sender.page)).toHaveCount(2);
  await expect(rows(sender.page).filter({ hasText: `CL1 femur ${tag}` })).toHaveCount(1);
  await expect(rows(sender.page).filter({ hasText: 'reader case' })).toHaveCount(0);
  await sender.page.getByTestId('case-search').fill(`rib ${tag}`);
  await expect(rows(sender.page)).toHaveCount(1);
  await sender.page.getByTestId('case-search').fill('');
  await expect(sender.page).not.toHaveURL(/[?&]q=/);
  await sender.page.getByTestId('chip-drafts').click();
  await expect(rows(sender.page).filter({ hasText: `sender draft ${tag}` })).toHaveCount(1);
  await expect(rows(sender.page).filter({ hasText: 'femur' })).toHaveCount(0);

  // New cases: the reader never opened the cases of the sender; only the Drafts chip, and it lists the own drafts (none).
  await reader.page.getByTestId('nav-new-cases').click();
  await expect(reader.page.getByRole('heading', { level: 1, name: 'New cases' })).toBeVisible();
  // Every other spec of the run adds cases the reader has not opened, and the list is paged: search for this test's own first.
  await reader.page.getByTestId('case-search').fill(tag);
  await expect(rows(reader.page).filter({ hasText: `CL1 femur ${tag}` })).toHaveCount(1);
  await expect(rows(reader.page).filter({ hasText: 'reader case' })).toHaveCount(0);
  await expect(chips(reader.page)).toHaveCount(1);
  await expect(reader.page.getByTestId('chip-drafts')).toBeVisible();
  await reader.page.getByTestId('chip-drafts').click();
  await expect(reader.page.getByTestId('case-empty')).toBeVisible();
  await expect(reader.page.getByText(`sender draft ${tag}`)).toHaveCount(0);

  // New comments: the case of the sender with the remark of the reader (the seeded cases of the community may be there too);
  // Mine and Drafts.
  await sender.page.getByTestId('nav-new-comments').click();
  await expect(sender.page.getByRole('heading', { level: 1, name: 'New comments' })).toBeVisible();
  const femurRow = rows(sender.page).filter({ hasText: `CL1 femur ${tag}` });
  await expect(femurRow).toHaveCount(1);
  await expect(femurRow.getByTestId('icon-comments')).toBeVisible();
  await expect(rows(sender.page).filter({ hasText: `CL1 rib ${tag}` })).toHaveCount(0);
  await expect(chips(sender.page)).toHaveCount(2);
  await sender.page.getByTestId('chip-mine').click();
  await expect(sender.page).toHaveURL(/mine=1/);
  await expect(femurRow).toHaveCount(1);
  await sender.page.getByTestId('chip-drafts').click();
  await expect(sender.page.getByTestId('chip-mine')).toBeDisabled();
  await expect(rows(sender.page).filter({ hasText: 'sender draft' })).toHaveCount(1);
});
