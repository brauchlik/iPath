import { expect, test, type Page } from '@playwright/test';
import { seededAdmin, seededMember, signInThroughUi } from './helpers';

// UI P1: shell, case list, case view, a comment. Driven only by API answers (ids, titles, counts from responses), never by
// ids known from the seed code; the seed only guarantees that there is content to find.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });

interface Group { id: string; name: string; membershipMode: 'Own' | 'Inherit' }
interface Item { id: string; title: string; state: string }
interface Image { id: string; position: number; thumbnails: { large: string } }
interface DocumentNode { id: string; kind: string; title: string | null; description: string | null; image: Image | null; children: DocumentNode[] }
interface Details {
  id: string; title: string; groupId: string; descriptionFormat: 'Plain' | 'LegacyHtml'; description: string | null;
  canComment: boolean; images: Image[]; documents: DocumentNode[];
  comments: { id: string; text: string }[];
}

const imagesOf = (nodes: DocumentNode[]) => nodes.flatMap((n) => (n.kind === 'Image' && n.image ? [n.image] : []));
const foldersOf = (nodes: DocumentNode[]) => nodes.filter((n) => n.kind === 'Folder');

async function signIn(page: Page, account: { email: string; password: string }) {
  await page.goto('/login');
  await signInThroughUi(page, account.email, account.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
}

const api = <T>(page: Page, path: string) =>
  page.evaluate(async (p) => {
    const response = await fetch(p);
    return { status: response.status, body: response.ok ? await response.json() : null };
  }, path) as Promise<{ status: number; body: T }>;

async function casesOf(page: Page, groupId: string): Promise<Item[]> {
  const list = await api<{ items: Item[] }>(page, `/api/groups/${groupId}/cases?page=1&pageSize=100`);
  expect(list.status).toBe(200);
  return list.body.items;
}

// The first published case with at least two images at its root that the account sees, with its group.
async function findCaseWithImages(page: Page) {
  const groups = (await api<Group[]>(page, '/api/groups')).body;
  for (const group of groups) {
    // Seeded cases only ("Sample "): the cases of the other specs of the run are still being filled while this one reads.
    for (const item of (await casesOf(page, group.id)).filter((c) => c.state === 'Published' && c.title.startsWith('Sample '))) {
      const details = (await api<Details>(page, `/api/cases/${item.id}`)).body;
      if (imagesOf(details.documents).length >= 2) return { group, item };
    }
  }
  throw new Error('no published case with two images in any of the account\'s groups');
}

test('admin: groups in the sidebar → a case list → a case with images → write a comment, and it appears', async ({ page }) => {
  await signIn(page, seededAdmin());
  const groups = (await api<Group[]>(page, '/api/groups')).body;
  expect(groups.length).toBeGreaterThan(0);

  // The groups are on the My groups page, no longer in the sidebar.
  await page.getByTestId('nav-groups').click();
  const mine = page.getByTestId('my-groups-table');
  for (const group of groups) {
    await expect(mine.getByRole('link', { name: group.name, exact: true })).toBeVisible();
  }

  // REVIEW1: A to Z by default (without case); the Group header flips it, and the address keeps the order. The table is the list cached at sign-in
  // until the refresh that opening the page asks for arrives, and the other specs make groups meanwhile: every check reads the rows once and tests
  // that one read for its order, never against an earlier read.
  const collator = new Intl.Collator('en', { sensitivity: 'base', numeric: true });
  const ordered = async (descending: boolean) => (await mine.locator('tbody tr td:first-child a').allInnerTexts())
    .every((name, i, names) => i === 0 || collator.compare(names[i - 1]!, name) * (descending ? -1 : 1) <= 0);
  expect(await ordered(false)).toBe(true);
  await page.getByTestId('sort-name').click();
  await expect(page).toHaveURL(/sort=name&desc=1/);
  await expect.poll(() => ordered(true)).toBe(true);
  await page.getByTestId('sort-name').click();
  await expect.poll(() => ordered(false)).toBe(true);

  const { group, item } = await findCaseWithImages(page);
  await mine.getByRole('link', { name: group.name, exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/groups/${group.id}$`));
  await expect(page.getByRole('heading', { level: 1, name: group.name })).toBeVisible();
  const list = page.getByTestId('case-list');
  await expect(list.locator('.crow')).toHaveCount((await casesOf(page, group.id)).length);
  await expect(page).toHaveTitle(`${group.name} · iPath`);

  await list.getByRole('link', { name: item.title, exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/cases/${item.id}$`));
  await expect(page.getByRole('heading', { level: 1, name: item.title })).toBeVisible();
  const details = (await api<Details>(page, `/api/cases/${item.id}`)).body;
  const images = imagesOf(details.documents);
  const [first, second] = images;
  if (!first || !second) throw new Error('the case has two images');

  // The root's images in the tree's order, all small; the arrows move between the tiles (not to another case), Enter
  // opens the image view, Escape returns with the image focused.
  const gallery = page.getByTestId('gallery');
  const thumbs = gallery.locator('.gtiles .th');
  await expect(thumbs).toHaveCount(images.length);
  await expect(thumbs.nth(0)).toHaveAttribute('data-position', String(first.position));
  await expect(thumbs.nth(1).locator('img')).toHaveJSProperty('complete', true);
  expect(await thumbs.nth(1).locator('img').evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0);
  await thumbs.nth(1).focus();
  await page.keyboard.press('ArrowLeft');
  await expect(thumbs.nth(0)).toBeFocused();
  await expect(page).toHaveURL(new RegExp(`/cases/${item.id}$`));
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(new RegExp(`/cases/${item.id}/images/${first.id}$`));
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.keyboard.press('ArrowRight');
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await page.keyboard.press('Escape');
  await expect(page).toHaveURL(new RegExp(`/cases/${item.id}\\?image=${second.id}$`));
  await expect(thumbs.nth(1)).toBeFocused();

  expect(details.canComment).toBe(true);
  const discussion = page.getByTestId('discussion');
  await expect(discussion.getByTestId('comment')).toHaveCount(details.comments.length);
  const text = `Synthetic comment ${Date.now()}\nsecond line`;
  await discussion.getByLabel('Write a comment').fill(text);
  await discussion.getByRole('button', { name: 'Send' }).click();
  await expect(discussion.getByTestId('comment')).toHaveCount(details.comments.length + 1);
  await expect(discussion.getByTestId('comment').last()).toContainText('second line');
  await expect(discussion.getByLabel('Write a comment')).toHaveValue('');

  // The same test runs in the other browser at the same time, on the same case: find the comment by its text.
  await page.reload();
  const firstLine = text.slice(0, text.indexOf('\n'));
  await expect(page.getByTestId('discussion').getByTestId('comment').filter({ hasText: firstLine })).toHaveCount(1);
  const after = (await api<Details>(page, `/api/cases/${item.id}`)).body;
  expect(after.comments.some((c) => c.text === text)).toBe(true);
});

test('admin: an empty comment is not sent', async ({ page }) => {
  await signIn(page, seededAdmin());
  const { item } = await findCaseWithImages(page);
  const posts: string[] = [];
  page.on('request', (r) => {
    if (r.method() === 'POST' && r.url().includes('/comments')) posts.push(r.url());
  });
  await page.goto(`/cases/${item.id}`);
  const discussion = page.getByTestId('discussion');
  await discussion.getByLabel('Write a comment').fill('   ');
  await discussion.getByRole('button', { name: 'Send' }).click();

  await expect(discussion.getByText('Please fill in this field.')).toBeVisible();
  await expect(discussion.getByLabel('Write a comment')).toBeFocused();
  expect(posts).toEqual([]);
});

test('dev-member: sees the Own group only; an Inherit-group case and group give the normal "page not found"', async ({ page, browser }) => {
  // What the admin sees, from the admin's own answers.
  const adminContext = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });
  const adminPage = await adminContext.newPage();
  await signIn(adminPage, seededAdmin());
  const adminGroups = (await api<Group[]>(adminPage, '/api/groups')).body;
  const inherits = adminGroups.filter((g) => g.membershipMode === 'Inherit');
  expect(inherits.length, 'the admin sees an Inherit group').toBeGreaterThan(0);
  // Other specs add empty Inherit groups: take the first one that has a published case.
  let inherit: Group | undefined;
  let inheritCase: Item | undefined;
  for (const candidate of inherits) {
    inheritCase = (await casesOf(adminPage, candidate.id)).find((c) => c.state === 'Published');
    if (inheritCase) {
      inherit = candidate;
      break;
    }
  }

  expect(inheritCase, 'an Inherit group has a published case').toBeTruthy();
  await adminContext.close();

  await signIn(page, seededMember());
  const groups = (await api<Group[]>(page, '/api/groups')).body;
  expect(groups.map((g) => g.membershipMode)).toEqual(['Own']);
  const own = groups[0] as Group;
  await page.getByTestId('nav-groups').click();
  const mine = page.getByTestId('my-groups-table');
  await expect(mine.locator('tbody tr')).toHaveCount(1);
  await expect(mine.getByRole('link', { name: own.name, exact: true })).toBeVisible();
  await expect(mine.getByRole('link', { name: inherit!.name, exact: true })).toHaveCount(0);

  await page.goto(`/cases/${inheritCase!.id}`);
  await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();
  await expect(page.getByText(inheritCase!.title)).toHaveCount(0);
  await expect(page).toHaveURL(new RegExp(`/cases/${inheritCase!.id}$`));
  await expect(page).toHaveTitle('Page not found · iPath');

  await page.goto(`/groups/${inherit!.id}`);
  await expect(page.getByRole('heading', { level: 1, name: 'Page not found' })).toBeVisible();

  // The Own group's list holds only what the API gives this account.
  await page.goto('/my/groups');
  await page.getByTestId('my-groups-table').getByRole('link', { name: own.name, exact: true }).click();
  await expect(page.getByTestId('case-list').locator('.crow')).toHaveCount((await casesOf(page, own.id)).length);
});

test('a signed-out visitor who opens a case address is sent to sign in', async ({ page }) => {
  await page.goto('/cases/01a19164-7391-77ca-bb94-be89f47efc70');
  await expect(page).toHaveURL(/\/login$/);
});

async function findLegacyHtmlCase(page: Page): Promise<Details> {
  for (const group of (await api<Group[]>(page, '/api/groups')).body) {
    for (const item of await casesOf(page, group.id)) {
      const details = (await api<Details>(page, `/api/cases/${item.id}`)).body;
      if (details.descriptionFormat === 'LegacyHtml') return details;
    }
  }
  throw new Error('no LegacyHtml case visible to the admin');
}

test('LegacyHtml: the server\'s sanitised HTML is rendered as markup', async ({ page }) => {
  await signIn(page, seededAdmin());
  const legacy = await findLegacyHtmlCase(page);
  await page.goto(`/cases/${legacy.id}`);

  const description = page.getByTestId('description');
  const elements = await description.evaluate((el) => el.querySelectorAll('*').length);
  expect(elements, 'the HTML is rendered as elements, not shown as text').toBeGreaterThan(0);
  await expect(description).not.toContainText('<');
});

test('LegacyHtml: a script and an onerror handler in the answer render no script and no handler', async ({ page }) => {
  await signIn(page, seededAdmin());
  const legacy = await findLegacyHtmlCase(page);
  const hostile = '<p>Kept synthetic text</p><img src="x" onerror="window.__pwned = 1"><script>window.__pwned = 2</script>'
    + '<a href="javascript:window.__pwned = 3">a link</a><b onclick="window.__pwned = 4">bold</b>';
  await page.route(`**/api/cases/${legacy.id}`, async (route) => {
    const response = await route.fetch();
    const body = await response.json();
    await route.fulfill({ response, json: { ...body, description: hostile } });
  });

  await page.goto(`/cases/${legacy.id}`);
  const description = page.getByTestId('description');
  await expect(description).toContainText('Kept synthetic text');
  await expect(description.locator('b')).toHaveText('bold');
  expect(await description.evaluate((el) => ({
    scripts: el.querySelectorAll('script').length,
    images: el.querySelectorAll('img').length,
    handlers: [...el.querySelectorAll('*')].filter((e) => [...e.attributes].some((a) => a.name.startsWith('on'))).length,
    jsLinks: [...el.querySelectorAll('a')].filter((a) => /^\s*javascript:/i.test(a.getAttribute('href') ?? '')).length,
  }))).toEqual({ scripts: 0, images: 0, handlers: 0, jsLinks: 0 });
  await description.getByText('bold').click();
  await page.waitForTimeout(300);
  expect(await page.evaluate(() => (window as unknown as { __pwned?: number }).__pwned)).toBeUndefined();
});

// UI P1.1: the first case the admin sees with a folder that holds a subfolder (seed-dev has one), from the API's answers.
async function findCaseWithSubfolder(page: Page): Promise<Details> {
  for (const group of (await api<Group[]>(page, '/api/groups')).body) {
    for (const item of await casesOf(page, group.id)) {
      const details = (await api<Details>(page, `/api/cases/${item.id}`)).body;
      if (foldersOf(details.documents).some((f) => foldersOf(f.children).length > 0)) return details;
    }
  }
  throw new Error('no case with a folder and a subfolder visible to the admin');
}

test('folders: open a folder and a subfolder, the breadcrumb, the viewer inside a folder, reload, Back, the root', async ({ page }) => {
  await signIn(page, seededAdmin());
  const details = await findCaseWithSubfolder(page);
  const folder =foldersOf(details.documents).find((f) => foldersOf(f.children).length > 0) as DocumentNode;
  const subfolder = foldersOf(folder.children)[0] as DocumentNode;
  const folderImages = imagesOf(folder.children);
  expect(folderImages.length, 'the folder holds an image').toBeGreaterThan(0);

  await page.goto(`/cases/${details.id}`);
  const gallery = page.getByTestId('gallery');
  const breadcrumb = page.getByTestId('breadcrumb');
  await expect(page.getByRole('heading', { level: 1, name: details.title })).toBeVisible();
  await expect(breadcrumb).toHaveCount(0);
  await expect(gallery.locator('.gtiles .th')).toHaveCount(imagesOf(details.documents).length);
  await expect(gallery.locator('.gtiles .ft')).toHaveCount(foldersOf(details.documents).length);
  const summary = summaryOf(folder.children);
  const folderTile = gallery.getByRole('link', { name: new RegExp(`^Open the folder ${literal(folder.title!)} \\(${literal(summary)}\\)$`) });
  await expect(folderTile).toContainText(folder.title!);
  await expect(folderTile).toContainText(summary);

  // Into the folder: its contents in order, the breadcrumb, its description.
  await folderTile.click();
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}\\?folder=${folder.id}$`));
  await expect(breadcrumb.getByRole('listitem')).toHaveText(['Images', folder.title!]);
  await expect(breadcrumb.locator('[aria-current="page"]')).toHaveText(folder.title!);
  await expect(breadcrumb.locator('[aria-current="page"]')).toBeFocused();
  if (folder.description) await expect(page.getByTestId('folder-description')).toHaveText(folder.description);
  await expect(gallery.locator('.gtiles .th')).toHaveCount(folderImages.length);
  await expect(gallery.locator('.gtiles [data-tile]')).toHaveCount(folder.children.length);

  // The image view counts the images of this folder only; Up returns to the folder with the image highlighted.
  await gallery.locator('.gtiles .th').first().click();
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}/images/${folderImages[0]!.id}$`));
  await expect(page.getByTestId('slide-viewer')).toHaveAttribute('data-opened', 'true');
  await expect(page.getByTestId('image-position')).toContainText(`1 / ${folderImages.length}`);
  await page.keyboard.press('u');
  await expect(page).toHaveURL(new RegExp(`\\?folder=${folder.id}&image=${folderImages[0]!.id}$`));
  await expect(gallery.locator(`[data-image="${folderImages[0]!.id}"]`)).toBeFocused();
  await expect(gallery.locator(`[data-image="${folderImages[0]!.id}"]`)).toHaveClass(/\bhl\b/);

  // Into the subfolder, and a reload keeps the place.
  await gallery.getByRole('link', { name: new RegExp(`^Open the folder ${literal(subfolder.title!)} `) }).click();
  await expect(page).toHaveURL(new RegExp(`\\?folder=${subfolder.id}$`));
  await expect(breadcrumb.getByRole('listitem')).toHaveText(['Images', folder.title!, subfolder.title!]);
  await page.reload();
  await expect(breadcrumb.getByRole('listitem')).toHaveText(['Images', folder.title!, subfolder.title!]);
  await expect(gallery.locator('.gtiles .th')).toHaveCount(imagesOf(subfolder.children).length);

  // Up is the parent folder; the focus lands on the folder just left. Back returns to the subfolder.
  await page.getByTestId('browse-up').click();
  await expect(page).toHaveURL(new RegExp(`\\?folder=${folder.id}$`));
  await expect(gallery.locator(`[data-folder="${subfolder.id}"]`)).toBeFocused();
  await page.goBack();
  await expect(page).toHaveURL(new RegExp(`\\?folder=${subfolder.id}$`));
  await expect(breadcrumb.locator('[aria-current="page"]')).toHaveText(subfolder.title!);

  await breadcrumb.getByRole('link', { name: 'Images', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}$`));
  await expect(breadcrumb).toHaveCount(0);
  await expect(gallery.locator('.gtiles .ft')).toHaveCount(foldersOf(details.documents).length);
});

test('folders: an unknown folder in the address falls back to the case root', async ({ page }) => {
  await signIn(page, seededAdmin());
  const details = await findCaseWithSubfolder(page);
  await page.goto(`/cases/${details.id}?folder=01a19164-7391-77ca-bb94-be89f47efc70`);
  await expect(page).toHaveURL(new RegExp(`/cases/${details.id}$`));
  await expect(page.getByTestId('breadcrumb')).toHaveCount(0);
  await expect(page.getByTestId('gallery').locator('.gtiles [data-tile]')).toHaveCount(details.documents.length);
});

test('case pages on the desktop: the sidebar is expanded like elsewhere; ☰ folds it to the rail and back, the choice survives a reload', async ({ page }) => {
  await signIn(page, seededAdmin());
  const { group, item } = await findCaseWithImages(page);
  const sidebar = page.getByTestId('sidebar');

  await page.goto(`/groups/${group.id}`);
  expect((await sidebar.boundingBox())?.width).toBe(264);

  // On a page taller than the window, the sidebar runs the full height and its content stays in view.
  await page.setViewportSize({ width: 1280, height: 420 });
  await expect(page.getByTestId('case-list')).toBeVisible();
  const heights = await page.evaluate(() => {
    window.scrollTo(0, document.documentElement.scrollHeight);
    const side = document.querySelector('[data-testid="sidebar"]')!.getBoundingClientRect();
    const inner = document.querySelector('[data-testid="sidebar"] .side-in')!.getBoundingClientRect();
    return { page: document.documentElement.scrollHeight, window: innerHeight, side: side.height, sideBottom: side.bottom, innerTop: inner.top };
  });
  expect(heights.page, 'the list page is taller than the window').toBeGreaterThan(heights.window);
  expect(heights.side, 'the background runs the full page height below the app bar').toBeGreaterThanOrEqual(heights.page - 57);
  expect(heights.sideBottom).toBeGreaterThanOrEqual(heights.window - 1);
  expect(Math.abs(heights.innerTop - 56), 'the content starts below the app bar (Firefox rounds to a half pixel)').toBeLessThanOrEqual(1);
  await page.setViewportSize({ width: 1280, height: 800 });

  await page.goto(`/cases/${item.id}`);
  await expect(page.getByRole('heading', { level: 1, name: item.title })).toBeVisible();
  expect((await sidebar.boundingBox())?.width).toBe(264);
  // The four blocks of the case page share one left edge.
  const edges = await Promise.all(
    [page.getByTestId('case-header'), page.getByTestId('case-clinical'), page.getByTestId('gallery'), page.getByTestId('discussion')]
      .map(async (block) => Math.round((await block.boundingBox())?.x ?? -1)),
  );
  expect(new Set(edges).size, `left edges ${edges.join(', ')}`).toBe(1);

  // ☰ folds the sidebar to the 60 px rail and back; the choice is kept for every page and survives a reload.
  const toggle = page.getByRole('button', { name: 'Navigation' });
  await expect(toggle).toHaveAttribute('aria-expanded', 'true');
  await toggle.click();
  await expect.poll(async () => (await sidebar.boundingBox())?.width).toBe(60);
  await expect(toggle).toHaveAttribute('aria-expanded', 'false');
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: item.title })).toBeVisible();
  expect((await sidebar.boundingBox())?.width).toBe(60);
  await page.goto(`/groups/${group.id}`);
  await expect.poll(async () => (await sidebar.boundingBox())?.width).toBe(60);
  await toggle.click();
  await expect.poll(async () => (await sidebar.boundingBox())?.width).toBe(264);
  await expect(toggle).toHaveAttribute('aria-expanded', 'true');
});

// "3 images", "2 images · 1 folder", as the gallery counts a folder's contents.
function summaryOf(nodes: DocumentNode[]) {
  const n = (kind: string) => nodes.filter((c) => c.kind === kind).length;
  const part = (count: number, one: string, many: string) => (count === 0 ? null : `${count} ${count === 1 ? one : many}`);
  return [part(n('Image'), 'image', 'images'), part(n('Folder'), 'folder', 'folders'), part(n('ExternalSlide'), 'whole-slide image', 'whole-slide images')]
    .filter(Boolean).join(' · ') || 'empty';
}

function literal(text: string) {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}
