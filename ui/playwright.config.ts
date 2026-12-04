import { defineConfig, devices } from '@playwright/test';
import { e2e } from './e2e/ports.mjs';

// The machine also runs .NET tests: two workers by default; IPATH_E2E_WORKERS=<n> (or --workers) changes it.
// IPATH_E2E_REUSE=1: use an Api and Vite already running on the e2e ports (start them with node e2e/run-api.mjs and npx vite) while specs are being fixed.
const reuseExistingServer = process.env.IPATH_E2E_REUSE === '1';
const workers = Number(process.env.IPATH_E2E_WORKERS ?? 2);

export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  // On a loaded machine (two workers, a CPU-bound .NET run beside them) a fresh context needs more than 10 s to load the dev server's modules
  // before its first field exists; the waits are longer than that, the test timeout above still bounds every test.
  expect: { timeout: 20_000 },
  globalTimeout: Number(process.env.IPATH_E2E_TIMEOUT_MIN ?? 45) * 60_000,
  retries: 0,
  workers,
  reporter: [['list']],
  globalSetup: './e2e/global-setup.ts',
  use: {
    baseURL: e2e.uiUrl,
    trace: 'retain-on-failure',
    actionTimeout: 30_000,
    navigationTimeout: 30_000,
  },
  projects: [
    { name: 'chromium', use: { ...devices['Desktop Chrome'] }, testIgnore: /terms-change/ },
    { name: 'firefox', use: { ...devices['Desktop Firefox'] }, testIgnore: /terms-change/ },
    // Changes the published terms, so it runs alone, after the others.
    {
      name: 'terms-change-chromium',
      use: { ...devices['Desktop Chrome'] },
      testMatch: /terms-change/,
      dependencies: ['chromium', 'firefox'],
    },
    {
      name: 'terms-change-firefox',
      use: { ...devices['Desktop Firefox'] },
      testMatch: /terms-change/,
      dependencies: ['terms-change-chromium'],
    },
  ],
  webServer: [
    {
      command: 'node e2e/run-api.mjs',
      url: `${e2e.apiUrl}/health`,
      timeout: 240_000,
      reuseExistingServer,
      stdout: 'ignore',
      stderr: 'pipe',
    },
    {
      command: 'npx vite',
      url: e2e.uiUrl,
      timeout: 60_000,
      reuseExistingServer,
      env: { IPATH_UI_PORT: String(e2e.uiPort), IPATH_API_URL: e2e.apiUrl, VITE_MAILPIT_URL: e2e.mailpitUrl },
      stdout: 'ignore',
      stderr: 'pipe',
    },
  ],
});
