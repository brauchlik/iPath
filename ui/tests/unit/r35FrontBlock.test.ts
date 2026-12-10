// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApp, type App } from 'vue';
const flushPromises = () => new Promise((resolve) => setTimeout(resolve, 0));

const getContentPage = vi.fn();
vi.mock('../../src/api/news', () => ({ getContentPage: (...a: unknown[]) => getContentPage(...a) }));

const { default: FrontPageBlock } = await import('../../src/components/FrontPageBlock.vue');

const mounted: { app: App; root: HTMLElement }[] = [];

async function mount() {
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(FrontPageBlock);
  app.mount(root);
  mounted.push({ app, root });
  await flushPromises();
  return root;
}

afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  getContentPage.mockReset();
});

describe('FrontPageBlock', () => {
  it('shows the headline and the rendered text when the front page is set', async () => {
    getContentPage.mockResolvedValue({ ok: true, data: { id: '1', name: 'front', title: 'Welcome to iPath', body: 'Experts **answer**', version: 'v', modifiedOn: '2026-11-14T00:00:00Z' } });
    const root = await mount();
    expect(root.querySelector('[data-testid="front-block-title"]')?.textContent).toBe('Welcome to iPath');
    expect(root.querySelector('[data-testid="front-block-text"] strong')?.textContent).toBe('answer');
  });

  it('has no edit button: editing the front page stays under Admin > Content', async () => {
    getContentPage.mockResolvedValue({ ok: true, data: { id: '1', name: 'front', title: 'T', body: 'Hi', version: 'v', modifiedOn: '2026-11-14T00:00:00Z' } });
    const root = await mount();
    expect(root.querySelector('[data-testid="edit-front"]')).toBeNull();
    expect(root.querySelector('a, button')).toBeNull();
  });

  it('strips scripts from the text', async () => {
    getContentPage.mockResolvedValue({ ok: true, data: { id: '1', name: 'front', title: 'T', body: 'Hi\n\n<script>window.x = 1</script>', version: 'v', modifiedOn: '2026-11-14T00:00:00Z' } });
    const root = await mount();
    expect(root.querySelector('script')).toBeNull();
  });

  it('renders nothing, not even an empty card, when there is no front page', async () => {
    getContentPage.mockResolvedValue({ ok: false, error: { code: 'Page.NotFound' } });
    const root = await mount();
    expect(root.querySelector('[data-testid="front-block"]')).toBeNull();
    expect(root.querySelector('h2')).toBeNull();
    expect(root.innerHTML.replace(/<!--.*?-->/g, '')).toBe('');
  });
});
