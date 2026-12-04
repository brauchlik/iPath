import { expect, type Page, test } from '@playwright/test';
import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';

// SAVEBAR2 in the browser: the case editor uses the one sticky Save / Cancel bar. It shows as soon as the editor is open, also without a change,
// at 390 and 1280 px; Save writes title, text and the blind option, Cancel writes nothing, a failed save shows its message in the bar, and the
// bar never covers the last field. Synthetic members and cases only. Screenshots (IPATH_SHOTS=<folder>) go to a folder outside the repository.
test.use({ locale: 'en-GB' });
test.setTimeout(3 * 60_000);

const shots = process.env.IPATH_SHOTS;
const shot = async (page: Page, name: string) => {
  if (!shots) return;
  mkdirSync(shots, { recursive: true });
  await page.screenshot({ path: join(shots, `${name}.png`) });
};
const stored = (page: Page, caseId: string) => page.evaluate(async (id) => {
  const d = (await (await fetch(`/api/cases/${id}`)).json()) as { title: string; description: string | null; blindOpinions: boolean };
  return { title: d.title, text: d.description, blind: d.blindOpinions };
}, caseId);

async function openEditor(browser: Parameters<typeof adminPage>[0], tag: string) {
  const admin = await adminPage(browser);
  const { groupId } = await sampleCases(admin);
  const sender = await newMember(browser, admin, tag);
  const title = `Synthetic savebar case ${Date.now()}`;
  const caseId = await ownPublishedCase(sender.page, groupId, title);
  const page = sender.page;
  await page.goto(`/cases/${caseId}`);
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
  await page.getByTestId('block-actions').getByRole('button', { name: 'Edit' }).click();
  await expect(page.getByTestId('case-edit')).toBeVisible();
  return { page, caseId, title };
}

for (const width of [1280, 390]) {
  test(`case editor at ${width}: the bar is there without changes, Save writes title, text and blind option, Cancel writes nothing`, async ({ browser }) => {
    const { page, caseId, title } = await openEditor(browser, `sb2w${width}`);
    await page.setViewportSize({ width, height: width === 390 ? 844 : 800 });
    const edit = page.getByTestId('case-edit');
    const bar = edit.getByTestId('savebar');
    const viewport = page.viewportSize()!;

    // No change yet: the bar is in view with Cancel and Save, and no "Unsaved changes".
    await expect(bar).toBeInViewport();
    await expect(edit.getByTestId('case-edit-cancel')).toBeVisible();
    await expect(edit.getByTestId('case-edit-save')).toBeVisible();
    await expect(edit.getByTestId('savebar-note')).toHaveCount(0);
    await expect.poll(async () => { const b = (await bar.boundingBox())!; return Math.round(b.y + b.height); }).toBe(viewport.height);
    await shot(page, `case-edit-clean-${width}`);

    // A change shows the note; Cancel writes nothing and the focus goes back to the heading.
    await edit.getByLabel('Title', { exact: true }).fill(`${title} (cancelled)`);
    await expect(edit.getByTestId('savebar-note')).toHaveText('Unsaved changes');
    await shot(page, `case-edit-dirty-${width}`);
    await edit.getByTestId('case-edit-cancel').click();
    await expect(page.getByTestId('case-edit')).toHaveCount(0);
    await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
    expect((await stored(page, caseId)).title).toBe(title);

    // Save writes the three fields.
    await page.getByTestId('block-actions').getByRole('button', { name: 'Edit' }).click();
    const blind = edit.getByTestId('edit-blind');
    const wasBlind = await blind.isChecked();
    await edit.getByLabel('Title', { exact: true }).fill(`${title} (saved)`);
    await edit.locator('#edit-text').fill('Synthetic text written through the bar.');
    await blind.setChecked(!wasBlind);
    await edit.getByTestId('case-edit-save').click();
    await expect(page.getByTestId('case-edit')).toHaveCount(0);
    await expect(page.getByRole('heading', { level: 1, name: `${title} (saved)` })).toBeVisible();
    expect(await stored(page, caseId)).toEqual({ title: `${title} (saved)`, text: 'Synthetic text written through the bar.', blind: !wasBlind });
  });
}

test('case editor: a window turned from wide to narrow gets the full-width bar', async ({ browser }) => {
  const { page } = await openEditor(browser, 'sb2turn');
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.setViewportSize({ width: 390, height: 844 });
  const bar = page.getByTestId('case-edit').getByTestId('savebar');
  await expect.poll(async () => { const b = (await bar.boundingBox())!; return [Math.round(b.x), Math.round(b.width), Math.round(b.y + b.height)]; }).toEqual([0, 390, 844]);
});

test('case editor: Save without a change is harmless and closes the editor', async ({ browser }) => {
  const { page, caseId, title } = await openEditor(browser, 'sb2same');
  const before = await stored(page, caseId);
  await page.getByTestId('case-edit-save').click();
  await expect(page.getByTestId('case-edit')).toHaveCount(0);
  expect(await stored(page, caseId)).toEqual(before);
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
});

test('case editor: a failed save shows its message in the bar and keeps the editor open', async ({ browser }) => {
  const { page, caseId, title } = await openEditor(browser, 'sb2fail');
  await page.route(`**/api/cases/${caseId}`, (route) => (route.request().method() === 'PUT' ? route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{}' }) : route.continue()));
  const edit = page.getByTestId('case-edit');
  await edit.getByLabel('Title', { exact: true }).fill(`${title} (never saved)`);
  await edit.getByTestId('case-edit-save').click();

  const message = edit.getByTestId('savebar').getByTestId('case-edit-message');
  await expect(message).toBeVisible();
  await expect(message).toHaveAttribute('role', 'alert');
  await expect(edit.getByTestId('case-edit-save')).toBeEnabled();
  await shot(page, 'case-edit-failed-1280');
  expect((await stored(page, caseId)).title).toBe(title);

  // The failure goes with the next try, which now gets through.
  await page.unroute(`**/api/cases/${caseId}`);
  await edit.getByTestId('case-edit-save').click();
  await expect(page.getByRole('heading', { level: 1, name: `${title} (never saved)` })).toBeVisible();
});

test('case editor: the title is required, the message sits at the field', async ({ browser }) => {
  const { page } = await openEditor(browser, 'sb2req');
  const edit = page.getByTestId('case-edit');
  await edit.getByLabel('Title', { exact: true }).fill('');
  await edit.getByTestId('case-edit-save').click();
  await expect(edit.locator('#edit-title-err')).toBeVisible();
  await expect(edit.getByLabel('Title', { exact: true })).toBeFocused();
  await expect(edit.getByTestId('savebar-message')).toHaveCount(0);
});

test('case editor at 390: the bar does not cover the last field, with a long text and the keyboard-sized viewport', async ({ browser }) => {
  const { page } = await openEditor(browser, 'sb2last');
  const edit = page.getByTestId('case-edit');
  const long = Array.from({ length: 40 }, (_, i) => `Synthetic line ${i}`).join('\n');
  await edit.locator('#edit-text').fill(long);
  // 390 x 844, then the viewport a phone keeps while its keyboard is open (about 390 x 420).
  for (const height of [844, 420]) {
    await page.setViewportSize({ width: 390, height });
    await page.mouse.move(200, 200);
    const last = edit.locator('form > .field').last();
    await expect.poll(async () => {
      await page.mouse.wheel(0, 3_000);
      return last.evaluate((el) => {
        for (let p: Element | null = el.parentElement; p; p = p.parentElement) {
          if (p.scrollHeight > p.clientHeight && /auto|scroll/.test(getComputedStyle(p).overflowY)) return p.scrollTop + p.clientHeight >= p.scrollHeight - 1;
        }
        const root = document.scrollingElement!;
        return root.scrollTop + window.innerHeight >= root.scrollHeight - 1;
      });
    }).toBe(true);
    // The bar slides in for a moment, so it is measured once it stands still.
    await expect.poll(async () => { const b = (await edit.getByTestId('savebar').boundingBox())!; return [Math.round(b.x), Math.round(b.width), Math.round(b.y + b.height)]; }).toEqual([0, 390, height]);
    const barBox = (await edit.getByTestId('savebar').boundingBox())!;
    const lastBox = (await last.boundingBox())!;
    expect(lastBox.y + lastBox.height).toBeLessThanOrEqual(barBox.y + 1);
    await shot(page, `case-edit-end-390x${height}`);
  }
});
