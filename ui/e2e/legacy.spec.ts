import { expect, test, type Page } from '@playwright/test';
import { legacyUser, signInThroughUi } from './helpers';
import { e2e } from './ports.mjs';

// A7: an imported legacy user's first day, against the real API and the seeded legacy accounts (seed-dev
// --legacy-users). Each browser takes its own accounts, because a finished flow takes the account over.
test.use({ locale: 'en-GB' });

const newPassword = 'Pathology-Slide-7';

function accountFor(slot: 'flow' | 'used' | 'reload') {
  const base = test.info().project.name.startsWith('firefox') ? 3 : 0;
  return legacyUser(base + { flow: 1, used: 2, reload: 3 }[slot]);
}

// Signs in with the old weak password and returns the proof the API answered with, as the test's only way to look for
// it in the address and the storage afterwards.
async function reachPasswordStep(page: Page, identifier: string, password: string): Promise<string> {
  await page.goto('/login');
  const answer = page.waitForResponse((r) => r.url().endsWith('/api/account/login') && r.request().method() === 'POST');
  await signInThroughUi(page, identifier, password);
  const response = await answer;
  expect(response.status()).toBe(403);
  const body = (await response.json()) as { code: string; proof: string };
  expect(body.code).toBe('Account.PasswordChangeRequired');
  await expect(page).toHaveURL(/\/account\/new-password$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome to the new iPath' })).toBeVisible();
  return body.proof;
}

async function expectProofNowhere(page: Page, proof: string) {
  expect(page.url()).not.toContain(proof);
  expect(page.url()).not.toContain(encodeURIComponent(proof));
  const kept = await page.evaluate(() => JSON.stringify({
    local: { ...window.localStorage },
    session: { ...window.sessionStorage },
    history: window.history.state,
  }));
  expect(kept).not.toContain(proof);
  expect(kept).not.toContain('proof');
}

test('legacy user: sign in by user name → new password → accept the terms → Home with the groups', async ({ page }) => {
  const legacy = accountFor('flow');

  const proof = await reachPasswordStep(page, legacy.userName, legacy.password);

  await expect(page.getByLabel('Account')).toHaveValue(legacy.userName);
  await expect(page.getByLabel('Account')).toHaveAttribute('readonly', '');
  await expect(page.getByText('This step is valid for a short time only.')).toBeVisible();
  await expectProofNowhere(page, proof);
  const rules = page.locator('.rules li');
  await expect(rules).toHaveText([/10\+ characters/, /upper case/, /lower case/, /a digit/, /a symbol/]);
  await page.getByLabel('New password').fill('short');
  await page.getByRole('button', { name: 'Save and continue' }).click();
  await expect(page.getByText('The password does not meet all the rules below.')).toBeVisible();
  await expect(page.getByLabel('New password')).toBeFocused();
  await page.getByLabel('New password').fill(newPassword);
  await page.getByLabel('Confirm password').fill(newPassword);
  await expect(page.locator('.rules li.ok')).toHaveCount(5);
  await page.getByRole('button', { name: 'Save and continue' }).click();

  const gate = page.getByTestId('terms-gate');
  await expect(gate.getByRole('heading', { level: 1, name: 'Terms of use' })).toBeFocused();
  await expect(gate.getByTestId('terms-text')).not.toBeEmpty();
  await expect(gate.getByRole('button', { name: 'Sign out' })).toBeVisible();
  await gate.getByRole('button', { name: 'I accept, continue' }).click();

  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  await page.getByTestId('nav-groups').click();
  await expect(page.getByTestId('my-groups-table').getByRole('link', { name: 'Sample consultations', exact: true })).toBeVisible();
  await page.goto('/');
  await expect(page.getByTestId('terms-gate')).toHaveCount(0);

  // The old password is gone; the new one signs in, by the email too.
  await page.getByRole('button', { name: 'Account menu' }).click();
  await page.locator('#account-menu').getByRole('button', { name: 'Sign out' }).click();
  // D1: wait for the sign-out to land; a navigation before it kept the session once (a race in the test).
  await expect(page.getByRole('button', { name: 'Account menu' })).toHaveCount(0);
  await page.goto('/login');
  await signInThroughUi(page, legacy.email, newPassword);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
});

test('legacy user: a proof used meanwhile leads back to sign-in with a clear message', async ({ page, request }) => {
  const legacy = accountFor('used');
  await reachPasswordStep(page, legacy.email, legacy.password);

  // Elsewhere (another browser, the same person) the old password is used again and the step finished there: the
  // proof this tab holds is spent, as an expired one would be.
  const elsewhere = await request.post('/api/account/login', {
    data: { identifier: legacy.email, password: legacy.password },
    headers: { Origin: e2e.uiUrl },
  });
  expect(elsewhere.status()).toBe(403);
  const other = (await elsewhere.json()) as { userId: string; proof: string };
  const finished = await request.post('/api/account/password/legacy', {
    data: { userId: other.userId, proof: other.proof, newPassword },
    headers: { Origin: e2e.uiUrl },
  });
  expect(finished.status()).toBe(204);

  await page.getByLabel('New password').fill('Another-Slide-8');
  await page.getByLabel('Confirm password').fill('Another-Slide-8');
  await page.getByRole('button', { name: 'Save and continue' }).click();

  await expect(page).toHaveURL(/\/login$/);
  const notice = page.getByTestId('notice');
  await expect(notice).toContainText('has expired or was used already');
  await expect(notice).toBeFocused();
});

test('legacy user: a reload on the password step goes back to sign-in, and the proof is nowhere', async ({ page }) => {
  const legacy = accountFor('reload');
  const proof = await reachPasswordStep(page, legacy.email, legacy.password);
  await expectProofNowhere(page, proof);

  await page.reload();

  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
  await expectProofNowhere(page, proof);
  await page.goto('/account/new-password');
  await expect(page).toHaveURL(/\/login$/);
});

test('sign in: the field takes an email or a user name, as text', async ({ page }) => {
  await page.goto('/login');

  const field = page.getByLabel('Email or user name');

  await expect(field).toHaveAttribute('type', 'text');
  await expect(field).toHaveAttribute('autocomplete', 'username');
  await expect(field).toHaveAttribute('inputmode', 'text');
});

test('register: the password rules listed are the server\'s', async ({ page }) => {
  await page.route('**/api/account/password-rules', (route) =>
    route.fulfill({ json: [{ rule: 'length', min: 14 }, { rule: 'digit', min: null }, { rule: 'uniqueChars', min: 6 }] }),
  );
  await page.goto('/account/register');

  const rules = page.locator('.rules li');

  await expect(rules).toHaveText([/14\+ characters/, /a digit/, /6 different characters/]);
  await page.getByLabel('Password', { exact: true }).fill('abcdef1');
  await expect(page.locator('.rules li.ok')).toHaveCount(2);
});
