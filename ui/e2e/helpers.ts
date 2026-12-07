import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, type Page } from '@playwright/test';
import { e2e } from './ports.mjs';

// WIZ3: the case wizard from its first page to the last, through the body site page (skipped; no questionnaire matches without a site).
export async function wizardToImages(page: Page) {
  await page.getByTestId('wizard-next').click();
  await expect(page.getByTestId('wizard-site')).toBeVisible();
  await page.getByTestId('wizard-next').click();
  await expect(page.getByTestId('wizard-images')).toBeVisible();
}

// Synthetic people only: example.com addresses and made-up names.
export function syntheticUser(tag: string) {
  const id = `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 7)}`;
  return {
    firstName: 'Anna',
    familyName: 'Keller',
    email: `anna.keller.${tag}.${id}@example.com`,
    userName: `anna-${tag}-${id}`.slice(0, 50),
    password: 'Pathology-Slide-7',
  };
}

// The seeded admin's login comes from the same file seed-dev reads.
export function seededAdmin(): { email: string; password: string } {
  const path = join(import.meta.dirname, '..', '..', 'src', 'iPath.Api', 'appsettings.Development.json');
  const admin = JSON.parse(readFileSync(path, 'utf8')).Seed.Admin;
  return { email: admin.Email, password: admin.Password };
}

// seed-dev's member (api-for-ui.md §7.6): dev-member at the admin's mail domain, with the admin's password.
export function seededMember(): { email: string; password: string } {
  const admin = seededAdmin();
  return { email: `dev-member@${admin.email.split('@')[1]}`, password: admin.password };
}

// seed-dev --legacy-users (run-api.mjs): imported accounts with the weak legacy password "simple1"; each flow that
// takes one over needs its own number. The user name has the shape of an address, as many legacy names do.
export function legacyUser(number: number) {
  return {
    email: `legacy-${number}@legacy.localhost`,
    userName: `legacy.${number}@old-ipath.localhost`,
    password: 'simple1',
  };
}

interface MailpitSummary {
  ID: string;
}

// Waits (bounded) for the confirm mail to the address and returns the link in it, exactly as the mail has it.
export async function confirmLinkFromMailpit(email: string): Promise<string> {
  let link: string | undefined;
  await expect
    .poll(
      async () => {
        const search = await fetch(`${e2e.mailpitUrl}/api/v1/search?query=${encodeURIComponent(`to:"${email}"`)}`);
        const messages = ((await search.json()) as { messages: MailpitSummary[] }).messages ?? [];
        for (const message of messages) {
          const body = (await (await fetch(`${e2e.mailpitUrl}/api/v1/message/${message.ID}`)).json()) as { Text: string; HTML: string };
          const match = `${body.Text}\n${body.HTML}`.match(/https?:\/\/[^\s"'<>]+\/account\/confirm-email#[^\s"'<>]+/);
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

export async function registerThroughUi(page: Page, user: ReturnType<typeof syntheticUser>) {
  await page.getByLabel('First name').fill(user.firstName);
  await page.getByLabel('Family name').fill(user.familyName);
  await page.getByLabel('Email').fill(user.email);
  await page.getByLabel('User name').fill(user.userName);
  await page.getByLabel('Password', { exact: true }).fill(user.password);
  await page.getByLabel('Confirm password').fill(user.password);
  await page.getByLabel('I accept the terms of use and the community rules').check();
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page).toHaveURL(/\/account\/check-mail$/);
}

export async function signInThroughUi(page: Page, email: string, password: string) {
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

// A registered, confirmed account with a pending application to the default community, made through the API from the
// page (same origin, so the Origin check passes) and the link in the mail. Leaves the page signed out.
export async function createConfirmedUser(page: Page, tag: string) {
  const user = syntheticUser(tag);
  await page.goto('/');
  const registered = await page.evaluate(async (u) => {
    const registration = (await (await fetch('/api/registration')).json()) as {
      generalTerms: { version: number } | null;
      communityTerms: { version: number } | null;
    };
    const response = await fetch('/api/account/register', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        ...u,
        generalTermsVersion: registration.generalTerms?.version ?? null,
        communityTermsVersion: registration.communityTerms?.version ?? null,
      }),
    });
    return response.status;
  }, user);
  expect(registered).toBe(202);

  const fragment = new URLSearchParams(new URL(await confirmLinkFromMailpit(user.email)).hash.slice(1));
  const confirmed = await page.evaluate(async (body) => {
    const response = await fetch('/api/account/confirm-email', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
    return response.status;
  }, { userId: fragment.get('userId'), token: fragment.get('token') });
  expect(confirmed).toBe(204);
  return user;
}

export function visibleLanguageSelect(page: Page) {
  return page.getByTestId('language').filter({ visible: true });
}

// R1b, endpoint retired: the single-member group routes (add, remove, moderator assign) are gone. A scene puts new people into a group through
// the Save of the member grid, as the admin's page: every row is a new one (no row before), so the state loaded is "none".
export async function saveGroupRows(admin: Page, groupId: string, rows: { userId: string; role: 'Member' | 'Moderator' }[]): Promise<void> {
  const status = await admin.evaluate(async ({ groupId, rows }) => (await fetch(`/api/groups/${groupId}/member-rows`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ items: rows.map((row) => ({ userId: row.userId, role: row.role, consultant: false, expectedRole: null, expectedConsultant: false })) }),
  })).status, { groupId, rows });
  expect(status).toBe(204);
}
