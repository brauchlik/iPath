import { createRequire } from 'node:module';
import type { Page } from '@playwright/test';

// @playwright/test is CommonJS and this folder is ES modules (Node runs the specs natively): named imports do not work, so it is required.
export const { test, expect } = createRequire(import.meta.url)('@playwright/test') as typeof import('@playwright/test');
// The same values as e2e/stub.mjs (a plain node script that cannot share a module with these specs).
export const pairingCode = 'ABCD2345';
export const token = 'ipd_stubtoken_0123456789abcdefghijklmnopqrstuvwx';
export const stubUrl = 'http://127.0.0.1:5391';

export interface LoggedRequest {
  method: string;
  path: string;
  query: string;
  authorization: string | null;
  origin: string | null;
  cookie: string;
  range: string | null;
  unmatched?: boolean;
  // The stand-in's rule that failed or delayed this request (`fail 502`, `delay 1500`, `hold`).
  rule?: string;
}

export async function control(page: Page, body: Record<string, unknown>): Promise<void> {
  const response = await page.request.post(`${stubUrl}/__stub/control`, { data: body });
  expect(response.ok()).toBe(true);
}

export const stubLog = async (page: Page): Promise<LoggedRequest[]> => (await page.request.get(`${stubUrl}/__stub/log`)).json();

export const stubState = async (page: Page): Promise<Record<string, unknown>> => (await page.request.get(`${stubUrl}/__stub/state`)).json();

// Every request and console line of a page, to check where requests went and that nothing logged the token.
export function watchPage(page: Page): { requests: string[]; console: string[] } {
  const seen = { requests: [] as string[], console: [] as string[] };
  page.on('request', (request) => seen.requests.push(request.url()));
  page.on('console', (message) => seen.console.push(message.text()));
  page.on('pageerror', (error) => seen.console.push(String(error)));
  return seen;
}

export async function resetStub(page: Page): Promise<void> {
  await control(page, { action: 'reset' });
}

// Types the address and the code (the camera is not available in a test browser) and goes through the confirmation to the home screen.
export async function pairByTyping(page: Page): Promise<void> {
  await page.goto('/#/pair');
  await expect(page.getByTestId('pair-screen')).toBeVisible();
  await page.getByTestId('pair-server').fill(stubUrl);
  await page.getByTestId('pair-code').fill(pairingCode);
  await page.getByTestId('pair-typed').click();
  await expect(page.getByTestId('pair-confirm-server')).toHaveText(stubUrl);
  await page.getByTestId('pair-confirm').click();
  await expect(page.getByTestId('pair-done')).toContainText('Test Person');
  await page.getByTestId('pair-open').click();
  await expect(page.getByTestId('home-screen')).toBeVisible();
  // The sync that starts with the app is done: a test that changes the server right after pairing would otherwise race with it.
  await expect(page.getByTestId('updated-text')).toContainText('Updated');
}

// Clicks a tile (or the refresh button) so that the app asks the server after the test changed it. On a loaded machine the app can notice the change
// first (a background request gets the refusal), and the status screen has then replaced the tile: the test checks the status screen next either way.
export async function askServer(page: Page, testId: string): Promise<void> {
  if (await page.getByTestId('status-screen').count() > 0) return;
  await page.getByTestId(testId).click({ timeout: 3000 }).catch(() => undefined);
}

// The app was put in the background and brought back (what the phone does when the person switches away and returns).
export async function backgroundAndReturn(page: Page): Promise<void> {
  await page.evaluate(() => {
    const set = (value: DocumentVisibilityState) => {
      Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => value });
      document.dispatchEvent(new Event('visibilitychange'));
    };
    set('hidden');
    set('visible');
  });
}
