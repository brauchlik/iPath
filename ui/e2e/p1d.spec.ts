import { expect, test } from '@playwright/test';
import { seededAdmin, signInThroughUi } from './helpers';
import { addLongGroup, dressCase, expectNoSidewaysScroll, findCaseIdWithImages, longGroupName } from './p1dCase';

// P1d: legacy links, external slides, the image placeholder, the old type, blind opinions and the sidebar (the maintainer's trial
// review). The case is a seed-dev case found through the API, its answer dressed with synthetic legacy shapes.
test.use({ viewport: { width: 1280, height: 800 }, locale: 'en-GB' });

test.beforeEach(async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/login');
  await signInThroughUi(page, admin.email, admin.password);
  await expect(page.getByRole('heading', { level: 1, name: /^Welcome/ })).toBeVisible();
});

test('links in legacy HTML open in a new tab with the host as title and the external mark; other schemes are text', async ({ page }) => {
  const caseId = await findCaseIdWithImages(page);
  await dressCase(page, caseId);
  await page.goto(`/cases/${caseId}`);

  const description = page.getByTestId('description');
  const viewer = description.getByRole('link', { name: 'viewer link' });
  await expect(viewer).toHaveAttribute('href', 'https://slides.example.org/view?id=1');
  await expect(viewer).toHaveAttribute('target', '_blank');
  await expect(viewer).toHaveAttribute('rel', 'noopener noreferrer');
  await expect(viewer).toHaveAttribute('title', 'slides.example.org');
  const mark = (link: typeof viewer) => link.evaluate((a) => getComputedStyle(a, '::after').content);
  expect(await mark(viewer)).toMatch(/^"↗"/);
  await expect(description.getByText('script link')).toBeVisible();
  expect(await description.locator('a').evaluateAll((links) => links.filter((a) => !/^https?:/.test(a.getAttribute('href') ?? '')).length)).toBe(0);
  const bare = description.getByRole('link', { name: 'wsi.example.com' });
  await expect(bare).toHaveAttribute('href', 'https://wsi.example.com/s/2');
  await expect(bare).toHaveAttribute('rel', 'noopener noreferrer');
  await expect(description).toContainText('wsi.example.com.');
  expect(await mark(bare)).toMatch(/^"↗"/);
});

test('external slide tile, image placeholder, old type and a link in a comment', async ({ page }) => {
  const caseId = await findCaseIdWithImages(page);
  await dressCase(page, caseId);
  await page.goto(`/cases/${caseId}`);

  const slide = page.getByTestId('slide-tile');
  await expect(slide).toContainText('WSI · slides.example.org');
  await expect(slide).toHaveAttribute('href', 'https://slides.example.org/viewer?id=7');
  await expect(slide).toHaveAttribute('target', '_blank');
  await expect(slide).toHaveAttribute('rel', 'noopener noreferrer');
  await expect(page.getByTestId('gallery').getByTestId('image-unavailable').first()).toContainText('Image not available');
  await expect(page.getByTestId('case-header')).toContainText('Type (old)');
  await expect(page.getByTestId('case-header')).toContainText('12-26');

  const comment = page.getByTestId('comment').last();
  const link = comment.getByRole('link', { name: 'wsi.example.com' });
  await expect(link).toHaveAttribute('href', 'https://wsi.example.com/s/3');
  await expect(link).toHaveAttribute('title', 'https://wsi.example.com/s/3');
  await expect(comment).toContainText('See (wsi.example.com) on the second level.');
  expect(await link.evaluate((a) => getComputedStyle(a, '::after').content)).toMatch(/^"↗"/);
  await expect(comment.getByTestId('comment-on-image')).toHaveText('on image 1');
});

test('blind opinions: the hidden opinions are counted, the opinion box stays', async ({ page }) => {
  const caseId = await findCaseIdWithImages(page);
  await dressCase(page, caseId, { blind: true });
  await page.goto(`/cases/${caseId}`);

  const discussion = page.getByTestId('discussion');
  await expect(discussion.getByTestId('opinions-hint')).toContainText('3 opinions are hidden until you give yours.');
  await expect(discussion.getByTestId('hidden-count')).toHaveText('· 3 hidden');
  await expect(discussion.getByTestId('comment')).toHaveCount(0);
  await expect(discussion.getByText('No comments yet.')).toHaveCount(0);
  await expect(discussion.getByLabel('Your opinion')).toBeVisible();
});

// Groups are no longer in the sidebar: a long group name is wrapped in the My groups table, never a sideways scroll.
for (const width of [1280, 390]) {
  test(`my groups at ${width}: a long group name never gives a sideways scroll`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await addLongGroup(page);
    await page.goto('/my/groups');

    await expect(page.getByTestId('my-groups-table').getByRole('link', { name: new RegExp(longGroupName) })).toBeVisible();
    await expectNoSidewaysScroll(page);
  });
}
