// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, type App } from 'vue';
import EnvLine from '../../src/components/EnvLine.vue';
import type { SystemStatus } from '../../src/api/system';
import { useSystemStatus } from '../../src/session/useSystemStatus';

// ENV1: the footer line "<environment name> · v<version>"; no name, nothing shown.
const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

function line(status: Partial<SystemStatus>) {
  useSystemStatus().value = { readOnly: false, readOnlyMessage: null, activeLanguages: null, contactAddress: null, uiBuild: null, version: null, commit: null, builtOn: null, ...status };
  const root = document.createElement('div');
  document.body.append(root);
  const app = createApp(EnvLine);
  app.mount(root);
  mounted.push({ app, root });
  return root.querySelector('[data-testid="env-line"]');
}

describe('EnvLine', () => {
  it('shows the name and the version', () => {
    expect(line({ environmentName: 'Staging', version: '0.1.0' })?.textContent).toBe('Staging · v0.1.0');
  });

  it('shows nothing without a name (null, missing, blank)', () => {
    expect(line({ environmentName: null, version: '0.1.0' })).toBeNull();
    expect(line({ version: '0.1.0' })).toBeNull();
    expect(line({ environmentName: '   ', version: '0.1.0' })).toBeNull();
  });

  it('takes the version this page was built with while the server has not told it', () => {
    expect(line({ environmentName: 'Staging', version: null })?.textContent).toBe(`Staging · v${__APP_VERSION__}`);
  });

  it('shows the name as text, never as markup', () => {
    const el = line({ environmentName: '<b>x</b>', version: '1.0.0' });

    expect(el?.querySelector('b')).toBeNull();
    expect(el?.textContent).toBe('<b>x</b> · v1.0.0');
  });
});
