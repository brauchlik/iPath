import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';

// UI P3 screenshots for the design review, not a test: runs only with IPATH_SCREENS_DIR set (a folder outside the repo).
// npx playwright test screens-p3 --project=chromium   (with IPATH_SCREENS_DIR=...)
const dir = process.env.IPATH_SCREENS_DIR;
const viewports = [{ width: 1280, height: 800 }, { width: 390, height: 844 }];
const schemes = ['light', 'dark'] as const;

test.skip(!dir, 'IPATH_SCREENS_DIR is not set');
test.use({ locale: 'en-GB' });
test.setTimeout(5 * 60_000);

interface Group { id: string }
interface Item { id: string; state: string; commentCount: number; imageCount: number }
interface Node { id: string; kind: string; children: Node[]; image: { id: string } | null }
interface Details { id: string; documents: Node[] }

const settle = (page: Page) => page.evaluate(() => Promise.all([...document.images].map((i) => i.decode().catch(() => undefined))));

async function shoot(page: Page, name: string, prepare: () => Promise<void>, fullPage = true) {
  for (const scheme of schemes) {
    await page.emulateMedia({ colorScheme: scheme });
    for (const viewport of viewports) {
      await page.setViewportSize(viewport);
      await prepare();
      await settle(page);
      await page.screenshot({ path: join(dir as string, `${name}-${viewport.width}-${scheme}.png`), fullPage });
    }
  }
}

test('screens UI P3', async ({ page }) => {
  mkdirSync(dir as string, { recursive: true });
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();

  // The published case with the longest discussion and images; a case with a folder that holds images.
  const target = await page.evaluate(async () => {
    const groups = (await (await fetch('/api/groups')).json()) as Group[];
    let best: { item: Item; groupId: string } | null = null;
    let withFolder: { caseId: string; folderId: string } | null = null;
    for (const group of groups) {
      const items = ((await (await fetch(`/api/groups/${group.id}/cases?pageSize=100`)).json()) as { items: Item[] }).items;
      for (const listed of items.filter((c) => c.state === 'Published')) {
        const detail = (await (await fetch(`/api/cases/${listed.id}`)).json()) as { images: unknown[]; commentCount: number };
        const item = { ...listed, imageCount: detail.images.length, commentCount: detail.commentCount };
        if (item.imageCount === 0) continue;
        if (!best || item.commentCount > best.item.commentCount) best = { item, groupId: group.id };
        if (!withFolder) {
          const details = (await (await fetch(`/api/cases/${item.id}`)).json()) as Details;
          const folder = details.documents.find((d) => d.kind === 'Folder' && d.children.some((c) => c.kind === 'Image'));
          if (folder) withFolder = { caseId: item.id, folderId: folder.id };
        }
      }
    }
    const details = (await (await fetch(`/api/cases/${best!.item.id}`)).json()) as Details;
    const images = details.documents.flatMap((d) => (d.kind === 'Image' && d.image ? [d.image.id] : []));
    return { caseId: best!.item.id, groupId: best!.groupId, imageId: images[1] ?? images[0]!, withFolder };
  });

  await shoot(page, 'p3-01-case-page', async () => {
    await page.goto(`/cases/${target.caseId}`);
    await expect(page.getByTestId('case-header')).toBeVisible();
    await expect(page.getByTestId('discussion').getByTestId('comment').first()).toBeVisible();
  });

  // The overflow: the same block squeezed to a width where not every button fits, and the toggle opened.
  await shoot(page, 'p3-02-overflow-more', async () => {
    await page.goto(`/cases/${target.caseId}`);
    await expect(page.getByTestId('case-header')).toBeVisible();
    const narrow = (page.viewportSize()?.width ?? 1280) < 600 ? 150 : 230;
    await page.addStyleTag({ content: `.winblock .toolbar { max-width: ${narrow}px !important; }` });
    await expect(page.getByTestId('more-actions')).toBeVisible();
    await page.getByTestId('more-actions').click();
    await expect(page.getByTestId('more-actions')).toHaveAttribute('aria-expanded', 'true');
  }, false);

  await shoot(page, 'p3-03-image-in-place', async () => {
    await page.goto(`/cases/${target.caseId}/images/${target.imageId}`);
    await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
    await page.keyboard.press('c');
    await expect(page.getByTestId('image-comments')).toBeVisible();
  });

  if (target.withFolder) {
    await shoot(page, 'p3-04-folder-sub-gallery', async () => {
      await page.goto(`/cases/${target.withFolder!.caseId}?folder=${target.withFolder!.folderId}`);
      await expect(page.getByTestId('breadcrumb')).toBeVisible();
      await expect(page.getByTestId('gallery').locator('.gtiles .th').first()).toBeVisible();
    });
  }

  await shoot(page, 'p3-05-group-page', async () => {
    await page.goto(`/groups/${target.groupId}`);
    await expect(page.getByTestId('case-list')).toBeVisible();
    await expect(page.getByTestId('group-header')).toBeVisible();
  });

  await shoot(page, 'p3-06-person-card', async () => {
    await page.goto(`/cases/${target.caseId}`);
    await page.getByTestId('case-admin').getByTestId('person-name').click();
    await expect(page.getByTestId('person-card-name')).toBeVisible();
  }, false);
});
