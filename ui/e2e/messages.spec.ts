import { expect, test } from '@playwright/test';
import { registerThroughUi, seededAdmin, signInThroughUi, syntheticUser } from './helpers';

test.use({ locale: 'en-GB' });

test('sign in: a wrong password gives the one uniform message, announced and focused', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');

  await signInThroughUi(page, admin.email, 'Not-the-password-1');

  const notice = page.getByTestId('notice');
  await expect(notice).toHaveText('Email, user name or password is wrong.');
  await expect(notice).toBeFocused();
  await expect(page.locator('[aria-live="assertive"]').filter({ has: notice })).toHaveCount(1);
});

test('sign in: before confirming, "confirm first" with a resend that leads to check-mail', async ({ page }) => {
  const user = syntheticUser('nc');
  await page.goto('/account/register');
  await registerThroughUi(page, user);

  await page.goto('/login');
  await signInThroughUi(page, user.email, user.password);

  await expect(page.getByTestId('notice')).toContainText('Please confirm your email address first');
  await page.getByRole('button', { name: 'Send the confirmation email again' }).click();
  await expect(page).toHaveURL(/\/account\/check-mail$/);
  await expect(page.getByText(user.email)).toBeVisible();
});

test('register: a taken user name is said at the field, in our words, never the server text', async ({ page }) => {
  const user = { ...syntheticUser('ut'), userName: 'dev-admin' };
  await page.goto('/account/register');

  await page.getByLabel('First name').fill(user.firstName);
  await page.getByLabel('Family name').fill(user.familyName);
  await page.getByLabel('Email').fill(user.email);
  await page.getByLabel('User name').fill(user.userName);
  await page.getByLabel('Password', { exact: true }).fill(user.password);
  await page.getByLabel('Confirm password').fill(user.password);
  await page.getByLabel('I accept the terms of use and the community rules').check();
  await page.getByRole('button', { name: 'Create account' }).click();

  const field = page.getByLabel('User name');
  await expect(field).toBeFocused();
  await expect(field).toHaveAttribute('aria-invalid', 'true');
  await expect(page.locator('#rg-user-name-error')).toHaveText('This user name is taken. Please choose another one.');
  await expect(page.getByText('This user name is already taken.')).toHaveCount(0);
});

test('register: an invalid email from the server is shown at the email field', async ({ page }) => {
  const user = { ...syntheticUser('ie'), email: 'anna.keller.example.com' };
  await page.goto('/account/register');

  await page.getByLabel('First name').fill(user.firstName);
  await page.getByLabel('Family name').fill(user.familyName);
  await page.getByLabel('Email').fill(user.email);
  await page.getByLabel('User name').fill(user.userName);
  await page.getByLabel('Password', { exact: true }).fill(user.password);
  await page.getByLabel('Confirm password').fill(user.password);
  await page.getByLabel('I accept the terms of use and the community rules').check();
  await page.getByRole('button', { name: 'Create account' }).click();

  await expect(page.getByLabel('Email')).toBeFocused();
  await expect(page.locator('#rg-email-error')).toHaveText('Please enter a valid email address.');
});

test('register: empty form, focus moves to the first error and every field says why', async ({ page }) => {
  await page.goto('/account/register');

  await page.getByRole('button', { name: 'Create account' }).click();

  await expect(page.getByLabel('First name')).toBeFocused();
  for (const id of ['rg-first-name', 'rg-family-name', 'rg-email', 'rg-user-name', 'rg-password', 'rg-terms']) {
    await expect(page.locator(`#${id}`)).toHaveAttribute('aria-invalid', 'true');
  }
});

test('register: the live password rules tick as the password is typed', async ({ page }) => {
  await page.goto('/account/register');
  const password = page.getByLabel('Password', { exact: true });

  await password.fill('pathology');
  await expect(page.locator('.rules li.ok')).toHaveCount(1);
  await password.fill('Pathology-1');
  await expect(page.locator('.rules li.ok')).toHaveCount(5);

  await page.getByRole('button', { name: 'Show' }).click();
  await expect(password).toHaveAttribute('type', 'text');
  await page.getByRole('button', { name: 'Hide' }).click();
  await expect(password).toHaveAttribute('type', 'password');
});

test('register: sends the terms versions the registration page gave', async ({ page }) => {
  const registration = await (await page.request.get('/api/registration')).json();
  let sent: Record<string, unknown> | undefined;
  page.on('request', (r) => {
    if (r.url().endsWith('/api/account/register')) sent = r.postDataJSON();
  });
  const user = syntheticUser('tv');
  await page.goto('/account/register');

  await registerThroughUi(page, user);

  expect(sent).toMatchObject({
    generalTermsVersion: registration.generalTerms.version,
    communityTermsVersion: registration.communityTerms.version,
  });
  expect(sent).not.toHaveProperty('community');
});

test('confirm: an expired or used link says so', async ({ page }) => {
  await page.goto('/account/confirm-email#userId=01a19164-7391-77ca-bb94-be89f47efc70&token=not-a-real-token');

  await expect(page.getByRole('heading', { name: 'This link has expired or was used already' })).toBeVisible();
  expect(new URL(page.url()).hash).toBe('');
});

test('confirm: the outcome survives a reload and going back, and the history entry holds no token', async ({ page }) => {
  const expired = page.getByRole('heading', { name: 'This link has expired or was used already' });
  await page.goto('/account/confirm-email#userId=01a19164-7391-77ca-bb94-be89f47efc70&token=not-a-real-token');
  await expect(expired).toBeVisible();

  await page.reload();
  await expect(expired).toBeVisible();
  expect(JSON.stringify(await page.evaluate(() => window.history.state))).not.toContain('token');

  await page.getByRole('link', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/login$/);
  await page.goBack();
  await expect(expired).toBeVisible();
});

test('confirm: a failure (5xx) offers a way on to sign in', async ({ page }) => {
  await page.route('**/api/account/confirm-email', (route) => route.fulfill({ status: 503 }));
  await page.goto('/account/confirm-email#userId=01a19164-7391-77ca-bb94-be89f47efc70&token=not-a-real-token');

  await expect(page.getByRole('heading', { name: 'Your address could not be confirmed' })).toBeVisible();
  await page.getByRole('link', { name: 'Sign in' }).click();
  await expect(page).toHaveURL(/\/login$/);
});

test('confirm: without the fragment the link is incomplete', async ({ page }) => {
  await page.goto('/account/confirm-email');

  await expect(page.getByRole('heading', { name: 'This link is incomplete' })).toBeVisible();
});

test('a server that cannot be reached gives the network message, not a raw error', async ({ page }) => {
  await page.goto('/login');
  await page.route('**/api/account/login', (route) => route.abort('connectionrefused'));

  await signInThroughUi(page, 'anna@example.com', 'Pathology-1');

  await expect(page.getByTestId('notice')).toHaveText('iPath cannot be reached right now. Check your connection and try again.');
});

test('confirm: a second link opened in the same tab (a hash change only) is also read and removed', async ({ page }) => {
  await page.goto('/account/confirm-email');
  await expect(page.getByRole('heading', { name: 'This link is incomplete' })).toBeVisible();

  await page.goto('/account/confirm-email#userId=01a19164-7391-77ca-bb94-be89f47efc70&token=not-a-real-token');

  await expect(page.getByRole('heading', { name: 'This link has expired or was used already' })).toBeVisible();
  expect(new URL(page.url()).hash).toBe('');
});

const refusals = [
  { status: 429, code: null, text: 'Too many attempts. Please wait a minute and try again.' },
  { status: 403, code: 'Account.Disabled', text: 'This account is paused. Reactivating it by email is coming soon to the new iPath.' },
  { status: 403, code: 'Account.Banned', text: 'This account is blocked. Please contact the administrator.' },
  { status: 403, code: 'Account.LockedByAdmin', text: 'An administrator has locked this account for now.' },
  { status: 403, code: 'Account.PasswordChangeRequired', text: 'Your password from the old iPath has to be renewed. Please sign in again.' },
  { status: 500, code: null, text: 'Something went wrong. Please try again in a moment.' },
  { status: 409, code: 'Something.Unknown', text: 'Something went wrong. Please try again in a moment.' },
];

for (const refusal of refusals) {
  test(`sign in: ${refusal.status} ${refusal.code ?? '(no code)'} shows our message, never the server text`, async ({ page }) => {
    await page.route('**/api/account/login', (route) =>
      route.fulfill({
        status: refusal.status,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: 'Refused', status: refusal.status, detail: 'RAW SERVER DETAIL', ...(refusal.code ? { code: refusal.code } : {}) }),
      }),
    );
    await page.goto('/login');

    await signInThroughUi(page, 'anna@example.com', 'Pathology-1');

    await expect(page.getByTestId('notice')).toHaveText(refusal.text);
    await expect(page.getByText('RAW SERVER DETAIL')).toHaveCount(0);
    await expect(page.getByText('Refused')).toHaveCount(0);
  });
}

test('register: registration closed on submit, the closed view is shown and its heading gets the focus', async ({ page }) => {
  const user = syntheticUser('rc');
  await page.goto('/account/register');
  await page.getByLabel('First name').fill(user.firstName);
  await page.getByLabel('Family name').fill(user.familyName);
  await page.getByLabel('Email').fill(user.email);
  await page.getByLabel('User name').fill(user.userName);
  await page.getByLabel('Password', { exact: true }).fill(user.password);
  await page.getByLabel('Confirm password').fill(user.password);
  await page.getByLabel('I accept the terms of use and the community rules').check();
  await page.route('**/api/account/register', (route) =>
    route.fulfill({
      status: 409,
      contentType: 'application/problem+json',
      body: JSON.stringify({ title: 'Closed', status: 409, code: 'Community.RegistrationClosed' }),
    }),
  );
  await page.route('**/api/registration', (route) =>
    route.fulfill({
      json: { open: false, id: null, slug: null, name: null, generalTerms: null, communityTerms: null },
    }),
  );

  await page.getByRole('button', { name: 'Create account' }).click();

  await expect(page.getByRole('heading', { level: 1, name: 'Registration is closed' })).toBeFocused();
});
