import { describe, expect, it } from 'vitest';
import { adminSectionOpen, adminStorageKey, foldStorageKey, isAdminPath, readAdminOpen, readFolded, storeAdminOpen, storeFolded } from '../../src/components/drawerAdmin';

const memory = (initial: Record<string, string> = {}) => {
  const data = { ...initial };
  return { getItem: (k: string) => data[k] ?? null, setItem: (k: string, v: string) => { data[k] = v; }, data } as unknown as Storage & { data: Record<string, string> };
};

describe('isAdminPath', () => {
  it('isAdminPath_AdminPages_True_OthersFalse', () => {
    expect(isAdminPath('/admin')).toBe(true);
    expect(isAdminPath('/admin/users')).toBe(true);
    expect(isAdminPath('/admin/groups/123')).toBe(true);
    expect(isAdminPath('/my/groups')).toBe(false);
    expect(isAdminPath('/administration-notes')).toBe(false);
  });
});

describe('adminSectionOpen (the drawer\'s ADMINISTRATION section)', () => {
  it('adminSectionOpen_Wide_AlwaysOpen', () => {
    expect(adminSectionOpen(false, false, null)).toBe(true);
    expect(adminSectionOpen(false, false, false)).toBe(true);
  });

  it('adminSectionOpen_Narrow_ClosedByDefault', () => {
    expect(adminSectionOpen(true, false, null)).toBe(false);
  });

  it('adminSectionOpen_Narrow_AdminPageOpens_WhateverIsStored', () => {
    expect(adminSectionOpen(true, true, null)).toBe(true);
    expect(adminSectionOpen(true, true, false)).toBe(true);
  });

  it('adminSectionOpen_Narrow_StoredChoiceDecides', () => {
    expect(adminSectionOpen(true, false, true)).toBe(true);
    expect(adminSectionOpen(true, false, false)).toBe(false);
  });
});

describe('the stored state', () => {
  it('storeAdminOpen_ThenRead_RoundTrips', () => {
    const storage = memory();
    storeAdminOpen(() => storage, true);
    expect(storage.data[adminStorageKey]).toBe('1');
    expect(readAdminOpen(() => storage)).toBe(true);
    storeAdminOpen(() => storage, false);
    expect(readAdminOpen(() => storage)).toBe(false);
  });

  it('readAdminOpen_NothingOrJunk_Null', () => {
    expect(readAdminOpen(() => memory())).toBeNull();
    expect(readAdminOpen(() => memory({ [adminStorageKey]: 'maybe' }))).toBeNull();
    expect(readAdminOpen(() => undefined)).toBeNull();
  });

  it('storage_Blocked_NeitherThrows', () => {
    const blocked = () => { throw new Error('blocked'); };
    expect(readAdminOpen(blocked)).toBeNull();
    expect(() => storeAdminOpen(blocked, true)).not.toThrow();
  });
});

describe('NAVRAIL1: the wide sidebar fold', () => {
  it('readFolded_NothingStored_Expanded', () => {
    expect(readFolded(() => memory())).toBe(false);
    expect(readFolded(() => undefined)).toBe(false);
  });

  it('storeFolded_RoundTrips_AndStorageErrorsAreSwallowed', () => {
    const store = memory();
    storeFolded(() => store, true);
    expect(store.data[foldStorageKey]).toBe('1');
    expect(readFolded(() => store)).toBe(true);
    storeFolded(() => store, false);
    expect(readFolded(() => store)).toBe(false);
    const broken = () => { throw new Error('blocked'); };
    expect(() => storeFolded(broken, true)).not.toThrow();
    expect(readFolded(broken)).toBe(false);
  });
});
