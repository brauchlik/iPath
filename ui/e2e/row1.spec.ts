import { expect, test, type Page } from '@playwright/test';
import { adminPage, newGroup, newMember, ownPublishedCase } from './d1Helpers';

// ROW1 (mockup 24): the one case list row at desktop, tablet and phone width, the column-collapse of a list that is empty for the whole
// group (imported cases), and the sortable header. One test, one run: everything is synthetic and made through the API from the page.
test.use({ locale: 'en-GB' });
test.setTimeout(4 * 60_000);

async function newCase(page: Page, groupId: string, fields: Record<string, string>): Promise<string> {
  return page.evaluate(async ({ groupId, fields }) => {
    const send = (method: string, path: string, body: unknown) =>
      fetch(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    const started = (await (await send('POST', `/api/groups/${groupId}/cases`, fields)).json()) as { id: string; version: number };
    const published = await send('POST', `/api/cases/${started.id}/publish`, { version: started.version });
    if (!published.ok) throw new Error(`publish answered ${published.status}`);
    return started.id;
  }, { groupId, fields });
}

test('case list row: 4 columns on the desktop, 3 on the tablet, 2 on the phone; empty columns left out; header sorts', async ({ browser }) => {
  const admin = await adminPage(browser);
  const mixed = await newGroup(admin, `ROW1 mixed ${Date.now()}`);
  const plain = await newGroup(admin, `ROW1 plain ${Date.now()}`);
  const sender = await newMember(browser, admin, 'row1sender');
  const reader = await newMember(browser, admin, 'row1reader');
  await newCase(sender.page, mixed, { title: 'Row1 Rib, synthetic', subtitle: 'Cartilaginous tumour, 4 cm', accessionNo: 'B26.0001', caseType: 'biopsy', bodySiteCode: 'C41.3' });
  await newCase(sender.page, mixed, { title: 'Row1 Femur, synthetic', accessionNo: 'A26.0002', caseType: 'biopsy', bodySiteCode: 'C40.2' });
  await ownPublishedCase(sender.page, mixed, 'Row1 Imported-like, synthetic');
  await ownPublishedCase(sender.page, plain, 'Row1 Plain one');
  await ownPublishedCase(sender.page, plain, 'Row1 Plain two');

  const page = reader.page;
  const rows = page.getByTestId('case-list').locator('.crow');
  const visible = (selector: string) => page.locator(`.rowlist ${selector}`).first();

  await page.setViewportSize({ width: 1400, height: 900 });
  await page.goto(`/groups/${mixed}`);
  await expect(rows).toHaveCount(3);
  const header = page.getByTestId('case-list-header');
  for (const id of ['sort-sender', 'sort-type', 'sort-accession', 'sort-bodysite', 'sort-date']) await expect(header.getByTestId(id)).toBeVisible();
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByTestId('row-detail')).toBeVisible();
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByTestId('row-detail')).toContainText('B26.0001');
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByTestId('row-subtitle')).toHaveText('Cartilaginous tumour, 4 cm');
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByTestId('row-type')).toHaveText('biopsy');
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByTestId('icon-new')).toBeVisible();
  await expect(rows.filter({ hasText: 'Imported-like' }).getByTestId('row-detail')).toHaveText('');
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByRole('link')).toHaveCount(1);

  await header.getByTestId('sort-accession').click();
  await expect(page).toHaveURL(/sort=accession/);
  await expect(header.getByTestId('sort-accession')).toHaveAttribute('aria-sort', 'ascending');
  await expect(rows.nth(0)).toContainText('Row1 Femur');
  await expect(rows.nth(1)).toContainText('Row1 Rib');
  await expect(rows.nth(2)).toContainText('Imported-like');
  await header.getByTestId('sort-accession').click();
  await expect(header.getByTestId('sort-accession')).toHaveAttribute('aria-sort', 'descending');
  await expect(rows.nth(0)).toContainText('Row1 Rib');
  await expect(rows.nth(2)).toContainText('Imported-like');
  await header.getByTestId('sort-date').click();
  await expect(header.getByTestId('sort-date')).toHaveAttribute('aria-sort', 'descending');
  await expect(page).not.toHaveURL(/sort=/);
  await header.getByTestId('sort-date').click();
  await expect(header.getByTestId('sort-date')).toHaveAttribute('aria-sort', 'ascending');
  await expect(page).toHaveURL(/sort=oldest/);

  await page.setViewportSize({ width: 800, height: 900 });
  await expect(visible('.c1')).toBeHidden();
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByTestId('row-second-line')).toBeVisible();
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByTestId('row-second-line')).toContainText('B26.0001');
  await expect(rows.filter({ hasText: 'Row1 Rib' }).getByTestId('row-type')).toBeVisible();

  await page.setViewportSize({ width: 390, height: 800 });
  await expect(header).toBeHidden();
  const rib = rows.filter({ hasText: 'Row1 Rib' });
  await expect(rib.getByTestId('row-subtitle')).toBeVisible();
  await expect(rib.locator('.who')).toBeVisible();
  await expect(rib.locator('time.date')).toBeVisible();
  await expect(rib.getByTestId('row-type')).toBeHidden();
  await expect(rib.getByTestId('row-second-line')).toBeHidden();

  await page.setViewportSize({ width: 1400, height: 900 });
  await page.goto(`/groups/${plain}`);
  await expect(rows).toHaveCount(2);
  await expect(page.getByTestId('case-list-header').getByTestId('sort-accession')).toHaveCount(0);
  await expect(page.getByTestId('case-list-header').getByTestId('sort-bodysite')).toHaveCount(0);
  await expect(page.getByTestId('case-list-header').getByTestId('sort-type')).toHaveCount(0);
  await expect(page.getByTestId('case-list-header').getByTestId('sort-sender')).toBeVisible();
  await expect(page.getByTestId('row-detail')).toHaveCount(0);

  await page.goto('/my/new-cases');
  await expect(rows.first().getByTestId('row-group')).toBeVisible();
});
