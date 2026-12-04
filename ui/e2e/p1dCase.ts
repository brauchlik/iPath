import { expect, type Page } from '@playwright/test';
import { isSeedCase } from './seedCases';

// P1d: a seed-dev case dressed with the shapes the legacy import brings (synthetic values and hosts only), by changing
// the API's answer for that one case: an HTML description with links, an external slide, an image without its original,
// the old type and a blind discussion. Everything else (ids, images, addresses) comes from the real answer.
export const dressedHtml = '<p><strong>Synthetic</strong> description with a <a href="https://slides.example.org/view?id=1" '
  + 'target="_self" title="trust me">viewer link</a>, a <a href="javascript:window.__pwned = 1">script link</a> and a bare '
  + 'address https://wsi.example.com/s/2.</p><ul><li>One</li><li>Two</li></ul>';

interface Answer {
  id: string;
  images: { id: string; available: boolean }[];
  documents: { id: string; kind: string; title?: string | null; image: { id: string } | null; children: unknown[]; externalSlide: unknown }[];
  [key: string]: unknown;
}

export async function findCaseIdWithImages(page: Page): Promise<string> {
  const groups = await page.evaluate(async () => (await fetch('/api/groups')).json()) as { id: string }[];
  for (const group of groups) {
    const list = await page.evaluate(async (g) => (await fetch(`/api/groups/${g}/cases?page=1&pageSize=100`)).json(), group.id) as {
      items: { id: string; state: string }[];
    };
    for (const item of list.items.filter((c) => c.state === 'Published')) {
      const details = await page.evaluate(async (id) => (await (await fetch(`/api/cases/${id}`)).json()) as { title: string; images: unknown[]; documents: { kind: string }[] }, item.id);
      if (isSeedCase(details) && details.images.length >= 2 && details.documents.every((d) => d.kind !== 'Folder')) return item.id;
    }
  }

  throw new Error('no published seed case with two images and no folder');
}

export async function dressCase(page: Page, caseId: string, options: { blind?: boolean } = {}) {
  await page.route(`**/api/cases/${caseId}`, async (route) => {
    if (route.request().method() !== 'GET') return route.fallback();
    const response = await route.fetch();
    const body = await response.json() as Answer;
    const lastImage = body.images.at(-1);
    const images = body.images.map((image) => (image.id === lastImage?.id ? { ...image, available: false } : image));
    const documents = body.documents.map((node) => (node.image && node.image.id === lastImage?.id
      ? { ...node, image: { ...node.image, available: false } }
      : node));
    documents.splice(1, 0, {
      id: '00000000-0000-7000-8000-00000000d51d', kind: 'ExternalSlide', title: 'Synthetic slide', image: null, children: [],
      externalSlide: { url: 'https://slides.example.org/viewer?id=7', host: 'slides.example.org' },
    });
    const comments = options.blind ? [] : [
      ...(body.comments as unknown[]),
      {
        id: '00000000-0000-7000-8000-00000000c0de', author: { userId: '00000000-0000-7000-8000-000000000001', userName: 'synthetic-reader', city: null },
        text: 'See (https://wsi.example.com/s/3) on the second level.', postedOn: '2026-10-30T10:00:00Z', documentId: images[0]?.id ?? null,
        locked: true, canEdit: false, editableUntil: null, canLock: false,
      },
    ];
    await route.fulfill({
      response,
      json: {
        ...body, descriptionFormat: 'LegacyHtml', description: dressedHtml, legacyType: '12-26', images, documents,
        comments, commentsHidden: options.blind ?? false, commentCount: comments.length,
        blindOpinions: options.blind ?? false, hiddenOpinionCount: options.blind ? 3 : 0, canRevealOpinions: false,
      },
    });
  });
}

// A second community with a group whose name is far longer than the sidebar.
export const longGroupName = 'Synthetic consultation group with a very long name that never fits into the sidebar';

export async function addLongGroup(page: Page) {
  await page.route('**/api/groups', async (route) => {
    if (route.request().method() !== 'GET') return route.fallback();
    const response = await route.fetch();
    const groups = await response.json() as unknown[];
    await route.fulfill({
      response,
      json: [...groups, {
        id: '00000000-0000-7000-8000-0000000000aa', name: longGroupName, communityId: '00000000-0000-7000-8000-0000000000bb',
        communityName: 'Synthetic second community with a long name', communitySlug: 'synthetic-second', membershipMode: 'Own',
        access: { isMember: true, isModerator: false, canManage: false },
      }],
    });
  });
}

export async function expectNoSidewaysScroll(page: Page) {
  const sizes = await page.getByTestId('sidebar').locator('.side-in').evaluate((el) => ({ scroll: el.scrollWidth, client: el.clientWidth }));
  expect(sizes.scroll, 'the sidebar never scrolls sideways').toBeLessThanOrEqual(sizes.client);
}
