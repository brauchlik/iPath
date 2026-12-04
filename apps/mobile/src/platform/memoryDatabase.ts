import type { DatabaseHost, FileStore, LocalDatabase, SqlStatement, SqlValue } from './types';

// The browser stand-in and the tests: SQLite in memory (sql.js, the same SQL engine as the phone's). Nothing is written to the web view's
// storage, so a page reload empties it like it empties the token.
export interface SqlJsDatabase {
  exec: (sql: string, params?: SqlValue[]) => { columns: string[]; values: SqlValue[][] }[];
  run: (sql: string, params?: SqlValue[]) => unknown;
  close: () => void;
}

export type SqlJsLoader = () => Promise<{ Database: new () => SqlJsDatabase }>;

function handle(db: SqlJsDatabase): LocalDatabase {
  let closed = false;
  const live = () => {
    if (closed) throw new Error('database closed');
  };
  return {
    query: <T>(sql: string, params: SqlValue[] = []) => {
      live();
      const [result] = db.exec(sql, params);
      if (!result) return Promise.resolve([] as T[]);
      return Promise.resolve(result.values.map((row) => Object.fromEntries(result.columns.map((name, i) => [name, row[i]])) as T));
    },
    batch: (statements: SqlStatement[]) => {
      live();
      db.run('BEGIN');
      try {
        for (const statement of statements) db.run(statement.sql, statement.params ?? []);
        db.run('COMMIT');
        return Promise.resolve();
      } catch (error) {
        db.run('ROLLBACK');
        return Promise.reject(error instanceof Error ? error : new Error(String(error)));
      }
    },
    close: () => {
      closed = true;
      return Promise.resolve();
    },
  };
}

// One database that outlives open() and close(), so a test can "restart the app" on the same data. destroy() drops it.
export function memoryDatabaseHost(load: SqlJsLoader): DatabaseHost & { exists: () => boolean; failNextOpen: () => void } {
  let db: SqlJsDatabase | null = null;
  let fail = false;
  return {
    async open() {
      if (fail) {
        fail = false;
        throw new Error('cannot open');
      }

      db ??= new (await load()).Database();
      return handle(db);
    },
    destroy() {
      db?.close();
      db = null;
      return Promise.resolve();
    },
    exists: () => db !== null,
    failNextOpen: () => {
      fail = true;
    },
  };
}

export function memoryFileStore(): FileStore & { names: () => string[] } {
  const files = new Map<string, Uint8Array>();
  return {
    write: (name, bytes) => {
      files.set(name, bytes.slice());
      return Promise.resolve();
    },
    read: (name) => Promise.resolve(files.get(name)?.slice() ?? null),
    remove: (name) => {
      files.delete(name);
      return Promise.resolve();
    },
    removeAll: () => {
      files.clear();
      return Promise.resolve();
    },
    list: () => Promise.resolve([...files.keys()]),
    names: () => [...files.keys()],
  };
}
