import { createHmac } from 'node:crypto';
import { expect, type Page } from '@playwright/test';
import { seededAdmin } from './helpers';

// REVIEW2: the sensitive admin forms (ADMIN2FA2) open only for an admin with two-factor on. A spec that needs one switches it on for the seeded admin through
// the profile page, with a code computed from the key the page shows (RFC 6238, SHA-1, 6 digits, 30 s). The admin's session is verified by the set-up itself.
const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';

function base32(text: string): Buffer {
  const bits = [...text.replace(/[=\s]/g, '').toUpperCase()].map((c) => alphabet.indexOf(c).toString(2).padStart(5, '0')).join('');
  return Buffer.from(bits.match(/.{8}/g)?.map((b) => parseInt(b, 2)) ?? []);
}

export function totp(secret: string, now = Date.now()): string {
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(now / 30_000)));
  const hash = createHmac('sha1', base32(secret)).update(counter).digest();
  const offset = hash[19]! & 15;
  const value = ((hash[offset]! & 0x7f) << 24) | (hash[offset + 1]! << 16) | (hash[offset + 2]! << 8) | hash[offset + 3]!;
  return String(value % 1_000_000).padStart(6, '0');
}

export async function enableTwoFactor(page: Page): Promise<void> {
  await page.goto('/account/security');
  await page.getByTestId('tfa-setup').click();
  await page.getByLabel('Password').fill(seededAdmin().password);
  await page.getByTestId('tfa-continue').click();
  const secret = (await page.getByTestId('tfa-secret').textContent())?.trim() ?? '';
  await page.getByTestId('tfa-first-code').fill(totp(secret));
  await page.getByTestId('tfa-confirm').click();
  await expect(page.getByTestId('tfa-codes')).toBeVisible();
  await page.getByTestId('tfa-codes-done').click();
}
