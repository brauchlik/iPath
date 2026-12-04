import { expect, type Browser, type Page } from '@playwright/test';
import { createConfirmedUser, seededAdmin, signInThroughUi } from './helpers';

// D1 flows: fresh synthetic members of the default community (registered, confirmed, granted by the seeded admin), so a
// test never meets opinions or comments of another test or browser. Every id comes from an API answer.

export interface Member {
  page: Page;
  userId: string;
  userName: string;
}

export async function adminPage(browser: Browser): Promise<Page> {
  const page = await (await browser.newContext({ locale: 'en-GB' })).newPage();
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  return page;
}

// The seeded admin grants the new account's pending application; then it signs in in its own context.
export async function newMember(browser: Browser, admin: Page, tag: string): Promise<Member> {
  const context = await browser.newContext({ locale: 'en-GB' });
  const page = await context.newPage();
  const user = await createConfirmedUser(page, tag);
  const userId = await admin.evaluate(async (userName) => {
    const registration = (await (await fetch('/api/registration')).json()) as { id: string };
    const applications = (await (await fetch(`/api/communities/${registration.id}/applications`)).json()) as { id: string; userId: string; userName: string }[];
    const application = applications.find((a) => a.userName === userName);
    if (!application) throw new Error('no application');
    const granted = await fetch(`/api/communities/${registration.id}/applications/${application.id}/grant`, { method: 'POST' });
    if (!granted.ok) throw new Error(`grant answered ${granted.status}`);
    return application.userId;
  }, user.userName);
  await page.goto('/login');
  await signInThroughUi(page, user.email, user.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  return { page, userId, userName: user.userName };
}

interface Group { id: string; membershipMode: string }
interface Item { id: string; state: string }
interface Details { id: string; blindOpinions: boolean; groupId: string }

// The seeded case with blind opinions, and a normal published case of the same (Inherit) group, as the API lists them.
export async function sampleCases(page: Page): Promise<{ blindCaseId: string; normalCaseId: string; groupId: string }> {
  return page.evaluate(async () => {
    const groups = (await (await fetch('/api/groups')).json()) as Group[];
    for (const group of groups.filter((g) => g.membershipMode === 'Inherit')) {
      const items = ((await (await fetch(`/api/groups/${group.id}/cases?pageSize=100`)).json()) as { items: Item[] }).items;
      let blind: string | null = null;
      let normal: string | null = null;
      for (const item of items.filter((c) => c.state === 'Published')) {
        const details = (await (await fetch(`/api/cases/${item.id}`)).json()) as Details;
        if (details.blindOpinions) blind ??= details.id;
        else normal ??= details.id;
      }
      if (blind && normal) return { blindCaseId: blind, normalCaseId: normal, groupId: group.id };
    }
    throw new Error('no group with a blind and a normal published case');
  });
}

// The toast of a live notification covers the header and takes clicks; every other spec of the run publishes cases, so a member of the
// default community gets one all the time. For tests that click near the top of the page and do not look at the toast.
export async function muteToasts(page: Page): Promise<void> {
  await page.context().addInitScript(() => {
    const mute = () => document.head.appendChild(Object.assign(document.createElement('style'), { textContent: '[data-testid="notification-toast"] { display: none !important; }' }));
    if (document.head) mute();
    else document.addEventListener('DOMContentLoaded', mute);
  });
  await page.reload();
}

// A group of the test's own in the default community (Inherit: every member of the community is a member). A test that changes group
// settings uses one of these, never the seeded group that the other specs of the same run read and write concurrently.
export async function newGroup(admin: Page, name: string): Promise<string> {
  return admin.evaluate(async (name) => {
    const registration = (await (await fetch('/api/registration')).json()) as { id: string };
    const response = await fetch(`/api/communities/${registration.id}/groups`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name, membershipMode: 'Inherit' }),
    });
    if (!response.ok) throw new Error(`group answered ${response.status}`);
    return ((await response.json()) as { id: string }).id;
  }, name);
}

// A published case of the member's own, made through the API from the member's page.
export async function ownPublishedCase(page: Page, groupId: string, title: string): Promise<string> {
  return page.evaluate(async ({ groupId, title }) => {
    const send = (method: string, path: string, body: unknown) =>
      fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    const started = (await (await send('POST', `/api/groups/${groupId}/cases`, { title })).json()) as { id: string; version: number };
    const published = await send('POST', `/api/cases/${started.id}/publish`, { version: started.version });
    if (!published.ok) throw new Error(`publish answered ${published.status}`);
    return started.id;
  }, { groupId, title });
}

export async function banThroughApi(admin: Page, userId: string) {
  const status = await admin.evaluate(async (id) => (await fetch(`/api/admin/users/${id}/ban`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}',
  })).status, userId);
  expect(status).toBe(204);
}

export async function postOpinion(page: Page, caseId: string, text: string) {
  await page.goto(`/cases/${caseId}`);
  const discussion = page.getByTestId('discussion');
  await discussion.getByLabel('Your opinion').fill(text);
  await discussion.getByRole('button', { name: 'Send' }).click();
  await expect(discussion.getByTestId('comment').filter({ hasText: text })).toBeVisible();
}
