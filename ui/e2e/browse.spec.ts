import { expect, test, type Page } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';

// UI P2 and UI P3: Previous / Up / Next on the case and image levels, the image in place and a comment on it. Driven
// by API answers (list items, neighbours, documents), never by ids from the seed code.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });

interface Group { id: string; name: string }
interface Item { id: string; title: string; state: string }

// The cases seed-dev made all start with "Sample ". Every other spec of the run makes cases of its own, still being filled or
// changed while this one reads, so a case is only looked for among the seeded ones.
const seeded = (items: Item[]) => items.filter((c) => c.state === 'Published' && c.title.startsWith('Sample '));
interface Image { id: string; position: number; originalFileName: string; thumbnails: { large: string } }
interface DocumentNode { kind: string; image: Image | null }
interface Details { id: string; title: string; description: string | null; canComment: boolean; documents: DocumentNode[] }
interface Neighbours { previousId: string | null; nextId: string | null; position: number }

const api = <T>(page: Page, path: string) =>
  page.evaluate(async (p) => {
    const response = await fetch(p);
    return { status: response.status, body: response.ok ? await response.json() : null };
  }, path) as Promise<{ status: number; body: T }>;

async function signIn(page: Page) {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
}

const casesOf = async (page: Page, groupId: string) =>
  (await api<{ items: Item[] }>(page, `/api/groups/${groupId}/cases?page=1&pageSize=100`)).body.items;

test('case level: Next and Previous by button and keyboard, Up back to the list with the case highlighted', async ({ page }) => {
  await signIn(page);
  let found: { group: Group; items: Item[]; start: number } | null = null;
  for (const group of (await api<Group[]>(page, '/api/groups')).body) {
    const items = await casesOf(page, group.id);
    const start = items.findIndex((c, i) => i > 0 && i < items.length - 1 && c.state !== 'Draft' && items[i - 1]!.state !== 'Draft' && items[i + 1]!.state !== 'Draft');
    if (start > 0) {
      found = { group, items, start };
      break;
    }
  }
  if (!found) throw new Error('no group with a case that has a neighbour on each side');
  const { group, items, start } = found;
  const current = items[start]!;
  const neighbours = (await api<Neighbours>(page, `/api/groups/${group.id}/cases/${current.id}/neighbours`)).body;
  expect([neighbours.previousId, neighbours.nextId]).toEqual([items[start - 1]!.id, items[start + 1]!.id]);

  await page.getByTestId('nav-groups').click();
  await page.getByRole('main').getByRole('link', { name: group.name, exact: true }).click();
  await page.getByTestId('case-list').getByRole('link', { name: current.title, exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/cases/${current.id}$`));
  const browse = page.getByTestId('browse');
  await expect(browse.getByTestId('browse-next')).toHaveAttribute('href', `/cases/${neighbours.nextId}`);

  await browse.getByTestId('browse-next').click();
  await expect(page).toHaveURL(new RegExp(`/cases/${neighbours.nextId}$`));
  await expect(page.getByRole('heading', { level: 1, name: items[start + 1]!.title })).toBeVisible();
  // The neighbours of the new case arrive after the case; until then the button still holds the old case's address.
  await expect(browse.getByTestId('browse-previous')).toHaveAttribute('href', `/cases/${current.id}`);
  await browse.getByTestId('browse-previous').click();
  await expect(page).toHaveURL(new RegExp(`/cases/${current.id}$`));

  // The neighbours arrive after the case; a key before them has nowhere to go.
  await expect(browse.getByTestId('browse-next')).toHaveAttribute('href', `/cases/${neighbours.nextId}`);
  await page.getByRole('heading', { level: 1, name: current.title }).focus();
  await page.keyboard.press('ArrowRight');
  await expect(page).toHaveURL(new RegExp(`/cases/${neighbours.nextId}$`));
  await expect(page.getByRole('heading', { level: 1, name: items[start + 1]!.title })).toBeVisible();
  await expect(browse.getByTestId('browse-previous')).toHaveAttribute('href', `/cases/${current.id}`);
  await page.keyboard.press('ArrowLeft');
  await expect(page).toHaveURL(new RegExp(`/cases/${current.id}$`));
  await expect(page.getByRole('heading', { level: 1, name: current.title })).toBeVisible();

  // Never while typing: the arrows and u inside the comment box stay in the box.
  const box = page.getByTestId('discussion').getByLabel('Write a comment');
  if (await box.count()) {
    await box.fill('u');
    await box.press('ArrowLeft');
    await box.press('u');
    await expect(page).toHaveURL(new RegExp(`/cases/${current.id}$`));
    await box.fill('');
  }

  await browse.getByTestId('browse-up').click();
  await expect(page).toHaveURL(new RegExp(`/groups/${group.id}\\?case=${current.id}$`));
  const row = page.getByTestId('case-list').locator(`[data-case="${current.id}"]`);
  await expect(row).toHaveClass(/\bhl\b/);
  await expect(row.getByRole('link', { name: current.title, exact: true })).toBeFocused();

  // Escape is Up as well.
  await row.getByRole('link', { name: current.title, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: current.title })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(page).toHaveURL(new RegExp(`/groups/${group.id}\\?case=${current.id}$`));
});

test('image level: in place under the case block, step with the arrows, the description folds, a comment on this image, a reload keeps the image', async ({ page }) => {
  await signIn(page);
  let details: Details | null = null;
  for (const group of (await api<Group[]>(page, '/api/groups')).body) {
    // The longest discussion first (seed-dev's long case): cases.spec comments on the first case with images, and both run
    // at the same time in the two browsers.
    const items = seeded(await casesOf(page, group.id));
    const candidates = await Promise.all(items.map(async (item) => (await api<Details & { commentCount: number }>(page, `/api/cases/${item.id}`)).body));
    for (const candidate of candidates.sort((a, b) => b.commentCount - a.commentCount)) {
      if (candidate.canComment && candidate.description && candidate.documents.filter((d) => d.kind === 'Image').length >= 2) {
        details = candidate;
        break;
      }
    }
    if (details) break;
  }
  if (!details) throw new Error('no published case with a description and two root images');
  const images = details.documents.flatMap((d) => (d.kind === 'Image' && d.image ? [d.image] : []));
  const [first, second] = images as [Image, Image];

  await page.goto(`/cases/${details.id}`);
  await expect(page.getByTestId('case-clinical').getByTestId('description')).toBeVisible();
  await page.getByTestId('gallery').locator(`[data-image="${first.id}"]`).click();
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}/images/${first.id}$`));

  // The case block stays on top; the images section shows the image in place with its thumbnails and its own comments.
  await expect(page.getByTestId('case-header')).toBeVisible();
  await expect(page.getByRole('heading', { level: 1, name: details.title })).toBeVisible();
  const position = page.getByTestId('image-position');
  await expect(position).toContainText(`1 / ${images.length}`);
  await expect(position).toContainText(first.originalFileName);
  await expect(page.getByTestId('image-strip').getByRole('link')).toHaveCount(images.length);
  await expect(page.getByTestId('image-strip').locator(`[data-image="${first.id}"]`)).toHaveAttribute('aria-current', 'true');
  await expect(page.getByTestId('breadcrumb').getByRole('listitem')).toHaveText(['Images', first.originalFileName]);

  // The description folds to one line while an image is open, and opens again on demand.
  await expect(page.getByTestId('description')).toHaveCount(0);
  const unfold = page.getByTestId('show-description');
  await expect(unfold).toContainText(details.description!.split('\n')[0]!.slice(0, 20));
  await unfold.click();
  await expect(page.getByTestId('case-clinical').getByTestId('description')).toContainText(details.description!.split('\n')[0]!);

  // The comments slide in over the image only when asked for (c). Never while typing: the arrows and u in the box stay in it.
  await expect(page.getByTestId('image-comments-panel')).toBeHidden();
  await page.keyboard.press('c');
  const field = page.getByTestId('image-comments').getByLabel('Add a note on this image');
  await field.fill('u');
  await field.press('ArrowRight');
  await field.press('u');
  await expect(page).toHaveURL(new RegExp(`/images/${first.id}$`));
  await field.fill('');
  await field.blur();

  await page.keyboard.press('ArrowRight');
  await expect(page).toHaveURL(new RegExp(`/images/${second.id}$`));
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await expect(position).toContainText(`2 / ${images.length}`);
  await page.keyboard.press('ArrowLeft');
  await expect(page).toHaveURL(new RegExp(`/images/${first.id}$`));
  // The title line's ‹ › follow the images: wait for the link of this image before clicking, as the address changes.
  const next = page.getByTestId('browse').getByTestId('browse-next');
  await expect(next).toHaveAttribute('href', `/cases/${details.id}/images/${second.id}`);
  await next.click();
  await expect(page).toHaveURL(new RegExp(`/images/${second.id}$`));
  await expect(page.getByTestId('browse').getByTestId('browse-previous')).toHaveAttribute('href', `/cases/${details.id}/images/${first.id}`);
  await page.getByTestId('image-previous').click();
  await expect(page).toHaveURL(new RegExp(`/images/${first.id}$`));
  await page.getByTestId('image-strip').locator(`[data-image="${second.id}"]`).click();
  await expect(page).toHaveURL(new RegExp(`/images/${second.id}$`));

  // The comments on this image sit beside it; a comment posted there is on this image only.
  const imageComments = page.getByTestId('image-comments');
  const text = `Synthetic comment on image ${second.position}, ${Date.now()}`;
  const before = await imageComments.getByTestId('comment').count();
  await imageComments.getByLabel('Add a note on this image').fill(text);
  await imageComments.getByRole('button', { name: 'Send' }).click();
  await expect(imageComments.getByTestId('comment')).toHaveCount(before + 1);
  await expect(imageComments.getByTestId('comment').last()).toContainText(text);

  await page.reload();
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}/images/${second.id}$`));
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');

  await page.keyboard.press('u');
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}\\?image=${second.id}$`));
  await expect(page.getByTestId('gallery').locator(`[data-image="${second.id}"]`)).toBeFocused();
  await expect(page.getByTestId('image-viewer')).toHaveCount(0);
  const posted = page.getByTestId('discussion').getByTestId('comment').filter({ hasText: text });
  await expect(posted).toHaveCount(1);
  await expect(posted.getByTestId('comment-on-image')).toHaveText(`on image ${second.position}`);
});

test('image level: a deep link from UI P2 opens the right image, in place', async ({ page }) => {
  await signIn(page);
  let found: { caseId: string; image: Image } | null = null;
  for (const group of (await api<Group[]>(page, '/api/groups')).body) {
    for (const item of seeded(await casesOf(page, group.id))) {
      const candidate = (await api<Details>(page, `/api/cases/${item.id}`)).body;
      // Only images at the root: a folder after the last root image would give that image a Next.
      const last = candidate.documents.every((d) => d.kind === 'Image') ? candidate.documents.at(-1) : undefined;
      if (last?.image) found = { caseId: item.id, image: last.image };
      if (found) break;
    }
    if (found) break;
  }
  if (!found) throw new Error('no published case with images');

  await page.goto(`/cases/${found.caseId}/images/${found.image.id}`);
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await expect(page.getByTestId('image-position')).toContainText(found.image.originalFileName);
  await expect(page.getByTestId('browse').getByTestId('browse-next')).toHaveAttribute('aria-disabled', 'true');
  await expect(page.getByTestId('case-header')).toBeVisible();
});

interface TreeNode { id: string; kind: string; children: TreeNode[] }

test('folder level: u goes to the parent folder first, then the case list', async ({ page }) => {
  await signIn(page);
  let found: { caseId: string; groupId: string; folder: string; subfolder: string } | null = null;
  for (const group of (await api<Group[]>(page, '/api/groups')).body) {
    for (const item of await casesOf(page, group.id)) {
      if (item.state === 'Draft') continue;
      const docs = (await api<{ documents: TreeNode[] }>(page, `/api/cases/${item.id}`)).body.documents;
      const folder = docs.find((d) => d.kind === 'Folder' && d.children.some((c) => c.kind === 'Folder'));
      if (folder) {
        found = { caseId: item.id, groupId: group.id, folder: folder.id, subfolder: folder.children.find((c) => c.kind === 'Folder')!.id };
        break;
      }
    }
    if (found) break;
  }
  if (!found) throw new Error('no case with a subfolder');

  await page.goto(`/cases/${found.caseId}?folder=${found.subfolder}`);
  await expect(page.getByTestId('breadcrumb')).toBeVisible();
  await page.keyboard.press('u');
  await expect(page).toHaveURL(new RegExp(`/cases/${found.caseId}\\?folder=${found.folder}$`));
  await page.keyboard.press('u');
  await expect(page).toHaveURL(new RegExp(`/cases/${found.caseId}$`));
  await page.keyboard.press('u');
  await expect(page).toHaveURL(new RegExp(`/groups/${found.groupId}`));
});

test('a 404 from the neighbours leaves only Up, without a message', async ({ page }) => {
  await signIn(page);
  // Other tests add groups while this runs: the first group that holds a case readable on the case page.
  let item: Item | undefined;
  for (const group of (await api<Group[]>(page, '/api/groups')).body) {
    item = (await casesOf(page, group.id)).find((c) => c.state !== 'Draft');
    if (item) break;
  }
  if (!item) throw new Error('no case outside a draft');
  await page.route('**/neighbours', (route) =>
    route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ status: 404, code: 'Case.NotFound' }) }));

  await page.goto(`/cases/${item.id}`);
  await expect(page.getByRole('heading', { level: 1, name: item.title })).toBeVisible();
  const browse = page.getByTestId('browse');
  await expect(browse.getByTestId('browse-up')).toBeVisible();
  await expect(browse.getByTestId('browse-previous')).toHaveCount(0);
  await expect(browse.getByTestId('browse-next')).toHaveCount(0);
  await expect(page.getByRole('alert')).toHaveCount(0);
});
