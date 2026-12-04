import { registerPlugin } from '@capacitor/core';
import { CapacitorSQLite, SQLiteConnection, type SQLiteDBConnection } from '@capacitor-community/sqlite';
import type { DatabaseHost, LocalDatabase, SqlStatement, SqlValue } from './types';

// SQLCipher through @capacitor-community/sqlite (Android: sqlcipher-android; iOS: SQLCipher pod). The key is made here on first use (256 random
// bits) and handed to the plugin's own secure store (Android Keystore wrapped, iOS Keychain) with setEncryptionSecret; the connection then opens
// in mode "secret". The key never goes into the web view's storage and is not kept in this code after the call. capacitor.config.ts switches the
// plugin's encryption on for both platforms: with it off, createConnection(encrypted: true) fails instead of opening a plain file.
const name = 'ipath_offline';

const newKey = () => Array.from(crypto.getRandomValues(new Uint8Array(32)), (b) => b.toString(16).padStart(2, '0')).join('');

// iOS puts a column description in front of the rows; it is not a row.
const isRow = (row: unknown): row is Record<string, SqlValue> => typeof row === 'object' && row !== null && !('ios_columns' in row);

function handle(connection: SQLiteDBConnection): LocalDatabase {
  return {
    async query<T>(sql: string, params: SqlValue[] = []) {
      const result = await connection.query(sql, params);
      return (result.values ?? []).filter(isRow) as T[];
    },
    async batch(statements: SqlStatement[]) {
      if (statements.length === 0) return;
      await connection.executeSet(statements.map((s) => ({ statement: s.sql, values: s.params ?? [] })), true, 'no');
    },
    close: () => connection.close(),
  };
}

// Android only (DatabaseWipePlugin.java): deletes the database file without opening it, which the SQLite plugin cannot do. Missing on iOS (a later sprint).
const nativeWipe = registerPlugin<{ deleteDatabase: (options: { name: string }) => Promise<{ deleted: boolean; existed: boolean }> }>('DatabaseWipe');
const fileName = `${name}SQLite.db`;

export function sqlcipherHost(): DatabaseHost {
  const sqlite = new SQLiteConnection(CapacitorSQLite);

  async function closeAll() {
    try {
      if ((await sqlite.isConnection(name, false)).result) await sqlite.closeConnection(name, false);
    } catch {
      // Nothing was open.
    }
  }

  async function openOnce() {
    await closeAll();
    const keyStored = (await sqlite.isSecretStored()).result === true;
    if (!keyStored) await sqlite.setEncryptionSecret(newKey());
    const connection = await sqlite.createConnection(name, true, 'secret', 1, false);
    await connection.open();
    return handle(connection);
  }

  // Deletes the file whatever its key does: the plugin's way first (it opens the file), then the native one. Resolves only when the file is gone.
  async function removeFile() {
    await closeAll();
    try {
      if ((await sqlite.isSecretStored()).result === true && (await sqlite.isDatabase(name)).result) {
        await sqlite.createConnection(name, true, 'secret', 1, false);
        await CapacitorSQLite.deleteDatabase({ database: name, readonly: false });
      }
    } catch {
      // The native delete below does not need the key.
    }

    await closeAll();
    try {
      await nativeWipe.deleteDatabase({ name: fileName });
    } catch {
      // Not on this platform: the check below decides.
    }

    if ((await sqlite.isDatabase(name)).result) throw new Error('the database file could not be deleted');
  }

  return {
    // A file the stored key cannot open (the key store lost it, a process was killed before it was written) is deleted and made again: its content is the
    // server's copy and is fetched again; the outbox of such a file is lost with it.
    async open() {
      try {
        return await openOnce();
      } catch {
        await removeFile();
        await sqlite.clearEncryptionSecret().catch(() => undefined);
        return openOnce();
      }
    },
    async destroy() {
      try {
        await removeFile();
      } finally {
        await sqlite.clearEncryptionSecret().catch(() => undefined);
      }
    },
  };
}
