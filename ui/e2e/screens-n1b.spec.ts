import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { test, type Page } from '@playwright/test';
import { adminPage, newMember } from './d1Helpers';

// N1b pair screenshots at 1280 (mockups 09, 10, 11 vs built): the business card, the comment box with a kept draft, a message that
// arrives live, the comment box over an image and in the focus view. Only with IPATH_SCREENS_DIR (a folder outside the repo).
// Synthetic people and texts only.
const dir = process.env.IPATH_SCREENS_DIR;
test.skip(!dir, 'pair screenshots only with IPATH_SCREENS_DIR');
test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });
test.setTimeout(5 * 60_000);

const mockups = join(import.meta.dirname, '..', '..', 'docs', 'design', 'mockups');
const shot = (page: Page, name: string) => page.screenshot({ path: join(dir!, `${name}.png`) });

async function mockup(page: Page, file: string) {
  await page.goto(pathToFileURL(join(mockups, file)).href);
  await page.addStyleTag({ content: '.mock-controls, .note { display: none !important; }' });
}

const api = (page: Page, path: string, method = 'GET', body?: unknown) =>
  page.evaluate(async ({ p, m, b }) => {
    const response = await fetch(p, { method: m, headers: b === undefined ? {} : { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    return response.headers.get('Content-Type')?.includes('json') ? response.json() : null;
  }, { p: path, m: method, b: body });

const png = (page: Page, name: string, color: string) =>
  page.evaluate(async ({ name, color }) => {
    const canvas = document.createElement('canvas');
    canvas.width = 640;
    canvas.height = 480;
    const g = canvas.getContext('2d')!;
    g.fillStyle = color;
    g.fillRect(0, 0, 640, 480);
    const blob = await new Promise<Blob>((resolve) => canvas.toBlob((b) => resolve(b!), 'image/png'));
    const bytes = new Uint8Array(await blob.arrayBuffer());
    let text = '';
    for (const byte of bytes) text += String.fromCharCode(byte);
    return { name, mimeType: 'image/png', base64: btoa(text) };
  }, { name, color }).then((file) => ({ name: file.name, mimeType: file.mimeType, buffer: Buffer.from(file.base64, 'base64') }));

test('N1b pair screenshots', async ({ browser }) => {
  mkdirSync(dir!, { recursive: true });
  const ref = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  await mockup(ref, '09-case-page.html');
  await ref.locator('.who[data-u="keller"]').first().click();
  await shot(ref, 'm09-card-mockup');
  await ref.mouse.click(5, 880);
  await ref.locator('#ctext').fill('p120 would settle it; I will add it to the case.');
  await ref.waitForTimeout(600);
  await ref.locator('#compose').scrollIntoViewIfNeeded();
  await shot(ref, 'm09-compose-mockup');
  await ref.evaluate(() => { window.scrollTo(0, 0); document.getElementById('sim')!.click(); });
  await ref.waitForTimeout(700);
  await shot(ref, 'm09-live-mockup');
  await ref.evaluate(() => localStorage.clear());
  await mockup(ref, '10-image-view.html');
  await ref.locator('[data-open]').nth(1).click();
  await ref.keyboard.press('c');
  await ref.locator('.viewer.cm').first().waitFor();
  await ref.waitForTimeout(400);
  await shot(ref, 'm10-comment-mockup');
  await mockup(ref, '11-focus-view.html');
  await ref.locator('#bcm').click();
  await ref.waitForTimeout(400);
  await shot(ref, 'm11-comment-mockup');

  const admin = await adminPage(browser);
  await admin.setViewportSize({ width: 1280, height: 900 });
  const member = await newMember(browser, admin, 'n1bscreens');
  const page = member.page;
  await page.setViewportSize({ width: 1280, height: 900 });
  await api(page, '/api/account/profile', 'PUT', {
    firstName: 'Beat', familyName: 'Keller', title: 'Pathologist (consultant)', organisation: 'Example University Hospital', city: 'Zurich', country: 'Switzerland',
    specialisation: 'Breast pathology',
  });
  const groups = (await api(page, '/api/groups')) as { id: string; access: { isMember: boolean } }[];
  const group = groups.find((g) => g.access.isMember)!;
  const created = (await api(page, `/api/groups/${group.id}/cases`, 'POST', { title: 'Breast core biopsy, 54 F: lobular vs. ductal?', blindOpinions: false })) as { id: string; version: number };
  await api(page, `/api/cases/${created.id}/publish`, 'POST', { version: created.version });
  await api(admin, `/api/cases/${created.id}/comments`, 'POST', { text: 'Agree with lobular pattern; would add p120 (cytoplasmic in ILC).' });

  // The business card of the case's sender, opened by the admin.
  await admin.goto(`/cases/${created.id}`);
  await admin.getByTestId('person-name').filter({ hasText: member.userName }).first().click();
  await admin.getByTestId('person-card').locator('[data-field="since"]').waitFor();
  await shot(admin, 'm09-card-built');
  await admin.keyboard.press('Escape');
  await page.goto(`/cases/${created.id}`);

  // The comment box with a kept draft.
  const box = page.getByTestId('discussion').getByTestId('comment-box');
  await box.locator('textarea').click();
  await box.locator('textarea').fill('p120 would settle it; I will add it to the case.');
  await box.getByTestId('draft-kept').waitFor();
  await box.scrollIntoViewIfNeeded();
  await shot(page, 'm09-compose-built');
  await box.getByTestId('draft-discard').click();

  // A message arrives live.
  await page.evaluate(() => window.scrollTo(0, 0));
  await api(admin, `/api/users/${member.userId}/messages`, 'POST', { text: 'p120 is back: cytoplasmic. I agree with lobular.', caseId: created.id });
  await page.getByTestId('notification-toast').waitFor();
  await page.waitForTimeout(300);
  await shot(page, 'm09-live-built');

  // An image: the comment drawer with a kept draft, then the focus view's panel.
  await page.getByRole('button', { name: 'Add images' }).click();
  await page.getByTestId('add-images').getByTestId('photos-input').setInputFiles([await png(page, 'he-20x.png', '#c58fb0')]);
  await page.getByTestId('add-images').getByTestId('upload-item').waitFor({ timeout: 60_000 });
  await page.getByTestId('add-images').getByRole('button', { name: 'Done' }).click();
  await page.getByTestId('gallery').locator('[data-kind="image"]').first().click();
  await page.waitForURL(/\/images\//);
  await page.locator('body').press('c');
  await page.locator('#iv-comment-text').fill('Targetoid pattern well seen here.');
  await page.waitForTimeout(300);
  await shot(page, 'm10-comment-built');
  await page.getByTestId('image-comments-panel').getByTestId('comment-cancel').click();
  await page.locator('body').press('f');
  await page.getByTestId('focus-comments-toggle').click();
  await page.waitForTimeout(300);
  await shot(page, 'm11-comment-built');
});
