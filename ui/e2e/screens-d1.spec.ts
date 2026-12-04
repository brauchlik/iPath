import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { createConfirmedUser, signInThroughUi, syntheticUser } from './helpers';
import { adminPage, banThroughApi, newMember, postOpinion, sampleCases } from './d1Helpers';

// D1 screenshots for the maintainer's layout review, not a test: runs only with IPATH_SCREENS_DIR set (a folder outside the repo).
// Synthetic accounts and texts only. npx playwright test screens-d1 --project=chromium   (with IPATH_SCREENS_DIR=...)
const dir = process.env.IPATH_SCREENS_DIR;
const widths = [390, 1280];

test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'en-GB' });
test.setTimeout(6 * 60_000);

async function shoot(page: Page, name: string, prepare: () => Promise<void>) {
  for (const width of widths) {
    await page.setViewportSize({ width, height: width === 390 ? 844 : 900 });
    await prepare();
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expect(overflow, `${name} at ${width}: no sideways scroll`).toBeLessThanOrEqual(0);
    await page.screenshot({ path: join(dir as string, `d1-${name}-${width}.png`), fullPage: true });
  }
}

test('screens D1', async ({ browser, page }) => {
  mkdirSync(dir as string, { recursive: true });
  const admin = await adminPage(browser);
  const { blindCaseId, normalCaseId } = await sampleCases(admin);
  const a = await newMember(browser, admin, 'shota');
  const b = await newMember(browser, admin, 'shotb');
  const discussionOf = (p: Page) => p.getByTestId('discussion');

  await postOpinion(b.page, blindCaseId, 'Synthetic opinion B: reactive change, no atypia.');
  await discussionOf(b.page).getByTestId('lock-opinion').click();
  await postOpinion(a.page, blindCaseId, 'Synthetic opinion A: favour a benign lesion; would like a second level.');
  await shoot(a.page, '01-blind-before-locking', async () => {
    await a.page.goto(`/cases/${blindCaseId}`);
    await expect(discussionOf(a.page).getByTestId('opinions-hint')).toBeVisible();
  });
  await discussionOf(a.page).getByTestId('lock-opinion').click();
  await shoot(a.page, '02-blind-after-locking', async () => {
    await a.page.goto(`/cases/${blindCaseId}`);
    await expect(discussionOf(a.page).getByTestId('comment')).toHaveCount(2);
  });

  await shoot(admin, '03-moderator-before-reveal', async () => {
    await admin.goto(`/cases/${blindCaseId}`);
    await expect(discussionOf(admin).getByTestId('reveal-opinions')).toBeVisible();
  });
  await shoot(admin, '04-moderator-after-reveal', async () => {
    await admin.goto('/');
    await admin.goto(`/cases/${blindCaseId}`);
    await discussionOf(admin).getByTestId('reveal-opinions').click();
    await expect(discussionOf(admin).getByTestId('opinions-revealed')).toBeVisible();
  });

  await a.page.goto(`/cases/${normalCaseId}`);
  await discussionOf(a.page).getByLabel('Write a comment').fill('Synthetic comment with a tpyo.');
  await discussionOf(a.page).getByRole('button', { name: 'Send' }).click();
  await shoot(a.page, '05-comment-editable', async () => {
    await a.page.goto(`/cases/${normalCaseId}`);
    await expect(discussionOf(a.page).getByTestId('editable-until').first()).toBeVisible();
  });
  await shoot(a.page, '06-comment-editing', async () => {
    await a.page.goto('/');
    await a.page.goto(`/cases/${normalCaseId}`);
    await discussionOf(a.page).getByTestId('comment').filter({ hasText: 'tpyo' }).getByTestId('edit-comment').click();
  });

  const banned = await createConfirmedUser(page, 'shotban');
  const bannedId = await admin.evaluate(async (userName) => {
    const found = (await (await fetch('/api/admin/users/search', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text: userName }),
    })).json()) as { items: { id: string; userName: string }[] };
    return found.items.find((u) => u.userName === userName)!.id;
  }, banned.userName);
  await banThroughApi(admin, bannedId);
  await shoot(page, '07-signin-banned', async () => {
    await page.goto('/login');
    await signInThroughUi(page, banned.email, banned.password);
    await expect(page.getByTestId('notice')).toContainText('blocked');
  });

  await page.route('**/api/account/login', (route) => route.fulfill({
    status: 429,
    contentType: 'application/problem+json',
    body: JSON.stringify({ title: 'Too Many Requests', status: 429, detail: 'Too many failed sign-ins.', code: 'SignIn.AddressBlocked' }),
  }));
  const someone = syntheticUser('shotblocked');
  await shoot(page, '08-signin-address-blocked', async () => {
    await page.goto('/login');
    await signInThroughUi(page, someone.email, someone.password);
    await expect(page.getByTestId('notice')).toContainText('network');
  });
});
