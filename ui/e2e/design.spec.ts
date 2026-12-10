import { expect, test } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';

test.use({ locale: 'en-GB' });

test('sign in: "Keep me signed in" is unticked by default and the login sends rememberMe false', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');

  await expect(page.getByLabel('Keep me signed in on this device')).not.toBeChecked();
  const login = page.waitForRequest((r) => r.url().endsWith('/api/account/login') && r.method() === 'POST');
  await signInThroughUi(page, admin.email, admin.password);

  expect((await login).postDataJSON()).toMatchObject({ identifier: admin.email, rememberMe: false });
});

for (const width of [1280, 390]) {
  test(`register: the chip names the community from the registration page (${width} px)`, async ({ page }) => {
    const registration = (await (await page.request.get('/api/registration')).json()) as { name: string };
    await page.setViewportSize({ width, height: 900 });
    await page.goto('/account/register');

    const chip = page.getByTestId('community-chip').filter({ visible: true });
    await expect(chip).toHaveCount(1);
    await expect(chip).toContainText(registration.name);
    await expect(chip).toContainText('You are joining this community');
  });

  test(`landing: the headline is the only visible h1 (${width} px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto('/');

    await expect(page.locator('h1').filter({ visible: true })).toHaveCount(1);
    await expect(page.getByRole('heading', { level: 1, name: 'Discuss difficult cases' })).toBeVisible();
  });
}

test('phone landing: the headline gets the focus after signing out', async ({ page }) => {
  const admin = seededAdmin();
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();

  await page.getByRole('button', { name: 'Account menu' }).click();
  await page.locator('#account-menu').getByRole('button', { name: 'Sign out' }).click();

  await expect(page.getByRole('heading', { level: 1, name: 'Discuss difficult cases' })).toBeFocused();
});

test('phone landing: the sign-in button is above the fold at 390 × 800', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 800 });
  await page.goto('/');

  const box = await page.getByRole('button', { name: 'Sign in' }).boundingBox();
  expect(box).not.toBeNull();
  expect((box?.y ?? 0) + (box?.height ?? 0)).toBeLessThanOrEqual(800);
});

test('public header: the wordmark leads home; language, About and "Create account" in the tab, but not "Create account" on the register page', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto('/login');
  const header = page.locator('header.pubbar');

  await expect(header.getByRole('link', { name: 'Create account' })).toBeVisible();
  await expect(header.getByTestId('language')).toBeVisible();
  await expect(header.getByRole('link', { name: 'About' })).toBeVisible();

  await header.getByRole('link', { name: 'iPath' }).click();
  await expect(page).toHaveURL(/\/$/);

  await page.goto('/account/register');
  await expect(header.getByRole('link', { name: 'Create account' })).toHaveCount(0);
  await expect(header.getByTestId('language')).toBeVisible();
});

test('public header on the phone: the language and About right of the wordmark, no "Create account"', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('/');
  const header = page.locator('header.pubbar');

  await expect(header.getByTestId('language')).toBeVisible();
  await expect(header.getByRole('link', { name: 'About' })).toBeVisible();
  await expect(header.getByRole('link', { name: 'Create account' })).toBeHidden();
});

test('landing footer: the external link opens ipathnetwork.org in a new tab; Imprint, Privacy and Terms are hidden', async ({ page }) => {
  await page.goto('/');
  const footer = page.locator('footer.sitefoot');

  const org = footer.getByRole('link', { name: /ipathnetwork\.org/ });
  await expect(org).toHaveAttribute('href', 'https://www.ipathnetwork.org/');
  await expect(org).toHaveAttribute('target', '_blank');
  await expect(org).toHaveAttribute('rel', 'noopener');
  await expect(footer).toContainText('© iPath Telemedicine Network gGmbH');
  await expect(footer.getByRole('link', { name: /Imprint|Privacy|Terms/ })).toHaveCount(0);
});

test('home: the Communities column shows the role the user has there (the seeded admin: Admin)', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  const me = await page.evaluate(async () => (await (await fetch('/api/account/me')).json()) as { memberships: { name: string; role: string }[] });
  const adminOf = me.memberships.find((m) => m.role === 'Admin');
  expect(adminOf, 'the seeded admin is an admin of a community').toBeTruthy();

  const row = page.getByTestId('communities').locator('li', { hasText: adminOf!.name });
  await expect(row.locator('.pill')).toHaveText('Admin');
  await expect(row.locator('small')).toHaveCount(0);
});

test('landing: no sample figures until the backend counts them', async ({ page }) => {
  await page.goto('/');
  await expect(page.getByRole('heading', { level: 1, name: 'Discuss difficult cases with colleagues and experts worldwide.' })).toBeVisible();
  await expect(page.getByText(/countries/i)).toHaveCount(0);
  await expect(page.locator('dl')).toHaveCount(0);
});

test('register: the terms are rendered as Markdown, headings below the page\'s own, no raw markup', async ({ page }) => {
  const registration = (await (await page.request.get('/api/registration')).json()) as { generalTerms: { text: string } };
  const firstHeading = registration.generalTerms.text.split('\n').find((line) => line.startsWith('# '));
  expect(firstHeading, 'the general terms start with a Markdown heading').toBeTruthy();
  await page.goto('/account/register');

  const body = page.getByTestId('general-terms').locator('.tbody');
  await expect(body.getByRole('heading', { level: 3, name: firstHeading!.slice(2) })).toBeVisible();
  await expect(body).not.toContainText('# ');
  await expect(body).not.toContainText('`');
  await expect(page.getByRole('heading', { level: 1 })).toHaveCount(1);
});

test('register: general terms open and community rules folded, each with version and reading time, one checkbox', async ({ page }) => {
  const registration = (await (await page.request.get('/api/registration')).json()) as {
    name: string;
    generalTerms: { version: number };
    communityTerms: { version: number };
  };
  await page.goto('/account/register');

  const general = page.getByTestId('general-terms');
  const community = page.getByTestId('community-terms');
  await expect(general).toHaveAttribute('open', '');
  await expect(community).not.toHaveAttribute('open');
  await expect(general.locator('summary')).toContainText(`General terms of use version ${registration.generalTerms.version} · 1 min`);
  await expect(community.locator('summary')).toContainText(
    `Community rules of ${registration.name} version ${registration.communityTerms.version} · 1 min`,
  );
  await expect(page.getByRole('checkbox')).toHaveCount(1);

  await community.locator('summary').click();
  await expect(community).toHaveAttribute('open', '');
});

test('register: the message to the admins is folded behind a toggle that opens it and focuses the field', async ({ page }) => {
  await page.goto('/account/register');
  const toggle = page.getByRole('button', { name: 'Add a message to the admins (optional)' });
  const message = page.getByLabel('Message to the admins (optional)');

  await expect(toggle).toHaveAttribute('aria-expanded', 'false');
  await expect(message).toBeHidden();

  await toggle.click();

  await expect(toggle).toHaveAttribute('aria-expanded', 'true');
  await expect(message).toBeVisible();
  await expect(message).toBeFocused();
});
