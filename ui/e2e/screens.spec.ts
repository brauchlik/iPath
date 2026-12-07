import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import {
  confirmLinkFromMailpit, legacyUser, registerThroughUi, seededAdmin, signInThroughUi, syntheticUser, visibleLanguageSelect,
} from './helpers';

// Screenshots for the design review, not a test: runs only with IPATH_SCREENS_DIR set (a folder outside the repo).
// npx playwright test screens --project=chromium   (with IPATH_SCREENS_DIR=...)
const dir = process.env.IPATH_SCREENS_DIR;
const widths = [390, 820, 1280];
const schemes = ['light', 'dark'] as const;

test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'en-GB' });
test.setTimeout(10 * 60_000);

async function shoot(page: Page, name: string, prepare: () => Promise<void>, only?: { width: number; scheme: 'light' | 'dark' }) {
  for (const scheme of schemes) {
    if (only && only.scheme !== scheme) continue;
    await page.emulateMedia({ colorScheme: scheme });
    for (const width of widths) {
      if (only && only.width !== width) continue;
      await page.setViewportSize({ width, height: width === 390 ? 844 : width === 820 ? 1180 : 800 });
      await prepare();
      await page.screenshot({ path: join(dir as string, `${name}-${width}-${scheme}.png`), fullPage: true });
    }
  }
}

async function signIn(page: Page, email: string, password: string) {
  await page.goto('/login');
  await signInThroughUi(page, email, password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
}

async function signOut(page: Page) {
  await page.goto('/');
  await page.getByRole('button', { name: 'Account menu' }).click();
  await page.locator('#account-menu').getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Discuss difficult cases' })).toBeVisible();
}

test('screens', async ({ page }) => {
  mkdirSync(dir as string, { recursive: true });
  // The sample news are dated 25–31 Oct 2026; a fixed day keeps "new" and the open item the same in every shot.
  await page.clock.setFixedTime(new Date('2026-10-31T12:00:00Z'));
  const user = syntheticUser('sc');

  await shoot(page, '01-landing', async () => {
    await page.goto('/');
    await expect(page.getByText('Discuss difficult cases')).toBeVisible();
  });
  for (const lang of ['de', 'fr']) {
    await shoot(page, `01-landing-${lang}`, async () => {
      await page.goto('/');
      await visibleLanguageSelect(page).selectOption(lang);
      await expect(page.locator('html')).toHaveAttribute('lang', lang);
    });
  }
  await page.goto('/');
  await visibleLanguageSelect(page).selectOption('en');

  await shoot(page, '02-login', async () => {
    await page.goto('/login');
  });
  await shoot(page, '03-login-wrong-password', async () => {
    await page.goto('/login');
    await signInThroughUi(page, 'nobody@example.com', 'Wrong-password-1');
    await expect(page.getByTestId('notice')).toBeVisible();
  });
  await shoot(page, '04-register', async () => {
    await page.goto('/account/register');
    await page.getByLabel('Password', { exact: true }).fill('Pathology');
  });
  await shoot(page, '04-register-message', async () => {
    await page.goto('/account/register');
    await page.getByRole('button', { name: 'Add a message to the admins (optional)' }).click();
  });
  await shoot(page, '05-register-errors', async () => {
    await page.goto('/account/register');
    await page.getByRole('button', { name: 'Create account' }).click();
    await expect(page.locator('#rg-terms-error')).toBeVisible();
  });

  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto('/account/register');
  await registerThroughUi(page, user);
  await shoot(page, '06-check-mail', async () => {
    await page.reload();
    await expect(page.getByText(user.email)).toBeVisible();
  });

  const link = await confirmLinkFromMailpit(user.email);
  await page.goto(link);
  await expect(page.getByRole('heading', { name: 'Your address is confirmed' })).toBeVisible();
  await shoot(page, '07-confirmed', async () => {
    await page.evaluate(() => window.scrollTo(0, 0));
  });
  await shoot(page, '08-confirm-invalid', async () => {
    await page.goto('/account/confirm-email#userId=01a19164-7391-77ca-bb94-be89f47efc70&token=used');
    await expect(page.getByRole('heading', { name: 'This link has expired or was used already' })).toBeVisible();
  });
  await shoot(page, '09-not-found', async () => {
    await page.goto('/no-such-page');
    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
  });

  await signIn(page, user.email, user.password);
  await shoot(page, '10-home-waiting', async () => {
    await page.reload();
    await expect(page.getByTestId('pending')).toBeVisible();
  });
  await shoot(page, '11-home-menu', async () => {
    await page.reload();
    await page.getByRole('button', { name: 'Account menu' }).click();
  });
  await signOut(page);

  const admin = seededAdmin();
  await signIn(page, admin.email, admin.password);
  await page.emulateMedia({ colorScheme: 'light' });
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto('/dev');
  const row = page.getByTestId('dev-applications').locator(`tr[data-user="${user.userName}"]`);
  await expect(row).toBeVisible();
  await shoot(page, '12-dev', async () => {
    await page.reload();
    await expect(page.getByTestId('dev-mail').locator('tbody tr').first()).toBeVisible();
  }, { width: 1280, scheme: 'light' });
  await row.getByRole('button', { name: `Grant: ${user.userName}` }).click();
  await expect(row).toHaveCount(0);
  await shoot(page, '13-dev-menu', async () => {
    await page.goto('/');
    await page.getByRole('button', { name: 'Account menu' }).click();
  }, { width: 1280, scheme: 'light' });
  await signOut(page);

  await signIn(page, user.email, user.password);
  await shoot(page, '14-home-member', async () => {
    await page.reload();
    await expect(page.getByTestId('communities')).toContainText('Member');
  });
});

// UI P1: the shell, a case list and a case view as the seeded admin; the case is the first published one with images.
test('screens: shell, case list, case view', async ({ page }) => {
  mkdirSync(dir as string, { recursive: true });
  await page.clock.setFixedTime(new Date('2026-10-31T12:00:00Z'));
  const admin = seededAdmin();
  await signIn(page, admin.email, admin.password);
  const target = await page.evaluate(async () => {
    const groups = (await (await fetch('/api/groups')).json()) as { id: string }[];
    for (const group of groups) {
      const list = (await (await fetch(`/api/groups/${group.id}/cases?page=1&pageSize=100`)).json()) as {
        items: { id: string; state: string }[];
      };
      for (const item of list.items.filter((c) => c.state === 'Published')) {
        const details = (await (await fetch(`/api/cases/${item.id}`)).json()) as { images: unknown[] };
        if (details.images.length >= 2) return { groupId: group.id, caseId: item.id };
      }
    }
    return null;
  });
  expect(target).not.toBeNull();

  await shoot(page, '15-shell-home', async () => {
    await page.goto('/');
    await expect(page.getByTestId('sidebar')).toBeAttached();
  });
  await shoot(page, '16-shell-drawer', async () => {
    await page.goto('/');
    await page.getByRole('button', { name: 'Navigation' }).click();
    // The drawer slides in (0.2 s); wait until it is in place.
    await expect.poll(() => page.getByTestId('sidebar').evaluate((el) => el.getBoundingClientRect().left)).toBe(0);
  }, { width: 390, scheme: 'light' });
  await shoot(page, '17-case-list', async () => {
    await page.goto(`/groups/${target!.groupId}`);
    await expect(page.getByTestId('case-list')).toBeVisible();
    await page.evaluate(() => Promise.all([...document.images].map((i) => i.decode().catch(() => undefined))));
  });
  await shoot(page, '18-case-view', async () => {
    await page.goto(`/cases/${target!.caseId}`);
    await expect(page.getByTestId('discussion')).toBeVisible();
    await page.evaluate(() => Promise.all([...document.images].map((i) => i.decode().catch(() => undefined))));
  });
  await shoot(page, '19-case-viewer', async () => {
    await page.goto(`/cases/${target!.caseId}`);
    await page.getByTestId('gallery').locator('.gtiles .th').first().click();
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  });
});

// UI P1.1: the case with a folder and a subfolder (root with the folder tile, inside the folder), the case list, and the
// same case made long with synthetic comments: the window at the top and scrolled to the end (sidebar and gallery stay).
test('screens: folders, case list, long case page', async ({ page }) => {
  mkdirSync(dir as string, { recursive: true });
  await page.clock.setFixedTime(new Date('2026-10-31T12:00:00Z'));
  const admin = seededAdmin();
  await signIn(page, admin.email, admin.password);
  const target = await page.evaluate(async () => {
    interface Node { id: string; kind: string; children: Node[] }
    const groups = (await (await fetch('/api/groups')).json()) as { id: string }[];
    for (const group of groups) {
      const list = (await (await fetch(`/api/groups/${group.id}/cases?page=1&pageSize=100`)).json()) as { items: { id: string }[] };
      for (const item of list.items) {
        const details = (await (await fetch(`/api/cases/${item.id}`)).json()) as { documents: Node[]; canComment: boolean };
        const folder = details.documents.find((d) => d.kind === 'Folder' && d.children.some((c) => c.kind === 'Folder'));
        if (folder && details.canComment) return { groupId: group.id, caseId: item.id, folderId: folder.id };
      }
    }
    return null;
  });
  expect(target).not.toBeNull();
  const settle = () => page.evaluate(() => Promise.all([...document.images].map((i) => i.decode().catch(() => undefined))));

  await shoot(page, '20-case-folders-root', async () => {
    await page.goto(`/cases/${target!.caseId}`);
    await expect(page.getByTestId('gallery').locator('.gtiles .ft').first()).toBeVisible();
    await settle();
  });
  await shoot(page, '21-case-folder-inside', async () => {
    await page.goto(`/cases/${target!.caseId}?folder=${target!.folderId}`);
    await expect(page.getByTestId('breadcrumb')).toBeVisible();
    await settle();
  });
  await shoot(page, '22-case-list', async () => {
    await page.goto(`/groups/${target!.groupId}`);
    await expect(page.getByTestId('case-list')).toBeVisible();
    await settle();
  });

  const posted = await page.evaluate(async (caseId) => {
    const statuses: number[] = [];
    for (let i = 1; i <= 10; i++) {
      const response = await fetch(`/api/cases/${caseId}/comments`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ text: `Synthetic comment ${i} for the screenshot of a long case page.\nA second line, so the thread grows.` }),
      });
      statuses.push(response.status);
    }
    return statuses;
  }, target!.caseId);
  expect(posted.every((s) => s === 201)).toBe(true);

  for (const scheme of schemes) {
    await page.emulateMedia({ colorScheme: scheme });
    for (const width of widths) {
      await page.setViewportSize({ width, height: width === 390 ? 844 : width === 820 ? 1180 : 800 });
      await page.goto(`/cases/${target!.caseId}`);
      await expect(page.getByTestId('discussion').getByTestId('comment').first()).toBeVisible();
      await settle();
      // Window shots, not full page: a full-page capture keeps the window's height for fixed and sticky parts (the rail,
      // the gallery), so they would look cut off.
      await page.screenshot({ path: join(dir as string, `23-case-long-top-${width}-${scheme}.png`) });
      await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
      await page.screenshot({ path: join(dir as string, `24-case-long-scrolled-${width}-${scheme}.png`) });
    }
  }
});

// A7: the three screens of a legacy user's first day: sign-in with the new label, the password step, the terms gate.
// Uses legacy-7 (seed-dev --legacy-users in run-api.mjs). The step lives in memory only, so the shots resize the page
// instead of navigating.
test('screens: legacy first day', async ({ page }) => {
  mkdirSync(dir as string, { recursive: true });
  await page.clock.setFixedTime(new Date('2026-10-31T12:00:00Z'));
  const legacy = legacyUser(7);

  await shoot(page, 'a7-01-signin', async () => {
    await page.goto('/login');
    await expect(page.getByLabel('Email or user name')).toBeVisible();
  });

  await page.goto('/login');
  await signInThroughUi(page, legacy.userName, legacy.password);
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome to the new iPath' })).toBeVisible();
  await page.getByLabel('New password').fill('Pathology-7');
  await shoot(page, 'a7-02-password-step', async () => {
    await expect(page.getByLabel('New password')).toBeVisible();
  });

  await page.getByLabel('New password').fill('Pathology-Slide-7');
  await page.getByLabel('Confirm password').fill('Pathology-Slide-7');
  await page.getByRole('button', { name: 'Save and continue' }).click();
  await expect(page.getByTestId('terms-gate')).toBeVisible();
  await shoot(page, 'a7-03-terms-gate', async () => {
    await expect(page.getByTestId('terms-text')).toBeVisible();
  });
});
