import { createRequire } from 'node:module';

// @playwright/test is CommonJS; this folder is ES modules, so it is required.
const { defineConfig, devices } = createRequire(import.meta.url)('@playwright/test') as typeof import('@playwright/test');
const apiPort = Number(process.env.IPATH_REAL_API_PORT ?? 5791);
const appPort = 5392;

// The app against the REAL Api (MOB7B): the stand-in server of the other specs is not used. e2e/real/run-api.mjs builds and starts the Api on a Sqlite file with
// seed-dev content; the spec routes the Api's public address to it. Run with `npm run e2e:real` (the Api's App:PublicBaseUrl with a trailing slash) and
// `npm run e2e:real:noslash` (without); both use the same app build as the smoke tests, ports 5392 (app) and 5791 (Api).
export default defineConfig({
  testDir: './e2e/real',
  timeout: 120_000,
  expect: { timeout: 15_000 },
  retries: 0,
  workers: 1,
  reporter: [['list']],
  use: { baseURL: `http://127.0.0.1:${appPort}`, trace: 'retain-on-failure', actionTimeout: 15_000, navigationTimeout: 20_000, viewport: { width: 390, height: 780 }, hasTouch: true },
  projects: [{ name: 'chromium', use: { ...devices['Pixel 5'], viewport: { width: 390, height: 780 } } }],
  webServer: [
    { command: 'node e2e/real/run-api.mjs', url: `http://127.0.0.1:${apiPort}/health`, timeout: 300_000, gracefulShutdown: { signal: 'SIGTERM', timeout: 15_000 }, reuseExistingServer: false, stdout: 'ignore', stderr: 'pipe' },
    { command: `npm run build:e2e && npx vite preview --outDir dist-e2e --port ${appPort} --host 127.0.0.1 --strictPort`, url: `http://127.0.0.1:${appPort}`, timeout: 180_000, env: { VITE_IPATH_ALLOW_HTTP: '1' }, reuseExistingServer: false, stdout: 'ignore', stderr: 'pipe' },
  ],
});
