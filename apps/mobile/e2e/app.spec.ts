import { execFileSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { askServer, backgroundAndReturn, control, pairByTyping, resetStub, stubLog, token, expect, test } from './helpers';

test.beforeEach(async ({ page }) => {
  await resetStub(page);
});

test('pairing_WrongCode_ShowsTheUniformMessage_AndNothingIsStored', async ({ page }) => {
  await page.goto('/#/pair');
  await page.getByTestId('pair-server').fill('http://127.0.0.1:5391');
  await page.getByTestId('pair-code').fill('ZZZZ9999');
  await page.getByTestId('pair-typed').click();
  await page.getByTestId('pair-confirm').click();
  await expect(page.getByTestId('pair-error')).toContainText('wrong, was used already or has expired');
  await expect(page.getByTestId('pair-screen')).toBeVisible();
});

test('pairing_BadInput_IsRefusedBeforeAnyRequest', async ({ page }) => {
  await page.goto('/#/pair');
  await page.getByTestId('pair-server').fill('ftp://example.test');
  await page.getByTestId('pair-code').fill('ABCD2345');
  await page.getByTestId('pair-typed').click();
  await expect(page.getByTestId('pair-error')).toBeVisible();
  await page.getByTestId('pair-server').fill('127.0.0.1:5391');
  await page.getByTestId('pair-code').fill('abc');
  await page.getByTestId('pair-typed').click();
  await expect(page.getByTestId('pair-error')).toContainText('8 letters and numbers');
  expect(await stubLog(page)).toEqual([]);
});

test('pairing_CameraNotAvailable_SaysSoAndTypingStillWorks', async ({ page }) => {
  await page.goto('/#/pair');
  await expect(page.getByTestId('pair-guide')).toContainText('My devices');
  await page.getByTestId('pair-scan').click();
  await expect(page.getByTestId('pair-error')).toBeVisible();
  await expect(page.getByTestId('pair-code')).toBeVisible();
});

test('token_IsNeverInWebViewStorageOrAnAddress', async ({ page }) => {
  await pairByTyping(page);
  await page.getByTestId('tile-new-cases').click();
  await expect(page.locator('.crow.pl').first()).toBeVisible();

  const stored = await page.evaluate(async () => {
    const dumps = [JSON.stringify({ ...localStorage }), JSON.stringify({ ...sessionStorage }), document.cookie, location.href];
    const databases = 'databases' in indexedDB ? await indexedDB.databases() : [];
    return { dumps, databases: databases.map((d) => d.name) };
  });
  expect(stored.dumps.join(' ')).not.toContain(token);
  expect(stored.databases).toEqual([]);
  expect((await stubLog(page)).every((entry) => !entry.path.includes(token) && !entry.query.includes(token))).toBe(true);
});

test('home_LiveEvent_ShowsABanner_AndRefetchesTheCounts', async ({ page }) => {
  await pairByTyping(page);
  await expect(page.getByTestId('count-new-cases')).toHaveText('1');
  await expect.poll(async () => ((await (await page.request.get('http://127.0.0.1:5391/__stub/state')).json()) as { streams: number }).streams).toBe(1);
  const before = (await stubLog(page)).filter((e) => e.path.endsWith('/counts')).length;

  await control(page, { action: 'emit', event: 'case-posted', data: { groupId: '0192b000-0000-7000-8000-0000000000a1', caseId: '0192c000-0000-7000-8000-000000000001' } });

  await expect(page.getByTestId('live-banner')).toContainText('New case in Synthetic group A');
  // The numbers are fetched again from the server (the one group's counts, or the whole snapshot when several things arrive together).
  await expect.poll(async () => (await stubLog(page)).filter((e) => e.path.endsWith('/counts')).length).toBeGreaterThan(before);
  await page.getByTestId('live-banner').getByRole('button').first().click();
  await expect(page.getByTestId('case-screen')).toBeVisible();
});

test('stream_Backgrounded_ClosesAndReturnOpensAgain', async ({ page }) => {
  await pairByTyping(page);
  const streams = async () => ((await (await page.request.get('http://127.0.0.1:5391/__stub/state')).json()) as { streams: number }).streams;
  await expect.poll(streams).toBe(1);

  await page.evaluate(() => {
    Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'hidden' });
    document.dispatchEvent(new Event('visibilitychange'));
  });
  await expect.poll(streams).toBe(0);

  await backgroundAndReturn(page);
  await expect.poll(streams).toBe(1);
});

test('stream_Answered429_IsNotRetriedImmediately', async ({ page }) => {
  await control(page, { action: 'streamStatus', value: 429 });
  await pairByTyping(page);
  await page.waitForTimeout(3500);
  const opens = (await stubLog(page)).filter((e) => e.path === '/api/notifications/stream').length;
  expect(opens).toBe(1);
});

test('status_DeviceRemoved_ShowsTheRemovedScreen_AndPairAgainLeadsToPairing', async ({ page }) => {
  await pairByTyping(page);
  await control(page, { action: 'removeDevice' });
  await askServer(page, 'tile-new-cases');
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'removed');
  await expect(page.getByTestId('status-text')).toContainText('password reset');
  await page.getByTestId('status-action').click();
  await expect(page.getByTestId('pair-screen')).toBeVisible();
});

test('status_DeviceExpired_ShowsTheExpiredScreen', async ({ page }) => {
  await pairByTyping(page);
  await control(page, { action: 'expireDevice' });
  await askServer(page, 'tile-new-comments');
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'expired');
});

test('status_ServerNeedsANewerApp_ShowsTheUpdateScreenOnReturn', async ({ page }) => {
  await pairByTyping(page);
  await control(page, { action: 'setMinimum', value: '9.0.0' });
  await backgroundAndReturn(page);
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'tooOld');
  await expect(page.getByTestId('status-text')).toContainText('9.0.0');
});

test('status_TermsRequired_ShowsTheTermsScreen', async ({ page }) => {
  await pairByTyping(page);
  await control(page, { action: 'setTerms', value: true });
  await askServer(page, 'tile-new-cases');
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'terms');
  await control(page, { action: 'setTerms', value: false });
  await page.getByTestId('status-action').click();
  await expect(page.getByTestId('home-screen')).toBeVisible();
});

// With the copy on the phone an unreachable server is no reason to stop (MOB3): the app stays, marks itself offline and recovers at the next contact. The
// "No connection" screen is for a phone with nothing stored (the first start), which the stand-in cannot make after pairing.
test('status_ServerUnreachableWithACopy_StaysUsableMarkedOffline_AndRecovers', async ({ page }) => {
  await pairByTyping(page);
  await expect(page.getByTestId('updated-text')).toContainText('Updated');
  await control(page, { action: 'setOffline', value: true });
  await backgroundAndReturn(page);
  await expect(page.getByTestId('offline-indicator')).toBeVisible();
  await expect(page.getByTestId('home-screen')).toBeVisible();
  await expect(page.getByTestId('status-screen')).toHaveCount(0);
  await control(page, { action: 'setOffline', value: false });
  await page.getByTestId('refresh').click();
  await expect(page.getByTestId('offline-indicator')).toHaveCount(0);
});

test('unpair_ServerUnreachable_OffersToRemoveFromThisPhoneOnly', async ({ page }) => {
  await pairByTyping(page);
  await page.getByTestId('open-settings').click();
  await control(page, { action: 'setOffline', value: true });
  await page.getByTestId('unpair').click();
  await page.getByTestId('unpair-confirm').click();
  await expect(page.getByTestId('unpair-unreachable')).toBeVisible();
  await page.getByTestId('unpair-local').click();
  await expect(page.getByTestId('pair-screen')).toBeVisible();
});

test('case_NoLinkOrCardThatCouldCarryNoHeader', async ({ page }) => {
  await pairByTyping(page);
  await page.getByTestId('tile-new-cases').click();
  await page.locator('.crow.pl a.title').first().click();
  await expect(page.getByTestId('case-title')).toBeVisible();
  await expect(page.locator('a[href*="/api/"]')).toHaveCount(0);
  await expect(page.getByTestId('person-name')).toHaveCount(0);
});

test('viewer_SwipeLeft_ShowsTheNextImage', async ({ page }) => {
  await pairByTyping(page);
  await page.goto('/#/cases/0192c000-0000-7000-8000-000000000001/images/0192d000-0000-7000-8000-000000000001');
  await expect(page.getByTestId('image-position')).toContainText('1');
  await page.evaluate(() => {
    const target = document.querySelector('[data-testid="case-screen"]') as HTMLElement;
    const touch = (type: string, x: number) => {
      const t = new Touch({ identifier: 1, target, clientX: x, clientY: 300 });
      target.dispatchEvent(new TouchEvent(type, { bubbles: true, touches: type === 'touchend' ? [] : [t], changedTouches: [t] }));
    };
    touch('touchstart', 300);
    touch('touchend', 120);
  });
  await expect(page.getByTestId('image-position')).toContainText('2');
});

// A pyramid TIFF is read by byte range from /api/files/{id}; needs the libvips command line (vips) to make a small one, and is skipped without it.
test('viewer_PyramidTiff_IsReadByRange_EveryRequestCarriesTheHeader', async ({ page }) => {
  const folder = mkdtempSync(join(tmpdir(), 'ipath-tiff-'));
  try {
    const base = join(folder, 'base.v');
    const pyramid = join(folder, 'pyramid.tif');
    try {
      execFileSync('vips', ['gaussnoise', base, '2048', '2048', '--mean', '128', '--sigma', '40']);
      execFileSync('vips', ['tiffsave', base, pyramid, '--tile', '--pyramid', '--compression', 'jpeg', '--tile-width', '256', '--tile-height', '256']);
    } catch {
      test.skip(true, 'vips is not installed');
    }

    await control(page, { action: 'tiff', value: pyramid });
    await pairByTyping(page);
    await page.goto('/#/cases/0192c000-0000-7000-8000-000000000001/images/0192d000-0000-7000-8000-000000000004');
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');

    const reads = (await stubLog(page)).filter((e) => e.path === '/api/files/0192d000-0000-7000-8000-000000000004');
    expect(reads.length).toBeGreaterThan(2);
    expect(reads.every((e) => e.range !== null)).toBe(true);
    expect(reads.every((e) => e.authorization === `Bearer ${token}`)).toBe(true);
    expect(reads.every((e) => !e.query.includes(token))).toBe(true);
  } finally {
    rmSync(folder, { recursive: true, force: true });
  }
});

test('status_AccountRefused_KeepsThePairing_TryAgainRecovers_RemoveFromPhoneLeaves', async ({ page }) => {
  await pairByTyping(page);
  await control(page, { action: 'refuseAll', value: true });
  await askServer(page, 'tile-new-cases');
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'refused');
  await control(page, { action: 'refuseAll', value: false });
  await page.getByTestId('status-action').click();
  await expect(page.getByTestId('home-screen')).toBeVisible();

  await control(page, { action: 'refuseAll', value: true });
  await askServer(page, 'tile-new-comments');
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'refused');
  await page.getByTestId('status-remove').click();
  await expect(page.getByTestId('pair-screen')).toBeVisible();
});

test('status_TermsAndTooOld_OfferRemoveFromThisPhone_AndTheServerIsToldWhenReachable', async ({ page }) => {
  await pairByTyping(page);
  await control(page, { action: 'setTerms', value: true });
  await askServer(page, 'tile-new-cases');
  await expect(page.getByTestId('status-screen')).toHaveAttribute('data-kind', 'terms');
  await page.getByTestId('status-remove').click();
  await expect(page.getByTestId('pair-screen')).toBeVisible();
  expect((await stubLog(page)).some((e) => e.method === 'DELETE' && e.path === '/api/devices/self')).toBe(true);
});

test('notices_SettingsEntry_OpensTheLicencesWithSqlCipher_AndBackReturnsToSettings', async ({ page }) => {
  await pairByTyping(page);
  await page.getByTestId('open-settings').click();
  await expect(page.getByTestId('settings-screen')).toBeVisible();
  await page.getByTestId('open-notices').click();
  await expect(page.getByTestId('notices-screen')).toBeVisible();
  await expect(page.getByTestId('notices-text')).toContainText('SQLCipher');
  // It opens at the top, not where the settings entry was.
  await expect(page.locator('[data-testid="notices-screen"] h1')).toBeInViewport();
  // The text wraps: nothing scrolls sideways at the phone's width.
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  await page.getByTestId('back').click();
  await expect(page.getByTestId('settings-screen')).toBeVisible();
});
