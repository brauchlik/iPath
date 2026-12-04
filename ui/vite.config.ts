import { defineConfig } from 'vitest/config';
import vue from '@vitejs/plugin-vue';
import type { Plugin } from 'vite';
import { execSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

// Defaults are the dev setup (B1): Vite on 5173, the Api on 5080. The end-to-end run starts its own pair on other ports.
const port = Number(process.env.IPATH_UI_PORT ?? 5173);
const apiTarget = process.env.IPATH_API_URL ?? 'http://localhost:5080';

// The version and commit the feedback context names (FB1); 'unknown' outside a git checkout.
const version = (JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')) as { version: string }).version;
const commit = (() => {
  try {
    return execSync('git rev-parse --short HEAD', { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();
  } catch {
    return 'unknown';
  }
})();

// UPD1: one id per build (commit when known, plus the build time; a container build has no git). The page keeps its own, and the server
// reads build-id.txt from the served dist and sends it in the system status, so an open page sees that the server was updated.
const buildId = `${commit}-${Date.now().toString(36)}`;
const buildIdName = 'build-id.txt';
const buildIdFile: Plugin = {
  name: 'build-id-file',
  generateBundle() {
    this.emitFile({ type: 'asset', fileName: buildIdName, source: buildId });
  },
};

// geotiff-tilesource starts its decoder worker from "/assets/tiff.worker-<hash>.js" (a path of its own demo site), which Vite
// cannot resolve. The worker file sits next to the plugin's bundle, so the address is made relative to it and Vite bundles it.
const geoTiffWorker = {
  name: 'geotiff-tilesource-worker',
  enforce: 'pre' as const,
  transform(code: string, id: string) {
    if (!id.includes('geotiff-tilesource')) return null;
    const fixed = code.replace(/"\/assets\/(tiff\.worker-[\w-]+\.js)"/g, '"./assets/$1"');
    return fixed === code ? null : { code: fixed, map: null };
  },
};

// The full licence texts (ABOUT1): THIRD-PARTY-NOTICES.md of the repository root, served as the plain text file /third-party-notices.txt (the About page links to it).
// The build copies it into dist (the server image serves dist from wwwroot); the dev server and the end-to-end run serve it from the repository.
const noticesSource = fileURLToPath(new URL('../THIRD-PARTY-NOTICES.md', import.meta.url));
const noticesName = 'third-party-notices.txt';
const thirdPartyNotices: Plugin = {
  name: 'third-party-notices',
  configureServer(server) {
    server.middlewares.use(`/${noticesName}`, (_req, res) => {
      res.setHeader('Content-Type', 'text/plain; charset=utf-8');
      res.end(readFileSync(noticesSource, 'utf8'));
    });
  },
  generateBundle() {
    this.emitFile({ type: 'asset', fileName: noticesName, source: readFileSync(noticesSource, 'utf8') });
  },
};

// Node 25+ enables its own Web Storage global, which shadows jsdom's localStorage in the test workers. Older Node rejects the flag.
const workerExecArgv = Number(process.versions.node.split('.')[0]) >= 25 ? ['--no-experimental-webstorage'] : [];

export default defineConfig({
  plugins: [geoTiffWorker, thirdPartyNotices, buildIdFile, vue()],
  define: { __APP_VERSION__: JSON.stringify(version), __APP_COMMIT__: JSON.stringify(commit), __APP_BUILD__: JSON.stringify(buildId) },
  optimizeDeps: { exclude: ['geotiff-tilesource'] },
  worker: { format: 'es' },
  server: {
    port,
    strictPort: true,
    proxy: {
      '/api': {
        target: apiTarget,
      },
    },
  },
  test: {
    include: ['tests/unit/**/*.test.ts'],
    environment: 'node',
    testTimeout: 10_000,
    execArgv: workerExecArgv,
  },
});
