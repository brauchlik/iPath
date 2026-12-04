import initSqlJs from 'sql.js/dist/sql-wasm-browser.js';
import wasmUrl from 'sql.js/dist/sql-wasm-browser.wasm?url';
import type { SqlJsLoader } from './memoryDatabase';

// Only the browser stand-in and the tests' browser run load this (web.ts imports it behind __STANDIN__, so a production build leaves it out).
export const loadSqlJs: SqlJsLoader = async () => (await initSqlJs({ locateFile: () => wasmUrl } as unknown as Parameters<typeof initSqlJs>[0])) as unknown as Awaited<ReturnType<SqlJsLoader>>;
