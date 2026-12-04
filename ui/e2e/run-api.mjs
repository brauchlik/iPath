// Starts a fresh Api for the end-to-end run: a new Sqlite file, seed-dev, then the Api in Development.
// Playwright runs this as a web server and stops it after the run. The Api gets an explicit environment
// (no developer variables, no user secrets), so the run sees exactly what is set here.
import { spawn, spawnSync } from 'node:child_process';
import { mkdirSync, openSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { e2e } from './ports.mjs';

const repo = resolve(fileURLToPath(import.meta.url), '..', '..', '..');
const project = join(repo, 'src', 'iPath.Api');
const run = join(repo, 'ui', 'e2e', '.run');

rmSync(run, { recursive: true, force: true });
mkdirSync(join(run, 'appdata'), { recursive: true });

const passThrough = ['PATH', 'SystemRoot', 'SystemDrive', 'TEMP', 'TMP', 'USERPROFILE', 'ProgramFiles', 'ProgramData',
  'DOTNET_ROOT', 'NUGET_PACKAGES', 'HOME', 'LOCALAPPDATA', 'COMPUTERNAME', 'windir'];
const env = Object.fromEntries(passThrough.filter((k) => process.env[k] !== undefined).map((k) => [k, process.env[k]]));
Object.assign(env, {
  APPDATA: join(run, 'appdata'),
  DOTNET_CLI_TELEMETRY_OPTOUT: '1',
  DOTNET_NOLOGO: '1',
  ASPNETCORE_ENVIRONMENT: 'Development',
  DOTNET_ENVIRONMENT: 'Development',
  ASPNETCORE_URLS: e2e.apiUrl,
  App__PublicBaseUrl: `${e2e.uiUrl}/`,
  Database__Provider: 'Sqlite',
  ConnectionStrings__Sqlite: `Data Source=${join(run, 'ipath-e2e.db')}`,
  // Mailpit listens on 127.0.0.1 only (global-setup.ts).
  Mail__Host: '127.0.0.1',
  Mail__Port: String(e2e.mailpitSmtpPort),
  // The run registers and signs in far more often than a person, and every page load reads GET /api/registration;
  // the defaults (10 and 120 per minute per client) would refuse the later tests.
  RateLimiting__Account__PermitLimit: '1000',
  RateLimiting__EntryPage__PermitLimit: '10000',
  RateLimiting__Content__PermitLimit: '10000',
  RateLimiting__Content__SignedInPermitLimit: '10000',
  // N1b: the paging smoke sends 56 messages from the seeded admin; the limit itself is tested in the host tests.
  RateLimiting__Message__PermitLimit: '1000',
  // Every page of every browser of the run polls /api/system/status from 127.0.0.1 and opens the notification stream (10 per minute per user: the one
  // seeded admin has a page in most specs), and the admin and members search, look up and upload far more often than a person: 429 for the later specs.
  RateLimiting__SystemStatus__PermitLimit: '100000',
  RateLimiting__NotificationStream__PermitLimit: '100000',
  RateLimiting__MemberSearch__PermitLimit: '100000',
  RateLimiting__MemberLookup__PermitLimit: '100000',
  RateLimiting__Upload__PermitLimit: '100000',
  RateLimiting__PasswordForgot__PermitLimit: '1000',
  // MOB1: the pairing specs pair and remove devices as members of one address; the limits are tested in the host tests.
  RateLimiting__PairingRedeem__PermitLimit: '1000',
  RateLimiting__PairingCreate__PermitLimit: '1000',
  // CR1/CR2: every room spec starts rooms, joins, syncs and streams as the one seeded admin; the defaults (10 rooms per 10 minutes, 240 reads
  // per minute, 20 streams) are a person's, so the later room specs got 429 and their rooms closed for lack of a stream. The limits are tested in the host tests.
  RateLimiting__RoomCreate__PermitLimit: '1000',
  RateLimiting__RoomMember__PermitLimit: '100000',
  RateLimiting__RoomSync__PermitLimit: '100000',
  RateLimiting__RoomJoin__PermitLimit: '1000',
  RateLimiting__RoomStream__PermitLimit: '1000',
  // K1c: the synthetic value sets (made-up codes and titles in the FHIR shape; no ICD-O data) the pickers of the run use.
  ValueSets__Folder: join(repo, 'test', 'iPath.Api.Tests', 'Fixtures', 'ValueSets'),
  // D1: every test signs in from 127.0.0.1, and several type wrong passwords on purpose; the per-address limit would
  // slow and then block the whole run. The limit itself is tested in the host tests.
  SignIn__AddressLimit__SlowAfter: '100000',
  SignIn__AddressLimit__BlockAfter: '100000',
});

// Its own build output (git-ignored): a running dev.ps1 Api holds the files in src/iPath.Api/bin, so a build there fails.
const artifacts = ['--artifacts-path', join(repo, 'artifacts', 'e2e')];
// IPATH_E2E_IGNORE_SDK_PIN=1: run dotnet from a directory outside the repo, so global.json (the SDK pin) is not read; for a machine that lacks the pinned SDK.
const dotnetCwd = process.env.IPATH_E2E_IGNORE_SDK_PIN === '1' ? tmpdir() : project;
const pinIgnored = process.env.IPATH_E2E_IGNORE_SDK_PIN === '1';
const target = pinIgnored ? [project] : [];
const runTarget = pinIgnored ? ['--project', project] : [];
if (pinIgnored) {
  env.ASPNETCORE_CONTENTROOT = project;
}
const dotnet = (args, options) => spawnSync('dotnet', args, { cwd: dotnetCwd, env, stdio: 'inherit', ...options });

if (dotnet(['build', ...target, '-c', 'Release', ...artifacts, '--nologo', '-v', 'q', '-clp:ErrorsOnly']).status !== 0) {
  process.exit(1);
}

// --legacy-users: synthetic imported accounts for legacy.spec.ts (legacy-1 … legacy-8, see legacyUser in helpers.ts).
if (dotnet(['run', ...runTarget, '-c', 'Release', ...artifacts, '--no-build', '--no-launch-profile', '--', 'seed-dev', '--by', 'e2e', '--legacy-users', '8']).status !== 0) {
  process.exit(1);
}

// IPATH_E2E_API_LOG=<file>: the Api's log goes there (a failing run can then be read; Playwright discards the web server's output).
const logFile = process.env.IPATH_E2E_API_LOG;
const apiOutput = logFile ? openSync(logFile, 'w') : 'inherit';
const api = spawn('dotnet', ['run', ...runTarget, '-c', 'Release', ...artifacts, '--no-build', '--no-launch-profile'], { cwd: dotnetCwd, env, stdio: ['ignore', apiOutput, apiOutput] });
api.on('exit', (code) => process.exit(code ?? 1));
for (const signal of ['SIGINT', 'SIGTERM']) {
  process.on(signal, () => api.kill());
}
