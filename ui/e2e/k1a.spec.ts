import { expect, type Page, test } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { findCaseIdWithImages } from './p1dCase';

// K1a in the browser: the comment type select offers only what the viewer may write and what the group has switched on; a type
// label on the comment; delete with a confirmation leaves a tombstone; the image view says "Note". Fresh synthetic members and cases,
// every id from an API answer; the group's switches are put back at the end.
test.use({ locale: 'en-GB' });
test.setTimeout(3 * 60_000);

async function setActive(admin: Page, groupId: string, type: string, active: boolean | null) {
  const status = await admin.evaluate(async ({ groupId, type, active }) => (await fetch(`/api/groups/${groupId}/comment-types/${type}`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ active }),
  })).status, { groupId, type, active });
  expect(status).toBe(200);
}

const options = (page: Page) => page.getByTestId('discussion').getByTestId('comment-type').locator('option').allTextContents();

test('the select offers what the viewer may write and the group allows; label, tombstone, Note', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { normalCaseId, groupId } = await sampleCases(admin);
  const member = await newMember(browser, admin, 'k1a');
  const sender = await newMember(browser, admin, 'k1as');
  const ownCase = await ownPublishedCase(sender.page, groupId, `K1a case ${Date.now()}`);
  await setActive(admin, groupId, 'FinalAssessment', true);
  await setActive(admin, groupId, 'FollowUp', true);
  try {
    await member.page.goto(`/cases/${normalCaseId}`);
    await expect(member.page.getByTestId('discussion').getByLabel('Write a comment')).toBeVisible();
    await expect(member.page.getByTestId('discussion').getByTestId('comment-type')).toHaveCount(0);

    await sender.page.goto(`/cases/${ownCase}`);
    await expect(sender.page.getByTestId('discussion').getByTestId('comment-type')).toBeVisible();
    expect(await options(sender.page)).toEqual(['Comment', 'Follow-up']);

    await admin.goto(`/cases/${normalCaseId}`);
    await expect(admin.getByTestId('discussion').getByTestId('comment-type')).toBeVisible();
    expect(await options(admin)).toEqual(['Comment', 'Final assessment', 'Follow-up']);
    const text = `Final assessment ${Date.now()}`;
    await admin.getByTestId('discussion').getByTestId('comment-type').selectOption('FinalAssessment');
    await admin.getByTestId('discussion').getByLabel('Write a comment').fill(text);
    await admin.getByTestId('discussion').getByRole('button', { name: 'Send' }).click();
    const posted = admin.getByTestId('discussion').getByTestId('comment').filter({ hasText: text });
    await expect(posted.getByTestId('comment-type-label')).toHaveText('Final assessment');

    await setActive(admin, groupId, 'FinalAssessment', false);
    await admin.reload();
    await expect(admin.getByTestId('discussion').getByTestId('comment').filter({ hasText: text }).getByTestId('comment-type-label')).toHaveText('Final assessment');
    expect(await options(admin)).toEqual(['Comment', 'Follow-up']);

    const mine = admin.getByTestId('discussion').getByTestId('comment').filter({ hasText: text });
    await mine.getByTestId('delete-comment').click();
    await expect(mine.getByTestId('delete-confirm')).toContainText('Its text is deleted for good');
    await mine.getByTestId('delete-confirmed').click();
    await expect(admin.getByTestId('discussion').getByTestId('comment-removed').last()).toContainText('Comment removed by its author');
    await expect(admin.getByText(text)).toHaveCount(0);
    await member.page.reload();
    await expect(member.page.getByText(text)).toHaveCount(0);
    await expect(member.page.getByTestId('discussion').getByTestId('comment-removed').last()).toContainText('Comment removed by its author');
  } finally {
    await setActive(admin, groupId, 'FinalAssessment', null);
    await setActive(admin, groupId, 'FollowUp', null);
  }
});

test('the image view says Note and offers no type', async ({ browser }) => {
  const admin = await adminPage(browser);
  const caseId = await findCaseIdWithImages(admin);
  await admin.goto(`/cases/${caseId}`);
  await admin.getByTestId('gallery').locator('[data-image]').first().click();
  await expect(admin).toHaveURL(/\/images\//);
  await admin.keyboard.press('c');
  const panel = admin.getByTestId('image-comments');
  await expect(panel.getByLabel('Add a note on this image')).toBeVisible();
  await expect(panel.getByTestId('comment-type')).toHaveCount(0);
  await expect(panel.getByPlaceholder(/^Note on this image/)).toBeVisible();
});
