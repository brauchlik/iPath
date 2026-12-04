/// <reference types="vite/client" />

interface ImportMetaEnv {
  readonly VITE_IPATH_ALLOW_HTTP?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}

// true only in the browser stand-in builds (development, e2e): the in-memory SQLite is not in the APK.
declare const __STANDIN__: boolean;
// true in development, e2e and the debug-APK build, never in `npm run build` (the production build): the settings only a tester needs.
declare const __DEBUG_TOOLS__: boolean;

// The short commit of the build, with "-dirty" for a changed tree, or "unknown" (buildCommit.ts): shown next to the version in Settings.
declare const __APP_COMMIT__: string;

declare module 'sql.js/dist/sql-wasm-browser.js' {
  import initSqlJs from 'sql.js';
  export default initSqlJs;
}
