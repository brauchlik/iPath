import { beforeEach, describe, expect, it } from 'vitest';
import { createReloader, isLoadFailure, reloadStorageKey, reloadWindowMs, updateNotice } from '../../src/session/updateReload';
import { newVersionAvailable } from '../../src/session/useSystemStatus';
import en from '../../src/locales/en.json';

const fakeStorage = () => {
  const data = new Map<string, string>();
  return { getItem: (k: string) => data.get(k) ?? null, setItem: (k: string, v: string) => void data.set(k, v) };
};

// A new page load is a new reloader over the same sessionStorage.
function page(storage: ReturnType<typeof fakeStorage>, now: number, dirty = false) {
  let reloads = 0;
  const onFailure = createReloader({ storage, now: () => now, reload: () => void reloads++, isDirty: () => dirty });
  return { onFailure, reloads: () => reloads };
}

describe('reload once after a failed page part load', () => {
  beforeEach(() => {
    updateNotice.value = false;
  });

  it('FirstFailure_ReloadsAndRemembersTheTime', () => {
    const storage = fakeStorage();
    const p = page(storage, 1_000_000);
    expect(p.onFailure()).toBe('reloaded');
    expect(p.reloads()).toBe(1);
    expect(storage.getItem(reloadStorageKey)).toBe('1000000');
    expect(updateNotice.value).toBe(false);
  });

  it('SecondFailureWithinAMinute_ShowsTheMessageAndDoesNotReload', () => {
    const storage = fakeStorage();
    page(storage, 1_000_000).onFailure();
    const second = page(storage, 1_000_000 + reloadWindowMs - 1);
    expect(second.onFailure()).toBe('message');
    expect(second.reloads()).toBe(0);
    expect(updateNotice.value).toBe(true);
  });

  it('FailureAfterAMinute_ReloadsAgain', () => {
    const storage = fakeStorage();
    page(storage, 1_000_000).onFailure();
    const later = page(storage, 1_000_000 + reloadWindowMs);
    expect(later.onFailure()).toBe('reloaded');
    expect(later.reloads()).toBe(1);
  });

  it('TheSameLossReportedTwice_ReloadsOnce', () => {
    const p = page(fakeStorage(), 1_000_000);
    expect(p.onFailure()).toBe('reloaded');
    expect(p.onFailure()).toBe('ignored');
    expect(p.reloads()).toBe(1);
    expect(updateNotice.value).toBe(false);
  });

  it('PendingChanges_ShowTheMessageInsteadOfReloading', () => {
    const storage = fakeStorage();
    const p = page(storage, 1_000_000, true);
    expect(p.onFailure()).toBe('message');
    expect(p.reloads()).toBe(0);
    expect(storage.getItem(reloadStorageKey)).toBeNull();
  });

  it('RecognisesTheBrowsersMessagesOfAFailedImport', () => {
    expect(isLoadFailure(new TypeError('Failed to fetch dynamically imported module: https://x/assets/A-1.js'))).toBe(true);
    expect(isLoadFailure(new TypeError('error loading dynamically imported module'))).toBe(true);
    expect(isLoadFailure(new TypeError('Importing a module script failed.'))).toBe(true);
    expect(isLoadFailure(new Error('Something else'))).toBe(false);
    expect(isLoadFailure('text')).toBe(false);
  });
});

describe('new version hint', () => {
  it.each([
    ['b-2', 'b-1', true],
    ['b-1', 'b-1', false],
    [null, 'b-1', false],
    [undefined, 'b-1', false],
    ['', 'b-1', false],
  ] as const)('newVersionAvailable_%s_vs_%s_Is%s', (served, own, expected) => {
    expect(newVersionAvailable(served, own)).toBe(expected);
  });

  it('TheTextsExist', () => {
    expect(Object.keys(en)).toEqual(expect.arrayContaining(['shell.update.available', 'shell.update.reload', 'shell.update.failedText']));
  });
});
