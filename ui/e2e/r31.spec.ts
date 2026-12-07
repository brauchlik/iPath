import { expect, test } from '@playwright/test';
import { createConfirmedUser, signInThroughUi } from './helpers';
import { e2e } from './ports.mjs';

// R31: "Forgot password?" on the sign-in page, against the real API and Mailpit. Synthetic accounts only.
test.use({ locale: 'en-GB' });

const neutral = 'If an account with this address can use it, we sent a link.';

async function resetLinkFromMailpit(email: string): Promise<string> {
  let link: string | undefined;
  await expect
    .poll(
      async () => {
        const search = await fetch(`${e2e.mailpitUrl}/api/v1/search?query=${encodeURIComponent(`to:"${email}"`)}`);
        const messages = ((await search.json()) as { messages: { ID: string }[] }).messages ?? [];
        for (const message of messages) {
          const body = (await (await fetch(`${e2e.mailpitUrl}/api/v1/message/${message.ID}`)).json()) as { Text: string; HTML: string };
          const match = `${body.Text}\n${body.HTML}`.match(/https?:\/\/[^\s"'<>]+\/account\/reset-password#[^\s"'<>]+/);
          if (match) {
            link = match[0].replaceAll('&amp;', '&');
            return true;
          }
        }
        return false;
      },
      { timeout: 30_000, intervals: [250, 500, 1000] },
    )
    .toBe(true);
  return link as string;
}

test('forgot password: link on sign-in, neutral answer for known and unknown address, mail, new password signs in', async ({ page }) => {
  const user = await createConfirmedUser(page, 'r31');
  await page.goto('/login');

  await expect(page.getByRole('link', { name: 'Forgot password?' })).toBeVisible();
  await page.getByRole('link', { name: 'Forgot password?' }).click();
  await expect(page).toHaveURL(/\/account\/forgot-password$/);

  await page.getByLabel('Email').fill(user.email);
  await page.getByRole('button', { name: 'Send the link' }).click();
  await expect(page.getByTestId('forgot-sent')).toContainText(neutral);

  await page.getByRole('button', { name: 'Use another address' }).click();
  await page.getByLabel('Email').fill(`nobody.${user.userName}@example.com`);
  await page.getByRole('button', { name: 'Send the link' }).click();
  await expect(page.getByTestId('forgot-sent')).toContainText(neutral);

  const link = await resetLinkFromMailpit(user.email);
  expect(link.startsWith(e2e.uiUrl) || link.includes('/account/reset-password#userId=')).toBe(true);
  await page.goto(link);
  await expect(page).toHaveURL(/\/account\/reset-password$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Choose a new password' })).toBeVisible();

  const changed = 'Slide-Pathology-9';
  await page.getByLabel('New password').fill('short');
  await page.getByRole('button', { name: 'Save password' }).click();
  await expect(page.getByText('The password does not meet all the rules below.')).toBeVisible();
  await page.getByLabel('New password').fill(changed);
  await page.getByLabel('Confirm password').fill(changed);
  await page.getByRole('button', { name: 'Save password' }).click();
  await expect(page.getByTestId('reset-done')).toBeVisible();

  await page.getByRole('link', { name: 'Sign in' }).first().click();
  await signInThroughUi(page, user.email, changed);
  await expect(page).not.toHaveURL(/\/login$/);

  await page.goto(link);
  await page.getByLabel('New password').fill('Other-Slide-Pathology-3');
  await page.getByLabel('Confirm password').fill('Other-Slide-Pathology-3');
  await page.getByRole('button', { name: 'Save password' }).click();
  await expect(page.getByTestId('reset-invalid')).toContainText('expired or was used already');
});
