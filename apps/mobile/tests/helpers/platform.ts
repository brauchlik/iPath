import initSqlJs from 'sql.js';
import { memoryDatabaseHost, memoryFileStore, type SqlJsLoader } from '../../src/platform/memoryDatabase';
import type { Platform } from '../../src/platform/types';
import { memorySecureStorage } from '../../src/platform/web';

export const nodeSqlJs: SqlJsLoader = async () => (await initSqlJs()) as unknown as Awaited<ReturnType<SqlJsLoader>>;

export function testPlatform(overrides: Partial<Platform> = {}): Platform {
  return {
    name: 'web',
    deviceName: 'Test',
    secureStorage: memorySecureStorage(),
    qrScanner: { start: () => Promise.reject(new Error('unused')) },
    lifecycle: { onActiveChange: () => () => {} },
    database: memoryDatabaseHost(nodeSqlJs),
    files: memoryFileStore(),
    deviceUnlock: { available: () => Promise.resolve(true), authenticate: () => Promise.resolve(true) },
    notifier: { permission: () => Promise.resolve('unsupported'), requestPermission: () => Promise.resolve('unsupported'), show: () => Promise.resolve(), clear: () => Promise.resolve(), onTap: () => () => {} },
    push: { register: () => Promise.reject(new Error('unused')), unregister: () => Promise.resolve(), onToken: () => () => {} },
    network: { online: () => true, onChange: () => () => {} },
    ...overrides,
  };
}
