import { expect, test } from '@playwright/test';
import { signInThroughUi, syntheticUser, createConfirmedUser } from './helpers';
import { adminPage, banThroughApi, newMember, ownPublishedCase, postOpinion, sampleCases } from './d1Helpers';

// D1 in the browser: blind opinions (lock, the hint, the moderator's reveal), editing a comment within the grace time,
// publish / unpublish from the case page, and the sign-in messages for a banned account and a blocked address.
test.use({ locale: 'en-GB' });
test.setTimeout(3 * 60_000);

test('blind opinions: an opinion shows to the others once both are locked; a moderator reveals on demand', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { blindCaseId } = await sampleCases(admin);
  const a = await newMember(browser, admin, 'opina');
  const b = await newMember(browser, admin, 'opinb');
  const textA = `Opinion A ${Date.now()}`;
  const textB = `Opinion B ${Date.now()}`;

  await postOpinion(a.page, blindCaseId, textA);
  const mine = a.page.getByTestId('discussion').getByTestId('comment').filter({ hasText: textA });
  await expect(mine.getByTestId('opinion-unlocked')).toHaveText('Only you see this until it is locked');
  await expect(mine.getByTestId('lock-opinion')).toBeVisible();
  await expect(mine.getByTestId('editable-until')).toContainText('You can edit until');
  await expect(a.page.getByTestId('discussion').getByLabel('Your opinion')).toHaveCount(0);

  await postOpinion(b.page, blindCaseId, textB);
  const discussionB = b.page.getByTestId('discussion');
  await expect(discussionB.getByTestId('comment').filter({ hasText: textA })).toHaveCount(0);
  await discussionB.getByTestId('comment').filter({ hasText: textB }).getByTestId('lock-opinion').click();
  await expect(discussionB.getByTestId('comment').filter({ hasText: textB }).getByTestId('opinion-unlocked')).toHaveCount(0);
  await expect(discussionB.getByTestId('comment').filter({ hasText: textA })).toHaveCount(0);

  await mine.getByTestId('lock-opinion').click();
  await expect(a.page.getByTestId('discussion').getByTestId('comment').filter({ hasText: textB })).toBeVisible();
  await expect(a.page.getByTestId('discussion').getByLabel('Add a comment')).toBeVisible();
  await b.page.reload();
  await expect(b.page.getByTestId('discussion').getByTestId('comment').filter({ hasText: textA })).toBeVisible();

  await admin.goto(`/cases/${blindCaseId}`);
  const discussionAdmin = admin.getByTestId('discussion');
  await expect(discussionAdmin.getByTestId('opinions-hint')).toContainText(/opinions? (are|is) hidden until you give yours/);
  await expect(discussionAdmin.getByTestId('hidden-count')).toContainText('hidden');
  await expect(discussionAdmin.getByTestId('comment').filter({ hasText: textA })).toHaveCount(0);
  await discussionAdmin.getByTestId('reveal-opinions').click();
  await expect(discussionAdmin.getByTestId('opinions-revealed')).toBeVisible();
  await expect(discussionAdmin.getByTestId('comment').filter({ hasText: textA })).toBeVisible();
  await expect(discussionAdmin.getByTestId('comment').filter({ hasText: textB })).toBeVisible();
});

test('comment: the author edits within the grace time', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { normalCaseId } = await sampleCases(admin);
  const a = await newMember(browser, admin, 'editor');
  const text = `First version ${Date.now()}`;
  await a.page.goto(`/cases/${normalCaseId}`);
  const discussion = a.page.getByTestId('discussion');
  await discussion.getByLabel('Write a comment').fill(text);
  await discussion.getByRole('button', { name: 'Send' }).click();
  const mine = discussion.getByTestId('comment').filter({ hasText: text });
  await expect(mine.getByTestId('lock-opinion')).toHaveCount(0);

  await mine.getByTestId('edit-comment').click();
  const box = discussion.getByLabel('Edit', { exact: true });
  await expect(box).toHaveValue(text);
  await box.fill(`${text}, typo fixed`);
  await discussion.getByRole('button', { name: 'Save' }).click();

  await expect(discussion.getByTestId('comment').filter({ hasText: `${text}, typo fixed` })).toBeVisible();
  await admin.goto(`/cases/${normalCaseId}`);
  await expect(admin.getByTestId('discussion').getByTestId('comment').filter({ hasText: `${text}, typo fixed` }).getByTestId('edit-comment')).toHaveCount(0);
});

test('case page: the sender unpublishes and publishes again', async ({ browser }) => {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const a = await newMember(browser, admin, 'sender');
  const caseId = await ownPublishedCase(a.page, groupId, `Synthetic D1 case ${Date.now()}`);
  await a.page.goto(`/cases/${caseId}`);
  const actions = a.page.getByTestId('block-actions');

  await actions.getByRole('button', { name: 'Unpublish' }).click();
  await a.page.getByTestId('confirm-ok').click();
  await expect(a.page.getByTestId('case-header')).toContainText('Unpublished');
  await actions.getByRole('button', { name: 'Publish' }).click();

  await expect(actions.getByRole('button', { name: 'Unpublish' })).toBeVisible();
  await expect(a.page.getByTestId('case-header')).not.toContainText('Unpublished');
});

test('sign-in: a banned account is told so after the right password', async ({ browser, page }) => {
  const admin = await adminPage(browser);
  const user = await createConfirmedUser(page, 'banned');
  const userId = await admin.evaluate(async (userName) => {
    const found = (await (await fetch('/api/admin/users/search', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text: userName }),
    })).json()) as { items: { id: string; userName: string }[] };
    return found.items.find((u) => u.userName === userName)!.id;
  }, user.userName);
  await banThroughApi(admin, userId);

  await page.goto('/login');
  await signInThroughUi(page, user.email, 'Wrong-Password-9');
  await expect(page.getByTestId('notice')).toContainText('Email, user name or password is wrong.');
  await signInThroughUi(page, user.email, user.password);

  await expect(page.getByTestId('notice')).toContainText('This account is blocked. Please contact the administrator.');
});

// The block itself is tested on the server (the e2e run lifts the limit, all its sign-ins come from one address); here
// only that the page says it, from the server's answer as it is.
test('sign-in: a blocked network address is told to wait', async ({ page }) => {
  await page.route('**/api/account/login', (route) => route.fulfill({
    status: 429,
    contentType: 'application/problem+json',
    body: JSON.stringify({
      type: 'https://tools.ietf.org/html/rfc6585#section-4', title: 'Too Many Requests', status: 429,
      detail: 'Too many failed sign-ins from your network. Try again in a few minutes.', code: 'SignIn.AddressBlocked',
    }),
  }));
  const user = syntheticUser('blocked');
  await page.goto('/login');
  await signInThroughUi(page, user.email, user.password);

  await expect(page.getByTestId('notice')).toContainText('Too many failed sign-ins from your network. Please wait a few minutes and try again.');
});
