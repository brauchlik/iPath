import { control, expect, pairByTyping, resetStub, stubLog, stubState, test } from './helpers';
import type { Page } from '@playwright/test';

// LIVE2: a membership change ("counts-reset", the one content-free event for it) makes the app take the group list into its copy and sync once, so the new
// group is on the home screen and in the stored list (read offline), and its cases come with the sync. The stand-in sends the event only when the test says so.
const groupC = '0192b000-0000-7000-8000-0000000000c1';
const caseC = '0192c000-0000-7000-8000-000000000004';

interface SyncState {
  syncBodies: { position?: string; ids?: string[] }[];
  streams: number;
}

const state = async (page: Page) => (await stubState(page)) as unknown as SyncState;
const count = async (page: Page, path: string) => (await stubLog(page)).filter((r) => r.path === path).length;
// One sync run is an incremental call and, for a case the visible list names and the phone lacks, one fetch by ids; the runs are the calls without ids.
const runs = async (page: Page) => (await state(page)).syncBodies.filter((b) => !b.ids).length;
const synced = async (page: Page, count = 1) => expect.poll(async () => (await state(page)).syncBodies.length).toBeGreaterThanOrEqual(count);
// The app waits 1.5 s plus a random 0 to 3 s before it acts on a counts-reset.
const patient = { timeout: 15_000 };
const streamOpen = (page: Page) => expect.poll(async () => (await state(page)).streams).toBeGreaterThan(0);

test.beforeEach(async ({ page }) => {
  await resetStub(page);
});

test('counts-reset_ANewMembership_TheGroupAppearsAndOneSyncGoesOutForABurst_TheStoredListAndCasesAreReadOffline', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  await streamOpen(page);
  await expect(page.locator(`[data-group="${groupC}"]`)).toHaveCount(0);
  const syncsBefore = await runs(page);

  await control(page, { action: 'joinGroupC', value: true });
  for (let i = 0; i < 6; i++) await control(page, { action: 'emit', event: 'counts-reset' });

  await expect(page.locator(`[data-group="${groupC}"]`)).toBeVisible(patient);
  await expect.poll(() => runs(page), patient).toBe(syncsBefore + 1);
  // The burst was one run: nothing more goes out afterwards.
  await page.waitForTimeout(5000);
  expect(await runs(page)).toBe(syncsBefore + 1);
  const bodies = (await state(page)).syncBodies;
  expect(bodies.filter((b) => !b.ids).at(-1)?.position).toBeDefined();
  // The new group's case came by the ids the visible list named (the phone fetched what it lacked), once.
  expect(bodies.filter((b) => b.ids?.includes(caseC))).toHaveLength(1);
  expect(await count(page, '/api/groups')).toBeGreaterThan(0);

  // Offline: the stored group list has the group, and the copy has its case.
  await control(page, { action: 'setOffline', value: true });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('offline-indicator')).toBeVisible();
  await page.locator(`[data-group="${groupC}"]`).click();
  await expect(page.getByTestId('list-screen')).toBeVisible();
  await expect(page.locator('.crow.pl')).toHaveCount(1);
  await expect(page.locator('.crow.pl').first()).toContainText('Synthetic case: new group');
  await page.goBack();
  await expect(page.locator(`[data-group="${groupC}"]`)).toBeVisible();
});

test('counts-reset_AMembershipEnds_TheGroupAndItsCasesGoFromTheCopy', async ({ page }) => {
  await control(page, { action: 'joinGroupC', value: true });
  await pairByTyping(page);
  await synced(page);
  await streamOpen(page);
  await expect(page.locator(`[data-group="${groupC}"]`)).toBeVisible();
  const syncsBefore = await runs(page);

  await control(page, { action: 'joinGroupC', value: false });
  await control(page, { action: 'emit', event: 'counts-reset' });
  await expect(page.locator(`[data-group="${groupC}"]`)).toHaveCount(0, patient);
  await expect.poll(() => runs(page), patient).toBe(syncsBefore + 1);

  await control(page, { action: 'setOffline', value: true });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('offline-indicator')).toBeVisible();
  await expect(page.locator(`[data-group="${groupC}"]`)).toHaveCount(0);
  await page.goto(`/#/groups/${groupC}`);
  await expect(page.getByTestId('list-screen')).toBeVisible();
  await expect(page.locator('.crow.pl')).toHaveCount(0);
});

// Marking a group read raises the same event; the list is the same afterwards, so the app takes the group list but does not sync.
test('counts-reset_TheListIsUnchanged_NoSyncGoesOut', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  await streamOpen(page);
  const syncsBefore = await count(page, '/api/sync');
  const groupsBefore = await count(page, '/api/groups');

  for (let i = 0; i < 3; i++) await control(page, { action: 'emit', event: 'counts-reset' });
  await expect.poll(() => count(page, '/api/groups'), patient).toBeGreaterThan(groupsBefore);
  await page.waitForTimeout(5000);
  expect(await count(page, '/api/sync')).toBe(syncsBefore);
});

test('counts-reset_ALockedCopy_NoSyncGoesOut', async ({ page }) => {
  await page.clock.install();
  await pairByTyping(page);
  await synced(page);
  await streamOpen(page);
  await page.getByTestId('open-settings').click();
  await page.getByTestId('debug-lock').fill('1');
  await page.getByTestId('debug-lock').dispatchEvent('change');
  await page.clock.fastForward('02:00');
  await expect(page.getByTestId('lock-screen')).toHaveAttribute('data-lock', 'sync');
  await streamOpen(page);
  const syncsBefore = await count(page, '/api/sync');

  await control(page, { action: 'joinGroupC', value: true });
  await control(page, { action: 'emit', event: 'counts-reset' });
  await page.waitForTimeout(500);
  await page.clock.fastForward('00:10');
  await page.waitForTimeout(1000);
  expect(await count(page, '/api/sync')).toBe(syncsBefore);
});
