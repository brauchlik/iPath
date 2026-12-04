// Runs the real-server spec (playwright.real.config.ts) with the Api's App:PublicBaseUrl with or without a trailing slash, on any shell (no POSIX env prefix):
//   node scripts/e2e-real.mjs            with the trailing slash
//   node scripts/e2e-real.mjs --no-slash  without it
import { spawnSync } from 'node:child_process';

const noSlash = process.argv.includes('--no-slash');
const rest = process.argv.slice(2).filter((arg) => arg !== '--no-slash');
const env = { ...process.env };
if (noSlash) env.IPATH_REAL_PUBLIC = 'https://ipath-public.test';
const result = spawnSync('npx', ['playwright', 'test', '-c', 'playwright.real.config.ts', ...rest], { stdio: 'inherit', env, shell: process.platform === 'win32' });
process.exit(result.status ?? 1);
