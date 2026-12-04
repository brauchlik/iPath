// @vitest-environment jsdom
/* eslint-disable vue/one-component-per-file */
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, defineComponent, h, nextTick, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { contentErrorKey } from '../../src/content/contentErrors';
import { newestFreshId, visibilityOf } from '../../src/news/newsDisplay';
import type { NewsItem } from '../../src/api/news';

const routeState = { params: { name: 'x' } as Record<string, string> };
const getNews = vi.fn();
const saveNews = vi.fn();
const getContentPage = vi.fn();
vi.mock('../../src/api/news', () => ({ getNews: (...a: unknown[]) => getNews(...a), saveNews: (...a: unknown[]) => saveNews(...a), getContentPage: (...a: unknown[]) => getContentPage(...a) }));
vi.mock('vue-router', () => ({ useRoute: () => routeState }));
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me: { value: null } }) }));
vi.mock('../../src/components/PublicLayout.vue', () => ({ default: defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) }) }));
vi.mock('../../src/components/AppShell.vue', () => ({ default: defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) }) }));
vi.mock('../../src/api/admin', () => ({ listCommunities: async () => ({ ok: true, data: [] }) }));

const { default: NewsList } = await import('../../src/components/NewsList.vue');
const { default: ContentPageView } = await import('../../src/pages/ContentPage.vue');
const { default: MarkdownView } = await import('../../src/components/MarkdownView.vue');

const item = (id: string, over: Partial<NewsItem> = {}): NewsItem => ({
  id, title: `Title ${id}`, body: 'Some **text**', publishedOn: '2026-11-06T09:00:00Z', pinned: false, audience: 'Public', communityId: null, communityName: null,
  version: `v-${id}`, authorName: null, ...over,
});

const mounted: { app: App; root: HTMLElement }[] = [];
const messages = {
  news: { title: 'News', new: 'new', signedInOnly: 'Signed-in only', communityOnly: '{name} members only', addNews: 'Add news', edit: 'Edit', pin: 'Pin', unpin: 'Unpin', allNews: 'All news', showMore: 'More', empty: 'No news yet.', readMore: 'Read more', showLess: 'Less', signature: 'The iPath team' },
  common: { error: { generic: 'Error' } },
  content: { error: { Conflict: { Concurrency: 'Stale' } } },
};

beforeEach(() => {
  vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} });
  getNews.mockReset();
  saveNews.mockReset();
});
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  vi.unstubAllGlobals();
});

async function mount(component: object, props: Record<string, unknown>) {
  const root = document.createElement('div');
  document.body.append(root);
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: messages } });
  const app = createApp({ render: () => h(component as never, props) });
  app.component('RouterLink', defineComponent({ props: { to: { type: String, default: '' } }, setup: (p, { slots }) => () => h('a', { href: p.to, 'data-link': 'router' }, slots.default?.()) }));
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await vi.waitFor(() => expect(root.querySelector('.news, .md')).not.toBeNull());
  await nextTick();
  await new Promise((resolve) => setTimeout(resolve, 0));
  return root;
}

describe('MarkdownView', () => {
  it('MarkdownView_HostileSource_RendersInertMarkup', async () => {
    const root = await mount(MarkdownView, { source: '<script>alert(1)</script>[x](javascript:alert(1)) ![p](https://tracker.example/p.gif) **ok**' });

    expect(root.querySelectorAll('script, img, iframe')).toHaveLength(0);
    // The javascript: link is plain text; the image became an ordinary external link that nothing fetches.
    expect([...root.querySelectorAll('a')].map((a) => a.getAttribute('href'))).toEqual(['https://tracker.example/p.gif']);
    expect(root.querySelector('strong')?.textContent).toBe('ok');
    expect(root.querySelector('.md')).not.toBeNull();
  });
});

describe('NewsList', () => {
  it('NewsList_Items_RenderedThroughTheOneRenderer', async () => {
    getNews.mockResolvedValue({ ok: true, data: { items: [item('a', { body: '<img src=x onerror=alert(1)> [s](https://example.org) tail' })], page: 1, pageSize: 5, totalCount: 1 } });

    const root = await mount(NewsList, { limit: 5 });

    expect(root.querySelector('[data-testid="news-a"] img')).toBeNull();
    const anchor = root.querySelector('[data-testid="news-a"] a') as HTMLAnchorElement;
    expect(anchor.getAttribute('rel')).toBe('noopener noreferrer');
    expect(root.querySelector('[data-testid="news-a"]')?.textContent).toContain('<img src=x onerror=alert(1)>');
  });

  it('NewsList_Reader_HasNoAdminTools', async () => {
    getNews.mockResolvedValue({ ok: true, data: { items: [item('a')], page: 1, pageSize: 5, totalCount: 1 } });

    const root = await mount(NewsList, { limit: 5 });

    expect(root.querySelector('[data-testid="news-add"], [data-testid="news-edit"], [data-testid="news-pin"]')).toBeNull();
  });

  it('NewsList_Admin_HasAddEditAndPinPerItem', async () => {
    getNews.mockResolvedValue({ ok: true, data: { items: [item('a'), item('b')], page: 1, pageSize: 5, totalCount: 2 } });

    const root = await mount(NewsList, { limit: 5, admin: true });

    expect(root.querySelector('[data-testid="news-add"]')).not.toBeNull();
    expect(root.querySelectorAll('[data-testid="news-edit"]')).toHaveLength(2);
    expect(root.querySelectorAll('[data-testid="news-pin"]')).toHaveLength(2);
  });

  it('NewsList_Pin_SendsTheItemsVersionAndFlipsPinned', async () => {
    getNews.mockResolvedValue({ ok: true, data: { items: [item('a', { audience: 'SignedIn' })], page: 1, pageSize: 5, totalCount: 1 } });
    saveNews.mockResolvedValue({ ok: true, data: item('a') });
    const root = await mount(NewsList, { limit: 5, admin: true });

    (root.querySelector('[data-testid="news-pin"]') as HTMLButtonElement).click();
    await vi.waitFor(() => expect(saveNews).toHaveBeenCalled());

    expect(saveNews).toHaveBeenCalledWith('a', 'v-a', { title: 'Title a', body: 'Some **text**', audience: 'SignedIn', communityId: null, pinned: true });
  });

  it('NewsList_PinRefused_SaysSo', async () => {
    getNews.mockResolvedValue({ ok: true, data: { items: [item('a')], page: 1, pageSize: 5, totalCount: 1 } });
    saveNews.mockResolvedValue({ ok: false, status: 409, code: 'Conflict.Concurrency', errors: {} });
    const root = await mount(NewsList, { limit: 5, admin: true });

    (root.querySelector('[data-testid="news-pin"]') as HTMLButtonElement).click();

    await vi.waitFor(() => expect(root.querySelector('[data-testid="news-pin-failed"]')).not.toBeNull());
  });

  it('NewsList_MoreThanTheLimit_LinksToAllNews', async () => {
    getNews.mockResolvedValue({ ok: true, data: { items: [item('a')], page: 1, pageSize: 1, totalCount: 7 } });

    const root = await mount(NewsList, { limit: 1 });

    expect(root.querySelector('[data-testid="news-all"]')?.getAttribute('href')).toBe('/news');
  });

  it('NewsList_Empty_SaysNoNewsYet', async () => {
    getNews.mockResolvedValue({ ok: true, data: { items: [], page: 1, pageSize: 5, totalCount: 0 } });

    const root = await mount(NewsList, { limit: 5 });

    expect(root.querySelector('[data-testid="news-empty"]')?.textContent).toBe('No news yet.');
  });

  it('NewsList_CommunityItem_ShowsTheMembersOnlyBadge', async () => {
    getNews.mockResolvedValue({ ok: true, data: { items: [item('a', { audience: 'SignedIn', communityId: 'c1', communityName: 'Bone tumours' })], page: 1, pageSize: 5, totalCount: 1 } });

    const root = await mount(NewsList, { limit: 5 });

    expect(root.querySelector('.badge')?.textContent).toBe('Bone tumours members only');
  });
});

describe('newsDisplay', () => {
  const entry = (id: string, publishedOn: string, pinned = false) => ({ id, publishedOn, pinned });

  it.each([
    ['2026-10-31T12:00:00Z', 'a'],
    ['2026-11-07T00:00:00Z', 'a'],
    ['2026-11-07T00:00:01Z', null],
  ])('newestFreshId_At%s_Returns%s', (now, expected) => {
    expect(newestFreshId([entry('a', '2026-10-31T00:00:00Z'), entry('b', '2026-10-30T00:00:00Z')], new Date(now))).toBe(expected);
  });

  it('newestFreshId_PinnedOldItemFirst_StillTheNewestByDate', () => {
    expect(newestFreshId([entry('old', '2026-01-01T00:00:00Z', true), entry('new', '2026-11-05T00:00:00Z')], new Date('2026-11-06T00:00:00Z'))).toBe('new');
  });

  it('newestFreshId_NoItems_ReturnsNull', () => {
    expect(newestFreshId([], new Date())).toBeNull();
  });

  it.each([
    [{ audience: 'Public', communityId: null }, 'public'],
    [{ audience: 'SignedIn', communityId: null }, 'signedIn'],
    [{ audience: 'SignedIn', communityId: 'c' }, 'community'],
    [{ audience: 'Public', communityId: 'c' }, 'community'],
  ] as const)('visibilityOf_%j_Is%s', (input, kind) => {
    expect(visibilityOf(input)).toBe(kind);
  });
});

describe('contentErrorKey', () => {
  it.each([
    [{ ok: false, status: 409, code: 'Conflict.Concurrency', errors: {} }, 'content.error.Conflict.Concurrency'],
    [{ ok: false, status: 400, code: 'Page.Reserved', errors: {} }, 'content.error.Page.Reserved'],
    [{ ok: false, status: 400, code: 'News.CommunityNeedsSignedIn', errors: {} }, 'content.error.News.CommunityNeedsSignedIn'],
    [{ ok: false, status: 503, code: 'System.ReadOnly', errors: {} }, 'content.error.readOnly'],
    [{ ok: false, status: 0, code: null, errors: {} }, 'common.error.network'],
    [{ ok: false, status: 500, code: 'Something.Else', errors: {} }, 'common.error.generic'],
  ] as const)('contentErrorKey_%j_Is%s', (failure, key) => {
    expect(contentErrorKey(failure as never)).toBe(key);
  });
});

describe('ContentPage name check (m5)', () => {
  it.each([['..'], ['.'], ['a/b'], ['A B'], ['-x'], ['x-'], ['a--b'], ['x'.repeat(41)], ['']])('ContentPage_InvalidName_%j_NotFoundWithoutAFetch', async (name) => {
    routeState.params = { name };
    getContentPage.mockReset();
    const root = document.createElement('div');
    document.body.append(root);
    const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: { common: { notFound: { title: 'Page not found', text: 't' }, loading: 'Loading', error: { generic: 'Error' } } } } });
    const app = createApp({ render: () => h(ContentPageView) });
    app.use(i18n).mount(root);
    mounted.push({ app, root });
    await nextTick();

    expect(root.querySelector('h1')?.textContent).toBe('Page not found');
    expect(getContentPage).not.toHaveBeenCalled();
  });

  it('ContentPage_ValidName_IsLowerCasedAndFetched', async () => {
    routeState.params = { name: 'Imprint-2' };
    getContentPage.mockReset();
    getContentPage.mockResolvedValue({ ok: true, status: 200, data: { name: 'imprint-2', title: 'Imprint', body: 'x', version: '1' } });
    const root = document.createElement('div');
    document.body.append(root);
    const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: { common: { loading: 'L' } } } });
    const app = createApp({ render: () => h(ContentPageView) });
    app.use(i18n).mount(root);
    mounted.push({ app, root });
    await vi.waitFor(() => expect(root.querySelector('[data-testid="content-title"]')?.textContent).toBe('Imprint'));

    expect(getContentPage).toHaveBeenCalledWith('imprint-2');
  });
});
