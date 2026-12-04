// Starts the REAL Api for the app's real-server spec (realserver.spec.ts): a fresh Sqlite file, seed-dev (synthetic cases with generated images), then the Api
// in Development with an App:PublicBaseUrl that is NOT the address the browser reaches it on (the spec's request routing models the public address), and the
// app's own origin allowed for the device calls. Playwright runs this as a web server and stops it after the run. Nothing here is a real host or real data.
import { spawn, spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, openSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { real } from './ports.mjs';

const repo = resolve(fileURLToPath(import.meta.url), '..', '..', '..', '..', '..');
const project = join(repo, 'src', 'iPath.Api');
// The database, the app-data folder and the Api's log live in a folder of their own under the system's temp folder (the seeded accounts and the device rows stay out of the
// repository) and the folder is removed when this script ends.
const run = mkdtempSync(join(tmpdir(), 'ipath-real-'));
mkdirSync(join(run, 'appdata'), { recursive: true });
const cleanUp = () => rmSync(run, { recursive: true, force: true });
process.on('exit', cleanUp);

const passThrough = ['PATH', 'SystemRoot', 'SystemDrive', 'TEMP', 'TMP', 'USERPROFILE', 'ProgramFiles', 'ProgramData', 'DOTNET_ROOT', 'NUGET_PACKAGES', 'HOME', 'LOCALAPPDATA', 'COMPUTERNAME', 'windir'];
const env = Object.fromEntries(passThrough.filter((k) => process.env[k] !== undefined).map((k) => [k, process.env[k]]));
Object.assign(env, {
  APPDATA: join(run, 'appdata'),
  DOTNET_CLI_TELEMETRY_OPTOUT: '1',
  DOTNET_NOLOGO: '1',
  ASPNETCORE_ENVIRONMENT: 'Development',
  DOTNET_ENVIRONMENT: 'Development',
  ASPNETCORE_URLS: real.apiUrl,
  // seed-dev runs only for a loopback address; the Api itself then runs with the public one.
  App__PublicBaseUrl: real.apiUrl + '/',
  Database__Provider: 'Sqlite',
  ConnectionStrings__Sqlite: `Data Source=${join(run, 'ipath-real.db')}`,
  // No mail server is needed: nothing in the spec sends mail the spec reads.
  Mail__Host: '127.0.0.1',
  Mail__Port: '1',
  Mobile__AllowedOrigins__0: real.appOrigin,
  // The origin of the Capacitor WebView (androidScheme https): the CORS facts of the real Api are checked for it as well (realserver.spec.ts, no browser).
  Mobile__AllowedOrigins__1: 'https://localhost',
  RateLimiting__Account__PermitLimit: '1000',
  RateLimiting__EntryPage__PermitLimit: '10000',
  RateLimiting__Content__PermitLimit: '10000',
  RateLimiting__Content__SignedInPermitLimit: '10000',
  RateLimiting__SystemStatus__PermitLimit: '100000',
  RateLimiting__NotificationStream__PermitLimit: '100000',
  RateLimiting__Upload__PermitLimit: '100000',
  RateLimiting__PairingRedeem__PermitLimit: '1000',
  RateLimiting__PairingCreate__PermitLimit: '1000',
  RateLimiting__RoomSync__PermitLimit: '100000',
  SignIn__AddressLimit__SlowAfter: '100000',
  SignIn__AddressLimit__BlockAfter: '100000',
});

// Its own build output (git-ignored), so it never collides with another run's.
const artifacts = ['--artifacts-path', join(repo, 'artifacts', 'mobile-real')];
const dotnet = (args, options) => spawnSync('dotnet', args, { cwd: project, env, stdio: 'inherit', ...options });
if (dotnet(['build', '-c', 'Release', ...artifacts, '--nologo', '-v', 'q', '-clp:ErrorsOnly']).status !== 0) process.exit(1);
if (dotnet(['run', '-c', 'Release', ...artifacts, '--no-build', '--no-launch-profile', '--', 'seed-dev', '--by', 'e2e']).status !== 0) process.exit(1);

// The address the Api hands out in its answers, for this run: IPATH_REAL_PUBLIC (with or without the trailing slash), see ports.mjs.
env.App__PublicBaseUrl = real.publicBase;
const logFile = process.env.IPATH_REAL_API_LOG;
const apiOutput = logFile ? openSync(logFile, 'w') : 'inherit';
const api = spawn('dotnet', ['run', '-c', 'Release', ...artifacts, '--no-build', '--no-launch-profile'], { cwd: project, env, stdio: ['ignore', apiOutput, apiOutput] });
api.on('exit', (code) => process.exit(code ?? 1));
// A signal ends the Api; its exit ends this script, and the exit handler above removes the folder.
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => api.kill());
