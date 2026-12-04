import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';
import { saveGroupRows } from './helpers';

// Case list P2 screenshots for the design review, not a test: runs only with IPATH_SCREENS_DIR set (a folder outside the
// repo). The group is synthetic and has many cases, so paging shows; one person sends, one reads, one moderates.
// npx playwright test screens-cl-p2 --project=chromium   (with IPATH_SCREENS_DIR=...)
const dir = process.env.IPATH_SCREENS_DIR;
const viewports = [{ width: 1280, height: 800 }, { width: 390, height: 844 }];
const schemes = ['light', 'dark'] as const;

test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'de-CH' });
test.setTimeout(8 * 60_000);

const parts = ['Distal femur', 'Rib', 'Tibia', 'Humerus', 'Pelvis', 'Femoral head', 'Vertebra L3', 'Scapula', 'Radius', 'Fibula'];
const findings = [
  'osteosarcoma vs. aneurysmal bone cyst?', 'chondroid matrix, grade?', 'Langerhans cell histiocytosis?', 'giant cell tumour after denosumab',
  'metastasis vs. plasmacytoma', 'osteonecrosis, second opinion', 'Paget disease?', 'fibrous dysplasia?',
];

async function api(page: Page, method: string, path: string, body?: unknown) {
  return page.evaluate(async ({ method, path, body }) => {
    const response = await fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
    return { status: response.status, body: response.status === 204 ? null : await response.json().catch(() => null) };
  }, { method, path, body });
}

async function shoot(page: Page, name: string, prepare: () => Promise<void>) {
  for (const scheme of schemes) {
    await page.emulateMedia({ colorScheme: scheme });
    for (const viewport of viewports) {
      await page.setViewportSize(viewport);
      await prepare();
      await page.waitForTimeout(400);
      await page.screenshot({ path: join(dir as string, `${name}-${viewport.width}-${scheme}.png`), fullPage: false });
    }
  }
}

test('screens case list P2', async ({ browser }) => {
  mkdirSync(dir as string, { recursive: true });
  const admin = await adminPage(browser);
  const sender = await newMember(browser, admin, 'clsender');
  const reader = await newMember(browser, admin, 'clreader');
  const moderator = await newMember(browser, admin, 'clmod');
  const registration = (await api(admin, 'GET', '/api/registration')).body as { id: string };
  const group = ((await api(admin, 'POST', `/api/communities/${registration.id}/groups`, { name: 'Bone Tumour Board (synthetic)', membershipMode: 'Own' })).body as { id: string }).id;
  await saveGroupRows(admin, group, [
    { userId: sender.userId, role: 'Member' },
    { userId: reader.userId, role: 'Member' },
    { userId: moderator.userId, role: 'Moderator' },
  ]);
  await api(admin, 'PUT', `/api/groups/${group}/description`, { description: 'Interdisciplinary bone tumour board (synthetic): each member gives an opinion before seeing the others.' });
  await api(admin, 'PUT', `/api/groups/${group}/blind-opinions`, { mode: 'Optional' });

  const ids: string[] = [];
  for (let i = 0; i < 32; i++) {
    const started = (await api(sender.page, 'POST', `/api/groups/${group}/cases`, { title: `${parts[i % parts.length]}, ${20 + i} ${i % 2 ? 'F' : 'M'}: ${findings[i % findings.length]}` })).body as { id: string; version: number };
    await api(sender.page, 'POST', `/api/cases/${started.id}/publish`, { version: started.version });
    ids.push(started.id);
  }

  // The reader has opened some cases; later comments make the speech bubble show on two of them.
  for (const id of ids.slice(20).filter((_, i) => i !== 11 && i !== 6)) await api(reader.page, 'POST', `/api/cases/${id}/visit`);
  await new Promise((resolve) => setTimeout(resolve, 1100));
  for (const id of [ids[29], ids[27]]) expect((await api(moderator.page, 'POST', `/api/cases/${id}/comments`, { text: 'Synthetic comment after your visit.' })).status).toBe(201);
  await api(sender.page, 'POST', `/api/groups/${group}/cases`, { title: 'Humerus, 34 M: giant cell tumour (synthetic draft)' });

  await reader.page.goto(`/groups/${group}`);
  await expect(reader.page.getByTestId('case-list')).toBeVisible();
  await shoot(reader.page, '01-group-member', async () => {
    await reader.page.goto(`/groups/${group}`);
    await expect(reader.page.getByTestId('case-list')).toBeVisible();
  });

  await shoot(moderator.page, '02-group-moderator', async () => {
    await moderator.page.goto(`/groups/${group}`);
    await expect(moderator.page.getByTestId('case-list')).toBeVisible();
    await moderator.page.getByRole('button', { name: /^Gruppeninfo|^Group info/ }).click();
  });

  await shoot(moderator.page, '03-settings-dialog', async () => {
    await moderator.page.goto(`/groups/${group}`);
    await moderator.page.getByTestId('block-actions').locator('[data-action="settings"]').click();
    await expect(moderator.page.getByTestId('settings-panel')).toBeVisible();
  });

  await shoot(moderator.page, '04-members-dialog', async () => {
    await moderator.page.goto(`/groups/${group}`);
    await moderator.page.getByTestId('block-actions').locator('[data-action="members"]').click();
    await expect(moderator.page.getByTestId('group-members-grid')).toBeVisible();
  });

  await shoot(sender.page, '05-drafts-page', async () => {
    await sender.page.goto('/drafts');
    await expect(sender.page.getByTestId('drafts-list')).toBeVisible();
  });
});
