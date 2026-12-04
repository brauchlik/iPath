import { askServer, control, expect, pairByTyping, pairingCode, resetStub, stubLog, stubState, stubUrl, test } from './helpers';
import type { Page } from '@playwright/test';

// The offline copy against the stand-in server, which speaks the real sync contract (position, viewed and limit bound into the cursor, a visible list with a
// hash, gzip for the first sync only). The browser has no SQLCipher: the copy is the in-memory SQLite of the stand-in (sql.js), same SQL as the phone. "Offline" is
// the stand-in dropping every API connection (not the browser's offline switch, which would also stop the app's own lazy page chunks).
interface SyncState {
  syncBodies: { position?: string; cursor?: string; viewed?: string[]; limit?: number; ids?: string[] }[];
  syncEncodings: string[];
  commentIds: (string | null)[];
}

const state = async (page: Page) => (await stubState(page)) as unknown as SyncState;
const synced = async (page: Page, count = 1) => expect.poll(async () => (await state(page)).syncBodies.length).toBeGreaterThanOrEqual(count);

test.beforeEach(async ({ page }) => {
  await resetStub(page);
});

test('sync_AfterPairing_FirstSyncHasNoPositionAndIsGzipped_TheNextOneCarriesThePosition', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  const first = await state(page);
  expect(first.syncBodies[0]?.position).toBeUndefined();
  expect(first.syncBodies[0]?.limit).toBe(25);
  expect(first.syncEncodings[0]).toBe('gzip');

  await page.getByTestId('refresh').click();
  await synced(page, 2);
  await expect.poll(async () => (await state(page)).syncEncodings.length).toBeGreaterThanOrEqual(2);
  const second = await state(page);
  expect(second.syncBodies[1]?.position).toMatch(/^p\d+$/);
  expect(second.syncEncodings[1]).toBe('identity');
});

test('sync_AnswerThatLeavesNullFieldsOut_IsReadTheSame', async ({ page }) => {
  await control(page, { action: 'omitNulls', value: true });
  await pairByTyping(page);
  await synced(page);
  await page.getByTestId('refresh').click();
  await synced(page, 2);
  await expect(page.getByTestId('refresh')).toBeVisible();
  expect((await state(page)).syncBodies).toHaveLength(2);
  await control(page, { action: 'setOffline', value: true });
  await page.locator('.m-row').first().click();
  await expect(page.locator('.crow.pl').first()).toContainText('Synthetic case');
});

test('offline_ListAndCaseAreReadFromThePhone_WithTheOfflineMarkerAndTheOlderCasesNote', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  await expect(page.getByTestId('updated-text')).toContainText(/Updated/);
  await control(page, { action: 'setOffline', value: true });

  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('offline-indicator')).toBeVisible();

  await page.locator('.m-row').first().click();
  await expect(page.getByTestId('list-screen')).toBeVisible();
  await expect(page.locator('.crow.pl').first()).toContainText('Synthetic case');
  await expect(page.getByTestId('older-needs-connection')).toContainText('Older cases need a connection');

  await page.locator('.crow.pl a.title').first().click();
  await expect(page.getByTestId('case-title')).toContainText('Synthetic case');
  await expect(page.getByTestId('discussion')).toBeVisible();
  await expect(page.locator('.gtiles img').first()).toBeVisible();
});

test('offline_ACommentWrittenOffline_WaitsAndIsSentOnceWithItsOwnId', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  await control(page, { action: 'setOffline', value: true });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('offline-indicator')).toBeVisible();

  await page.locator('.m-row').first().click();
  await page.locator('.crow.pl a.title').first().click();
  await page.getByTestId('comment-box').locator('textarea').fill('Written without a connection');
  await page.getByTestId('comment-send').click();
  await expect(page.getByTestId('pending-comment')).toContainText('Written without a connection');
  await expect(page.getByTestId('pending-comment')).toHaveAttribute('data-status', 'waiting');
  expect((await stubLog(page)).filter((e) => e.method === 'POST' && e.path.endsWith('/comments'))).toHaveLength(0);

  await control(page, { action: 'setOffline', value: false });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('pending-comment')).toHaveCount(0);
  await expect(page.getByTestId('comment').filter({ hasText: 'Written without a connection' })).toBeVisible();
  await expect(page.getByTestId('offline-indicator')).toHaveCount(0);
  const after = await state(page);
  expect(after.commentIds).toHaveLength(1);
  expect(after.commentIds[0]).toMatch(/^[0-9a-f-]{36}$/);
});

test('sync_ServerChangesACase_TheCopyFollowsAtTheNextSync', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  await control(page, { action: 'touchCase', id: '0192c000-0000-7000-8000-000000000001', title: 'Changed on the server' });
  await page.getByTestId('refresh').click();
  await page.locator('.m-row').first().click();
  await expect(page.locator('.crow.pl').filter({ hasText: 'Changed on the server' })).toBeVisible();
});

test('sync_CaseLeavesTheVisibleList_IsDeletedFromThePhone', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  await control(page, { action: 'revokeCase', id: '0192c000-0000-7000-8000-000000000002' });
  await page.getByTestId('refresh').click();
  await synced(page, 2);
  await expect(page.getByTestId('refresh')).toBeVisible();
  await control(page, { action: 'setOffline', value: true });
  await page.locator('.m-row').first().click();
  await expect(page.locator('.crow.pl')).toHaveCount(1);
  await expect(page.locator('.crow.pl').first()).toContainText('Synthetic case: new');
});

test('lock_NoSyncForTheDebugTime_LocksTheCopyUntilASyncConfirmsTheDevice', async ({ page }) => {
  await page.clock.install();
  await pairByTyping(page);
  await synced(page);
  await page.getByTestId('open-settings').click();
  await page.getByTestId('debug-lock').fill('1');
  await page.getByTestId('debug-lock').dispatchEvent('change');
  await page.clock.fastForward('02:00');
  await expect(page.getByTestId('lock-screen')).toHaveAttribute('data-lock', 'sync');
  await expect(page.getByTestId('case-screen')).toHaveCount(0);

  await control(page, { action: 'setOffline', value: true });
  await page.getByTestId('lock-connect').click();
  await expect(page.getByTestId('lock-failed')).toBeVisible();
  await expect(page.getByTestId('lock-screen')).toBeVisible();

  await control(page, { action: 'setOffline', value: false });
  await page.getByTestId('lock-connect').click();
  await expect(page.getByTestId('lock-screen')).toHaveCount(0);
  await expect(page.getByTestId('settings-screen')).toBeVisible();
});

test('lock_DeviceRefused_LocksAndAConfirmedDeviceUnlocks', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  await control(page, { action: 'refuseAll', value: true });
  await askServer(page, 'refresh');
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'refused');
  await control(page, { action: 'refuseAll', value: false });
  await page.getByTestId('status-action').click();
  await expect(page.getByTestId('home-screen')).toBeVisible();
  await expect(page.getByTestId('lock-screen')).toHaveCount(0);
});

test('wipe_DeviceRemovedWhileOffline_ShowsRemovedAtTheNextContactAndPairingStartsClean', async ({ page }) => {
  await pairByTyping(page);
  await synced(page);
  await control(page, { action: 'setOffline', value: true });
  await control(page, { action: 'removeDevice' });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('offline-indicator')).toBeVisible();
  await control(page, { action: 'setOffline', value: false });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'removed');
  await page.getByTestId('status-action').click();
  await expect(page.getByTestId('pair-screen')).toBeVisible();
});

test('wipe_NoSyncForTheDebugTime_WarnsThenRemovesTheCopyAndShowsThePairingScreenWithTheReason', async ({ page }) => {
  await page.clock.install();
  await pairByTyping(page);
  await synced(page);
  await page.getByTestId('open-settings').click();
  await page.getByTestId('debug-wipe').fill('10');
  await page.getByTestId('debug-wipe').dispatchEvent('change');
  await page.getByTestId('debug-lock').fill('3');
  await page.getByTestId('debug-lock').dispatchEvent('change');
  await control(page, { action: 'setOffline', value: true });

  await page.clock.fastForward('04:00');
  await expect(page.getByTestId('lock-screen')).toHaveAttribute('data-lock', 'sync');
  await expect(page.getByTestId('lock-wipe-warning')).toContainText('removed in');

  await page.clock.fastForward('05:30');
  await expect(page.getByTestId('wipe-warning')).toContainText('Not connected for');
  await expect(page.getByTestId('lock-wipe-warning')).toContainText('unless you connect');

  await page.clock.fastForward('02:00');
  await expect(page.getByTestId('pair-screen')).toBeVisible();
  await expect(page.getByTestId('self-wipe-notice')).toContainText('not connected for 90 days');
  await expect(page.getByTestId('self-wipe-notice')).toContainText('Pair again to continue');
  await expect(page.getByTestId('self-wipe-notice')).not.toContainText('Unsent comments');

  await control(page, { action: 'setOffline', value: false });
  await resetStub(page);
  await page.getByTestId('pair-server').fill(stubUrl);
  await page.getByTestId('pair-code').fill(pairingCode);
  await page.getByTestId('pair-typed').click();
  await page.getByTestId('pair-confirm').click();
  await expect(page.getByTestId('pair-done')).toBeVisible();
  await page.getByTestId('pair-open').click();
  await expect(page.getByTestId('home-screen')).toBeVisible();
  await expect(page.getByTestId('self-wipe-notice')).toHaveCount(0);
});

test('wipe_ASyncInTheWarningWindow_RemovesTheWarningAndKeepsTheCopy', async ({ page }) => {
  await page.clock.install();
  await pairByTyping(page);
  await synced(page);
  await page.getByTestId('open-settings').click();
  await page.getByTestId('debug-wipe').fill('10');
  await page.getByTestId('debug-wipe').dispatchEvent('change');
  await page.clock.fastForward('09:00');
  await expect(page.getByTestId('wipe-warning')).toBeVisible();
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('wipe-warning')).toHaveCount(0);
  await page.clock.fastForward('02:00');
  await expect(page.getByTestId('settings-screen')).toBeVisible();
});
