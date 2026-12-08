// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import { unflatten } from '../../src/i18n/locale';
import BuildLine from '../../src/components/BuildLine.vue';
import type { SystemStatus } from '../../src/api/system';
import { SOURCE_CODE_URL } from '../../src/content/sourceCode';
import { useSystemStatus } from '../../src/session/useSystemStatus';

// VERSION2: the build line of the About page and Admin > System: "Version X · build <commit> · built <date time> UTC", and the web UI line only when it differs.
const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

function render(status: Partial<SystemStatus>) {
  useSystemStatus().value = { readOnly: false, readOnlyMessage: null, activeLanguages: null, contactAddress: null, uiBuild: null, version: null, commit: null, builtOn: null, ...status };
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(BuildLine);
  app.use(createI18n({ legacy: false, locale: 'en', messages: { en: unflatten(en) } })).mount(root);
  mounted.push({ app, root });
  const text = (id: string) => root.querySelector(`[data-testid="${id}"]`)?.textContent?.replace(/\s+/g, ' ').trim() ?? null;
  return { root, text };
}

describe('BuildLine', () => {
  it('shows version, commit and the build time in UTC', () => {
    const { text } = render({ version: '0.1.0', commit: 'e74e608e', builtOn: '2026-12-04T12:30:00+00:00' });

    expect(text('app-version')).toBe('Version 0.1.0 · build e74e608e · built 4 Dec 2026 12:30 UTC');
  });

  it('leaves out commit and time when the server does not know them (unknown commit, no time)', () => {
    const { text } = render({ version: '0.1.0', commit: 'unknown', builtOn: null });

    expect(text('app-version')).toBe('Version 0.1.0');
  });

  it('ABOUT1: links to the public source code in a new tab, from the one constant (not in the tight Admin variant)', () => {
    const { root } = render({ version: '0.1.0' });
    const a = root.querySelector('[data-testid="source-code"] a');

    expect(SOURCE_CODE_URL).toBe('https://github.com/brauchlik/iPath');
    expect(a?.getAttribute('href')).toBe(SOURCE_CODE_URL);
    expect(a?.getAttribute('target')).toBe('_blank');
    expect(a?.getAttribute('rel')).toBe('noopener noreferrer');
    expect(a?.textContent).toBe('Source code');
  });

  it('shows the web UI line with a reload button only when the served UI build differs', () => {
    const same = render({ version: '0.1.0', commit: 'abc1234', uiBuild: __APP_BUILD__ });
    expect(same.text('ui-build')).toBeNull();
    const none = render({ version: '0.1.0', commit: 'abc1234', uiBuild: null });
    expect(none.text('ui-build')).toBeNull();

    const different = render({ version: '0.1.0', commit: 'abc1234', uiBuild: 'other-build' });
    expect(different.text('ui-build')).toBe(`Web UI build ${__APP_BUILD__} · Reload the page: it still runs an older web UI. Reload`);
    expect(different.root.querySelector('[data-testid="ui-build-reload"]')).not.toBeNull();
  });
});
