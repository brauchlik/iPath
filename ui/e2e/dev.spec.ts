import { expect, test, type Page } from '@playwright/test';
import { createConfirmedUser, seededAdmin, signInThroughUi } from './helpers';

// /dev is for the Developer role only. Everyone else gets the ordinary "page not found" at the same address.
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });

async function signIn(page: Page, email: string, password: string) {
  await page.goto('/login');
  await signInThroughUi(page, email, password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
}

async function expectNotFound(page: Page) {
  await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
  await expect(page.getByText('Developer tools')).toHaveCount(0);
  await expect(page).toHaveURL(/\/dev$/);
}

test('/dev: a signed-out visitor gets "page not found", not the sign-in page', async ({ page }) => {
  await page.goto('/dev');

  await expectNotFound(page);
  await expect(page.getByRole('button', { name: 'Sign in' })).toHaveCount(0);
});

test('/dev: a registered, confirmed user without the Developer role gets "page not found" and no menu entry', async ({ page }) => {
  const user = await createConfirmedUser(page, 'nd');
  await signIn(page, user.email, user.password);
  await page.getByRole('button', { name: 'Account menu' }).click();
  await expect(page.getByRole('link', { name: 'Developer tools' })).toHaveCount(0);

  await page.goto('/dev');

  await expectNotFound(page);
});

test('/dev: the seeded developer opens it from the sidebar and sees the five sections', async ({ page }) => {
  const admin = seededAdmin();
  await signIn(page, admin.email, admin.password);

  await page.getByTestId('nav-heading-dev').click();
  await page.getByTestId('nav-dev').click();

  await expect(page).toHaveURL(/\/dev$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Developer tools' })).toBeVisible();
  for (const name of ['Applications', 'Users', 'Groups', 'Legacy import', 'Mail queue']) {
    await expect(page.getByRole('heading', { level: 2, name })).toBeVisible();
  }
  await expect(page.getByTestId('dev-applications')).toContainText('Default community: iPath');
  await expect(page.getByTestId('dev-users').locator('tbody tr').first()).toBeVisible();
  await expect(page.getByTestId('dev-mail').locator('tbody tr').first()).toBeVisible();
  await expect(page.locator('.note.bad')).toHaveCount(0);
});

test('/dev: one Grant makes the application disappear from the list', async ({ page, browser }) => {
  const applicant = await createConfirmedUser(page, 'gr');
  const admin = seededAdmin();
  await signIn(page, admin.email, admin.password);
  await page.goto('/dev');
  const row = page.getByTestId('dev-applications').locator(`tr[data-user="${applicant.userName}"]`);
  await expect(row).toBeVisible();

  await row.getByRole('button', { name: `Grant: ${applicant.userName}` }).click();

  await expect(page.getByTestId('dev-applications').getByRole('status')).toHaveText(`Granted: ${applicant.userName} is now a member.`);
  await expect(row).toHaveCount(0);

  const applicantContext = await browser.newContext({ locale: 'en-GB' });
  const applicantPage = await applicantContext.newPage();
  await signIn(applicantPage, applicant.email, applicant.password);
  await expect(applicantPage.getByTestId('communities')).toContainText('Member');
  await expect(applicantPage.getByTestId('pending')).toHaveCount(0);
  await applicantContext.close();
});

test('/dev: Users gives the Developer role and locks; a developer without Admin sees the server refuse in plain words', async ({ page, browser }) => {
  const user = await createConfirmedUser(page, 'dv');
  const admin = seededAdmin();
  await signIn(page, admin.email, admin.password);
  await page.goto('/dev');
  const users = page.getByTestId('dev-users');
  // The section lists its first page when it opens; the search is typed after that answer is in, never beside it.
  await expect(users.locator('tbody tr').first()).toBeVisible();
  await users.getByLabel('Search (user name, email or name)').fill(user.userName);
  await users.getByRole('button', { name: 'Search' }).click();
  const row = users.locator(`tr[data-user="${user.userName}"]`);
  await expect(users.locator('tbody tr')).toHaveCount(1);

  await row.getByRole('button', { name: `Give Developer: ${user.userName}` }).click();
  await expect(row).toContainText('Developer');
  await expect(row.getByRole('button', { name: `Take Developer: ${user.userName}` })).toBeVisible();

  const devContext = await browser.newContext({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
  const devPage = await devContext.newPage();
  await signIn(devPage, user.email, user.password);
  await devPage.goto('/dev');
  await expect(devPage.getByRole('heading', { level: 1, name: 'Developer tools' })).toBeVisible();
  await expect(devPage.getByTestId('dev-applications').getByRole('alert')).toHaveText('The server refused: this needs the Admin role.');
  await expect(devPage.getByTestId('dev-users').getByRole('alert')).toHaveText('The server refused: this needs the Admin role.');
  await expect(devPage.getByTestId('dev-mail').locator('tbody tr').first()).toBeVisible();
  await expect(devPage.getByTestId('dev-groups').getByRole('alert')).toHaveText('The server refused: this needs the Admin role.');
  await expect(devPage.getByTestId('dev-legacy').getByRole('alert').first())
    .toHaveText('The server refused: this needs both the Developer and the Admin role.');
  await devContext.close();

  await row.getByRole('button', { name: `Lock: ${user.userName}` }).click();
  await expect(row.getByRole('button', { name: `Unlock: ${user.userName}` })).toBeVisible();
  await row.getByRole('button', { name: `Unlock: ${user.userName}` }).click();
  await expect(row.getByRole('button', { name: `Lock: ${user.userName}` })).toBeVisible();
  await row.getByRole('button', { name: `Take Developer: ${user.userName}` }).click();
  await expect(row.getByRole('button', { name: `Give Developer: ${user.userName}` })).toBeVisible();
});

test('/dev: a refusal is shown as our notice, never the server text', async ({ page }) => {
  const admin = seededAdmin();
  await page.route('**/api/mail/queue**', (route) =>
    route.fulfill({
      status: 403,
      contentType: 'application/problem+json',
      body: JSON.stringify({ title: 'Forbidden', status: 403, detail: 'RAW SERVER DETAIL', code: 'Authorization.Forbidden' }),
    }),
  );
  await signIn(page, admin.email, admin.password);
  await page.goto('/dev');

  await expect(page.getByTestId('dev-mail').getByRole('alert')).toHaveText('The server refused: this needs the Developer role.');
  await expect(page.getByText('RAW SERVER DETAIL')).toHaveCount(0);
});

test('/dev: Groups creates an Own group in the default community, adds a member and a moderator, removes the member', async ({ page }) => {
  const user = await createConfirmedUser(page, 'gm');
  const admin = seededAdmin();
  await signIn(page, admin.email, admin.password);
  await page.goto('/dev');
  const groups = page.getByTestId('dev-groups');
  await expect(groups).toContainText('Default community: iPath');
  const name = `E2E group ${Date.now().toString(36)}`;

  await groups.getByLabel('Name').fill(name);
  await groups.getByLabel('Membership').selectOption('Own');
  await groups.getByRole('button', { name: 'Create group' }).click();

  await expect(groups.getByRole('status')).toHaveText(`Created: ${name}.`);
  await expect(groups.getByTestId('dev-group').getByRole('heading', { level: 3, name })).toBeVisible();
  await groups.getByLabel('Find a user (user name, email or name)').fill(user.userName);
  await groups.getByRole('button', { name: 'Search' }).click();
  const found = groups.getByTestId('dev-group-found').locator(`li[data-user="${user.userName}"]`);
  await found.getByRole('button', { name: `Add as member: ${user.userName}` }).click();
  await expect(groups.getByTestId('dev-group-members')).toContainText(user.userName);
  await groups.getByLabel('Find a user (user name, email or name)').fill(user.userName);
  await groups.getByRole('button', { name: 'Search' }).click();
  await found.getByRole('button', { name: `Make moderator: ${user.userName}` }).click();
  await expect(groups.getByTestId('dev-group-moderators')).toContainText(user.userName);

  await groups.getByTestId('dev-group-members').getByRole('button', { name: `Remove: ${user.userName}` }).click();

  await expect(groups.getByRole('status')).toHaveText(`Done: Remove for ${user.userName}.`);
  await expect(groups.getByTestId('dev-group-members')).toHaveCount(0);
  await expect(groups.locator('.note.bad')).toHaveCount(0);
});

test('/dev: Legacy import without a legacy database says it is not configured', async ({ page }) => {
  const admin = seededAdmin();
  await signIn(page, admin.email, admin.password);
  await page.goto('/dev');

  const legacy = page.getByTestId('dev-legacy');
  await expect(legacy.getByRole('heading', { level: 2, name: 'Legacy import' })).toBeVisible();
  await expect(legacy.getByTestId('dev-legacy-not-configured')).toHaveText(
    'The legacy database is not configured (ConnectionStrings:LegacyIPath in user secrets or the environment).',
  );
  await expect(legacy.getByRole('alert')).toHaveCount(0);
});

// The e2e Api has no legacy database: the list, the start and the run are answered here with synthetic data, so the
// section's own behaviour is checked (start, progress that refreshes until the run ends, counts, review list, log).
test('/dev: Legacy import starts a run and follows it until it ends', async ({ page }) => {
  const admin = seededAdmin();
  const run = {
    id: '0199f000-0000-7000-8000-000000000001', legacyGroupId: 4711, groupId: null, groupName: null,
    state: 'Queued', phase: 'Communities', attempts: 0, lastError: null, startedOn: '2026-10-31T10:00:00Z', finishedOn: null,
  };
  let polls = 0;
  const current = () => (polls >= 2
    ? { ...run, state: 'Succeeded', phase: 'Done', attempts: 1, groupName: 'Synthetic group', finishedOn: '2026-10-31T10:01:00Z' }
    : { ...run, state: 'Running', phase: 'Cases', attempts: 1 });
  await page.route('**/api/dev/legacy-import/groups?**', (route) => route.fulfill({
    json: {
      items: [{ legacyId: 4711, name: 'Synthetic group', communities: [{ legacyId: 3, name: 'Synthetic community' }], caseCount: 12,
        memberCount: 4, lastActivity: '2024-02-01T08:00:00Z', importedGroupId: null, homeCommunityDecided: true }],
      page: 1, pageSize: 20, totalCount: 1,
    },
  }));
  await page.route('**/api/dev/legacy-import/groups/4711/import', (route) => route.fulfill({ status: 202, json: run }));
  await page.route('**/api/dev/legacy-import/runs?**', (route) => route.fulfill({
    json: { items: polls === 0 ? [] : [current()], page: 1, pageSize: 10, totalCount: polls === 0 ? 0 : 1 },
  }));
  await page.route(`**/api/dev/legacy-import/runs/${run.id}`, (route) => {
    polls += 1;
    return route.fulfill({
      json: {
        run: current(),
        counts: [{ kind: 'Case', outcome: 'Imported', reason: null, count: 11 }, { kind: 'Case', outcome: 'Skipped', reason: 'OwnerNotImported', count: 1 }],
        log: [{ at: '2026-10-31T10:00:30Z', text: 'Case 99 skipped: its owner (legacy user 7) is not imported.' }],
        review: [{ kind: 'GroupRootFolder', legacyId: 55, parentLegacyId: null, title: 'Synthetic folder', caseCount: 2, imageCount: 5 }],
      },
    });
  });
  await signIn(page, admin.email, admin.password);
  await page.goto('/dev');
  const legacy = page.getByTestId('dev-legacy');
  await expect(legacy.getByText('No imports yet.')).toBeVisible();

  await legacy.locator('tr[data-legacy-group="4711"]').getByRole('button', { name: 'Import: Synthetic group' }).click();

  await expect(legacy.getByRole('status').first()).toHaveText('Import of legacy group 4711 queued.');
  const details = legacy.getByTestId('dev-legacy-run');
  await expect(details).toContainText('State: Succeeded', { timeout: 15_000 });
  await expect(legacy.getByTestId('dev-legacy-runs')).toContainText('Synthetic group');
  await expect(details.getByTestId('dev-legacy-counts')).toContainText('OwnerNotImported');
  await expect(details.getByTestId('dev-legacy-review')).toContainText('Folder at the group’s top level');
  await expect(details.getByTestId('dev-legacy-review')).toContainText('Synthetic folder');
  await expect(details.getByTestId('dev-legacy-log')).toContainText('Case 99 skipped');
  await expect(legacy.getByText('Refreshing while an import runs.')).toHaveCount(0);
});
