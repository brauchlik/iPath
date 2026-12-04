import { defineConfig } from 'vitest/config';
import vue from '@vitejs/plugin-vue';
import { execSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { resolveBuildCommit } from './buildCommit';

const uiSrc = fileURLToPath(new URL('../../ui/src', import.meta.url));
const port = Number(process.env.IPATH_MOBILE_PORT ?? 5390);

const version = (JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')) as { version: string }).version;
// IPATH_BUILD_COMMIT (the build container, which has no git folder) wins; git is the fallback for host builds; neither available: "unknown" (buildCommit.ts).
const commit = resolveBuildCommit(process.env.IPATH_BUILD_COMMIT, () => execSync('git describe --always --dirty --abbrev=8 --match=none', { stdio: ['ignore', 'pipe', 'ignore'] }).toString());

// Same fix as ui/vite.config.ts: geotiff-tilesource names its decoder worker by a path of its own demo site.
const geoTiffWorker = {
  name: 'geotiff-tilesource-worker',
  enforce: 'pre' as const,
  transform(code: string, id: string) {
    if (!id.includes('geotiff-tilesource')) return null;
    const fixed = code.replace(/"\/assets\/(tiff\.worker-[\w-]+\.js)"/g, '"./assets/$1"');
    return fixed === code ? null : { code: fixed, map: null };
  },
};

// The in-memory SQLite of the browser stand-in (sql.js and its wasm) is replaced by an empty module outside the stand-in builds, so the APK does not carry it.
const withoutStandIn = {
  name: 'without-stand-in-database',
  enforce: 'pre' as const,
  resolveId: (source: string) => (source.endsWith('/sqlJsLoader') ? 'virtual:no-stand-in' : null),
  load: (id: string) => (id === 'virtual:no-stand-in' ? 'export const loadSqlJs = () => Promise.reject(new Error("no in-memory database in this build"));' : null),
};

// Says which kind of web build a folder holds (production, debugapk, e2e): the Android build refuses a release made from anything but "production".
const buildKind = (mode: string) => ({
  name: 'build-kind-marker',
  writeBundle(options: { dir?: string }) {
    if (options.dir) writeFileSync(join(options.dir, 'build-kind.txt'), `${mode}
`);
  },
});

const workerExecArgv = Number(process.versions.node.split('.')[0]) >= 25 ? ['--no-experimental-webstorage'] : [];

// The app shares components, the API client and helpers with ui/ by path (no npm workspace): "@ui" is ui/src. Packages the shared files import
// are resolved from this folder's node_modules (dedupe), so the app has its own lockfile and does not need ui/node_modules at build time.
// Build flags (see env.d.ts): __STANDIN__ (in-memory SQLite for browser runs) and __DEBUG_TOOLS__ (tester settings) are off in the production build; the
// debug APK is built in the "debugapk" mode (npm run build:debug), which turns on the tester settings only.
const standIn = (mode: string) => ['development', 'e2e', 'test'].includes(mode);

export default defineConfig(({ mode }) => ({
  plugins: [geoTiffWorker, vue(), buildKind(mode), ...(standIn(mode) ? [] : [withoutStandIn])],
  base: './',
  resolve: {
    alias: { '@ui': uiSrc },
    dedupe: ['vue', 'vue-router', 'vue-i18n', 'openseadragon', 'dompurify', 'markdown-it', 'geotiff-tilesource'],
  },
  define: {
    __APP_VERSION__: JSON.stringify(version),
    __APP_COMMIT__: JSON.stringify(commit),
    __STANDIN__: JSON.stringify(standIn(mode)),
    __DEBUG_TOOLS__: JSON.stringify(['development', 'e2e', 'test', 'debugapk'].includes(mode)),
  },
  optimizeDeps: { exclude: ['geotiff-tilesource'] },
  worker: { format: 'es' },
  server: { port, strictPort: true, host: '127.0.0.1' },
  build: { target: 'es2022', chunkSizeWarningLimit: 1500 },
  test: {
    include: ['tests/unit/**/*.test.ts'],
    environment: 'node',
    testTimeout: 10_000,
    execArgv: workerExecArgv,
  },
}));
