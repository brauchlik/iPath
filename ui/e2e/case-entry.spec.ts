import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { crc32, deflateSync } from 'node:zlib';
import { expect, test, type Browser, type Page } from '@playwright/test';
import { createConfirmedUser, saveGroupRows, seededAdmin, seededMember, signInThroughUi, wizardToImages } from './helpers';
import { e2e } from './ports.mjs';

// CE1: the wizard "Simple", drafts in the list, and the case page's Edit and Add images. Driven by API answers only
// (group, case and image ids from responses); the seed only guarantees an Own group with dev-member in it.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });

interface Group { id: string; name: string; membershipMode: 'Own' | 'Inherit'; access: { isMember: boolean } }
interface Image { id: string; originalFileName: string }
interface Details { id: string; title: string; state: string; coverImageId: string | null; images: Image[]; can: Record<string, boolean> }

// A synthetic image: a solid colour field as a PNG, made here (no file from anywhere else).
function solidPng(width: number, height: number, [r, g, b]: [number, number, number]): Buffer {
  const chunk = (type: string, data: Buffer) => {
    const length = Buffer.alloc(4);
    length.writeUInt32BE(data.length);
    const body = Buffer.concat([Buffer.from(type, 'ascii'), data]);
    const crc = Buffer.alloc(4);
    crc.writeUInt32BE(crc32(body));
    return Buffer.concat([length, body, crc]);
  };
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header[8] = 8;
  header[9] = 2;
  const row = Buffer.concat([Buffer.from([0]), Buffer.from(Array.from({ length: width }, () => [r, g, b]).flat())]);
  const pixels = deflateSync(Buffer.concat(Array.from({ length: height }, () => row)));
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', header), chunk('IDAT', pixels), chunk('IEND', Buffer.alloc(0))]);
}

const api = <T>(page: Page, path: string, method = 'GET', body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, {
      method: m,
      headers: b === undefined ? {} : { 'Content-Type': 'application/json' },
      body: b === undefined ? undefined : JSON.stringify(b),
    });
    const type = response.headers.get('Content-Type') ?? '';
    return { status: response.status, body: type.includes('json') ? await response.json() : null };
  }, { p: path, m: method, b: body }) as Promise<{ status: number; body: T }>;

async function signedInPage(browser: Browser, account: { email: string; password: string }) {
  const context = await browser.newContext({ baseURL: e2e.uiUrl, locale: 'en-GB', viewport: { width: 1280, height: 800 } });
  const page = await context.newPage();
  await page.goto('/login');
  await signInThroughUi(page, account.email, account.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
  return page;
}

// The Own group dev-member belongs to, from the API.
async function memberGroup(page: Page): Promise<Group> {
  const groups = (await api<Group[]>(page, '/api/groups')).body;
  const group = groups.find((g) => g.membershipMode === 'Own' && g.access.isMember);
  if (!group) throw new Error('dev-member is in no Own group');
  return group;
}

test('a member enters a case: draft after page 1, continue, two images, second as cover, publish; another member sees it, an outsider does not', async ({ browser, page }) => {
  test.setTimeout(120_000);
  const other = await createConfirmedUser(page, 'ce1other');
  const outsider = await createConfirmedUser(page, 'ce1out');
  const sender = await signedInPage(browser, seededMember());
  const group = await memberGroup(sender);

  // The other member joins the group: added by the community admin, with the id the API gives.
  const otherPage = await signedInPage(browser, other);
  const otherId = (await api<{ account: { id: string } }>(otherPage, '/api/account/me')).body.account.id;
  const admin = await signedInPage(browser, seededAdmin());
  await saveGroupRows(admin, group.id, [{ userId: otherId, role: 'Member' }]);

  // Page 1, then leave: the draft exists and sits on top of the list, for the sender only.
  const title = `CE1 wizard case ${Date.now().toString(36)}`;
  await sender.goto(`/groups/${group.id}`);
  await sender.getByTestId('block-actions').getByRole('button', { name: 'New case' }).click();
  await expect(sender).toHaveURL(new RegExp(`/groups/${group.id}/new$`));
  await sender.getByLabel('Accession no.').fill('E2E-1');
  await sender.getByLabel('Title', { exact: true }).fill(title);
  await sender.getByRole('button', { name: 'Biopsy' }).click();
  await expect(sender.getByRole('button', { name: 'Biopsy' })).toHaveAttribute('aria-pressed', 'true');
  await sender.getByLabel('Clinical information and your question').fill('Synthetic text for the end-to-end test.');
  await wizardToImages(sender);
  await expect(sender.getByTestId('wizard-images')).toBeVisible();
  await expect(sender).toHaveURL(/\/cases\/[0-9a-f-]+\/wizard$/);
  const caseId = /\/cases\/([0-9a-f-]+)\/wizard$/.exec(sender.url())?.[1] as string;
  await expect(sender.getByText('Draft saved', { exact: true })).toBeVisible();
  await sender.getByRole('button', { name: 'Close (the draft stays)' }).click();

  await expect(sender).toHaveURL(new RegExp(`/groups/${group.id}$`));
  await expect(sender.getByTestId('draft-notice')).toContainText('Draft saved');
  // A draft is not in the group's list; it is on the sender's own page "My drafts & unpublished".
  await expect(sender.getByTestId('case-list').locator(`li[data-case="${caseId}"]`)).toHaveCount(0);
  await sender.getByTestId('nav-drafts').click();
  const row = sender.getByTestId('drafts-list').locator(`li[data-case="${caseId}"]`);
  await expect(row.getByTestId('icon-draft')).toBeVisible();
  expect((await api(otherPage, `/api/cases/${caseId}`)).status).toBe(404);

  // Continue the draft from the list, upload two images, make the second the cover (keyboard way: move it earlier).
  await row.getByRole('link', { name: title }).click();
  await expect(sender).toHaveURL(new RegExp(`/cases/${caseId}/wizard$`));
  await expect(sender.getByLabel('Title', { exact: true })).toHaveValue(title);
  await wizardToImages(sender);
  await sender.getByTestId('photos-input').setInputFiles([
    { name: 'first.png', mimeType: 'image/png', buffer: solidPng(64, 48, [59, 95, 142]) },
    { name: 'second.png', mimeType: 'image/png', buffer: solidPng(48, 64, [142, 59, 95]) },
  ]);
  const items = sender.getByTestId('upload-item');
  await expect(items).toHaveCount(2);
  await expect(items.locator('progress')).toHaveCount(0, { timeout: 20_000 });
  const ordered = async () => (await api<Details>(sender, `/api/cases/${caseId}`)).body.images.map((i) => i.originalFileName);
  const uploaded = await ordered();
  expect([...uploaded].sort()).toEqual(['first.png', 'second.png']);
  const later = uploaded[1] as string;
  await items.nth(1).focus();
  await sender.keyboard.press('Space');
  await sender.keyboard.press('ArrowLeft');
  await sender.keyboard.press('Space');
  await expect(items.first()).toContainText('Cover');
  await expect(items.first()).toContainText(later);
  await expect.poll(ordered).toEqual([later, uploaded[0]]);
  const details = (await api<Details>(sender, `/api/cases/${caseId}`)).body;
  expect(details.coverImageId).toBe(details.images.find((i) => i.originalFileName === later)?.id);

  await expect(sender.getByTestId('who')).toContainText(group.name);
  await sender.getByRole('button', { name: 'Publish' }).click();
  await expect(sender).toHaveURL(new RegExp(`/cases/${caseId}$`));
  await expect(sender.getByRole('heading', { level: 1, name: title })).toBeVisible();

  // Another member sees it, without the editor's actions; someone outside the group gets "page not found".
  await otherPage.goto(`/cases/${caseId}`);
  await expect(otherPage.getByRole('heading', { level: 1, name: title })).toBeVisible();
  await expect(otherPage.getByTestId('block-actions').getByRole('button', { name: 'Edit' })).toHaveCount(0);
  await expect(otherPage.getByTestId('block-actions').getByRole('button', { name: 'Add images' })).toHaveCount(0);
  const outsiderPage = await signedInPage(browser, outsider);
  await outsiderPage.goto(`/cases/${caseId}`);
  await expect(outsiderPage.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();

  // The case page's actions: Edit in place, then Add images.
  const actions = sender.getByTestId('block-actions');
  await actions.getByRole('button', { name: 'Edit' }).click();
  await sender.getByLabel('Title', { exact: true }).fill(`${title} (edited)`);
  await sender.getByRole('button', { name: 'Save' }).click();
  await expect(sender.getByRole('heading', { level: 1, name: `${title} (edited)` })).toBeVisible();

  await actions.getByRole('button', { name: 'Add images' }).click();
  await expect(sender.getByTestId('add-images').getByTestId('upload-item')).toHaveCount(2);
  await sender.getByTestId('add-images').getByTestId('photos-input').setInputFiles([
    { name: 'third.png', mimeType: 'image/png', buffer: solidPng(40, 40, [95, 142, 59]) },
  ]);
  await expect(sender.getByTestId('add-images').locator('progress')).toHaveCount(0, { timeout: 20_000 });
  await sender.getByRole('button', { name: 'Done' }).click();
  await expect(sender.getByTestId('gallery').locator('.gtiles .th')).toHaveCount(3);
  expect((await api<Details>(otherPage, `/api/cases/${caseId}`)).body.images.map((i) => i.originalFileName)).toEqual([later, uploaded[0], 'third.png']);

  for (const p of [sender, otherPage, admin, outsiderPage]) {
    await p.context().close();
  }
});

test('discard: the confirmation names what goes, and the draft is gone', async ({ browser }) => {
  const sender = await signedInPage(browser, seededMember());
  const group = await memberGroup(sender);
  await sender.goto(`/groups/${group.id}/new`);
  await sender.getByLabel('Title', { exact: true }).fill('CE1 draft to discard');
  await sender.getByLabel('Clinical information and your question').fill('Text that goes.');
  await wizardToImages(sender);
  await sender.waitForURL(/\/wizard$/);
  const caseId = /\/cases\/([0-9a-f-]+)\/wizard$/.exec(sender.url())?.[1] as string;

  await sender.getByRole('button', { name: 'Discard' }).click();
  const dialog = sender.getByRole('dialog', { name: 'Discard this draft?' });
  await expect(dialog).toContainText('the text');
  await dialog.getByRole('button', { name: 'Discard' }).click();

  await expect(sender).toHaveURL(new RegExp(`/groups/${group.id}$`));
  expect((await api(sender, `/api/cases/${caseId}`)).status).toBe(404);
  await sender.context().close();
});

// Screenshots for the maintainer's layout review (synthetic): both wizard steps, the draft row, the case page with its actions.
// Run with IPATH_SCREENS_DIR set: npx playwright test case-entry --project=chromium
test('screens: case entry', async ({ browser }) => {
  const dir = process.env.IPATH_SCREENS_DIR;
  test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
  test.setTimeout(5 * 60_000);
  mkdirSync(dir as string, { recursive: true });
  const sender = await signedInPage(browser, seededMember());
  const group = await memberGroup(sender);
  const created = await api<{ id: string }>(sender, `/api/groups/${group.id}/cases`, 'POST', {
    title: 'Cervical lymph node, 34 y, m', accessionNo: 'S-26-0417', caseType: 'biopsy', description: 'Synthetic: enlarged node for 3 months.',
  });
  const caseId = created.body.id;
  const shots: [string, string, () => Promise<void>][] = [
    ['ce1-01-wizard-case', `/cases/${caseId}/wizard`, async () => {
      await expect(sender.getByLabel('Title', { exact: true })).toHaveValue('Cervical lymph node, 34 y, m');
    }],
    ['ce1-02-wizard-images', `/cases/${caseId}/wizard`, async () => {
      await wizardToImages(sender);
      const input = sender.getByTestId('photos-input');
      if ((await sender.getByTestId('upload-item').count()) === 0) {
        await input.setInputFiles([
          { name: 'overview.png', mimeType: 'image/png', buffer: solidPng(320, 240, [59, 95, 142]) },
          { name: 'detail.png', mimeType: 'image/png', buffer: solidPng(240, 320, [142, 59, 95]) },
        ]);
      }
      await expect(sender.getByTestId('uploader').locator('progress')).toHaveCount(0, { timeout: 20_000 });
    }],
    ['ce1-03-draft-row', '/drafts', async () => {
      await expect(sender.getByTestId('drafts-list').locator('li').first()).toContainText('Draft');
    }],
  ];
  for (const [name, path, prepare] of shots) {
    for (const scheme of ['light', 'dark'] as const) {
      for (const width of [390, 1280]) {
        await sender.emulateMedia({ colorScheme: scheme });
        await sender.setViewportSize({ width, height: width === 390 ? 844 : 800 });
        await sender.goto(path);
        await prepare();
        await sender.screenshot({ path: join(dir as string, `${name}-${width}-${scheme}.png`), fullPage: true });
      }
    }
  }

  const version = (await api<{ version: number }>(sender, `/api/cases/${caseId}`)).body.version;
  expect((await api(sender, `/api/cases/${caseId}/publish`, 'POST', { version })).status).toBe(200);
  for (const scheme of ['light', 'dark'] as const) {
    for (const width of [390, 1280]) {
      await sender.emulateMedia({ colorScheme: scheme });
      await sender.setViewportSize({ width, height: width === 390 ? 844 : 800 });
      await sender.goto(`/cases/${caseId}`);
      await expect(sender.getByTestId('block-actions')).toBeVisible();
      await sender.screenshot({ path: join(dir as string, `ce1-04-case-actions-${width}-${scheme}.png`), fullPage: true });
      await sender.getByTestId('block-actions').getByRole('button', { name: 'Edit' }).click();
      await sender.screenshot({ path: join(dir as string, `ce1-05-case-edit-${width}-${scheme}.png`), fullPage: true });
    }
  }

  await sender.context().close();
});
