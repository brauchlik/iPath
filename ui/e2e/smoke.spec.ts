import { expect, test } from '@playwright/test';
import { confirmLinkFromMailpit, registerThroughUi, signInThroughUi, syntheticUser } from './helpers';

// The goal path, driven only by what the UI and the API hand out: the registration page's terms, the link in the mail.
const layouts = [
  { name: 'phone', width: 390, height: 844 },
  { name: 'tablet', width: 820, height: 1180 },
  { name: 'desktop', width: 1280, height: 800 },
] as const;
const schemes = ['light', 'dark'] as const;

for (const layout of layouts) {
  for (const scheme of schemes) {
    test.describe(`${layout.name} ${scheme}`, () => {
      test.use({ viewport: { width: layout.width, height: layout.height }, colorScheme: scheme, locale: 'en-GB' });

      test(`goal path: register, confirm from the mail, sign in, see the pending application on the home page, sign out (${layout.name}, ${scheme})`, async ({ page }) => {
        const urls: string[] = [];
        page.on('request', (r) => urls.push(r.url()));
        const user = syntheticUser(layout.name.slice(0, 1) + scheme.slice(0, 1));

        await page.goto('/');
        await expect(page.getByRole('heading', { level: 1, name: 'Discuss difficult cases with colleagues and experts worldwide.' })).toBeVisible();
        await page.getByRole('link', { name: 'Create an account' }).click();
        await expect(page).toHaveURL(/\/account\/register$/);
        await registerThroughUi(page, user);
        await expect(page.getByRole('heading', { name: 'Check your email' })).toBeVisible();
        await expect(page.getByText(user.email)).toBeVisible();

        const link = await confirmLinkFromMailpit(user.email);
        const token = new URLSearchParams(new URL(link).hash.slice(1)).get('token');
        expect(token, 'the mail link carries a token in its fragment').toBeTruthy();

        await page.goto(link);
        await expect(page.getByRole('heading', { name: 'Your address is confirmed' })).toBeVisible();
        expect(new URL(page.url()).hash, 'the fragment is removed from the address bar').toBe('');
        expect(await page.evaluate(() => window.location.href)).not.toContain('token');

        await page.getByRole('link', { name: 'Sign in' }).click();
        await expect(page).toHaveURL(/\/login$/);
        await signInThroughUi(page, user.email, user.password);

        await expect(page.getByRole('heading', { level: 1, name: 'Welcome, Anna' })).toBeVisible();
        await expect(page.getByTestId('pending')).toContainText('Your application to iPath is waiting for the admins');
        await expect(page.getByTestId('communities')).toContainText('iPath');
        await expect(page.getByTestId('communities')).toContainText('Waiting');
        await expect(page.getByTestId('communities')).toContainText(/applied \d{1,2} [A-Z][a-z]{2} \d{4}/);

        await page.getByRole('button', { name: 'Account menu' }).click();
        await page.locator('#account-menu').getByRole('button', { name: 'Sign out' }).click();
        await expect(page.getByRole('heading', { name: 'Welcome, Anna' })).toHaveCount(0);
        await expect(page.getByRole('heading', { level: 1, name: 'Discuss difficult cases with colleagues and experts worldwide.' })).toBeVisible();
        expect(await page.evaluate(async () => (await fetch('/api/account/me')).status)).toBe(401);

        // Every request the browser made, including the page load from the mail link, is free of the token.
        const tokenEncoded = encodeURIComponent(token as string);
        const leaks = urls.filter((u) => u.includes(token as string) || u.includes(tokenEncoded) || u.includes('token='));
        expect(leaks).toEqual([]);
      });
    });
  }
}
