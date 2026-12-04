import { createRequire } from 'node:module';

// @playwright/test is CommonJS; this folder is ES modules, so it is required.
const { defineConfig, devices } = createRequire(import.meta.url)('@playwright/test') as typeof import('@playwright/test');
// The same numbers as e2e/ports.mjs (the specs and the stub use that file; this config is read as plain ESM and cannot import it).
const ports = { stub: 5391, app: 5392 };
const stubUrl = `http://127.0.0.1:${ports.stub}`;
const appUrl = `http://127.0.0.1:${ports.app}`;

// Smoke tests of the app's screens against a stand-in server (e2e/stub.mjs) on private ports. The app is built in the "e2e" mode, which
// (and only which) lets it pair with a plain-http server. Chromium runs every spec; WebKit (the iPhone's engine) runs the smoke spec.
export default defineConfig({
  testDir: './e2e',
  // e2e/real is the real-server spec: it has its own config (playwright.real.config.ts) and does not use the stand-in.
  testIgnore: '**/real/**',
  timeout: 60_000,
  expect: { timeout: 10_000 },
  retries: 0,
  workers: 1,
  reporter: [['list']],
  use: { baseURL: appUrl, trace: 'retain-on-failure', actionTimeout: 10_000, navigationTimeout: 20_000, viewport: { width: 390, height: 780 }, hasTouch: true },
  projects: [
    { name: 'chromium', use: { ...devices['Pixel 5'], viewport: { width: 390, height: 780 } } },
    { name: 'webkit', use: { ...devices['iPhone 13'] }, testMatch: /(smoke|fullscreen|mob7|live2|view1)\.spec/ },
  ],
  webServer: [
    { command: 'node e2e/stub.mjs', url: `${stubUrl}/__stub/state`, env: { IPATH_STUB_PORT: String(ports.stub) }, reuseExistingServer: false, stdout: 'ignore', stderr: 'pipe' },
    { command: `npm run build:e2e && npx vite preview --outDir dist-e2e --port ${ports.app} --host 127.0.0.1 --strictPort`, url: appUrl, timeout: 180_000, env: { VITE_IPATH_ALLOW_HTTP: '1', IPATH_BUILD_COMMIT: 'abc1234' }, reuseExistingServer: false, stdout: 'ignore', stderr: 'pipe' },
  ],
});
