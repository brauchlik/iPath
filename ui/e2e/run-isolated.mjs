// Runs the Playwright projects one after the other, each in its own Playwright run: every run builds its own Api, its own Sqlite file
// (run-api.mjs wipes ui/e2e/.run) and its own Mailpit, so no project sees the rows another one made. One run at a time on the e2e ports.
//
//   node e2e/run-isolated.mjs [--projects chromium,firefox] [playwright arguments...]
//
// The terms-change projects change the published terms; with their own database they no longer have to wait for the others, so
// --no-deps stops Playwright from running the projects they list as dependencies again.
import { spawnSync } from 'node:child_process';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const all = ['chromium', 'firefox', 'terms-change-chromium', 'terms-change-firefox'];
const ui = join(fileURLToPath(import.meta.url), '..', '..');

const args = process.argv.slice(2);
let projects = all;
const at = args.indexOf('--projects');
if (at !== -1) {
  projects = (args[at + 1] ?? '').split(',').filter(Boolean);
  args.splice(at, 2);
}

const unknown = projects.filter((p) => !all.includes(p));
if (unknown.length > 0 || projects.length === 0) {
  console.error(`Unknown projects: ${unknown.join(', ') || '(none given)'}. Known: ${all.join(', ')}.`);
  process.exit(2);
}

const rows = [];
let failed = false;
for (const project of projects) {
  const started = Date.now();
  const run = spawnSync('npx', ['playwright', 'test', `--project=${project}`, '--no-deps', ...args], { cwd: ui, stdio: 'inherit', shell: true });
  const seconds = Math.round((Date.now() - started) / 1000);
  rows.push(`${project.padEnd(24)} ${run.status === 0 ? 'ok' : `FAILED (exit ${run.status})`}  ${seconds} s`);
  failed ||= run.status !== 0;
}

console.log(`\n${rows.join('\n')}`);
process.exit(failed ? 1 : 0);
