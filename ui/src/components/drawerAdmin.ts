// UIMOB2: the ADMINISTRATION section of the side drawer folds on a phone (under 760 px). Its decisions, apart from the component.

export const adminStorageKey = 'ipath.drawer.admin';
// The drawer section folds below this width (the same breakpoint as the header's phone layout).
export const narrowQuery = '(max-width: 760px)';

export const isAdminPath = (path: string): boolean => path === '/admin' || path.startsWith('/admin/');

// Storage can be missing or throw (private mode, blocked storage): the section then simply starts closed.
export function readAdminOpen(storage: () => Storage | undefined): boolean | null {
  try {
    const value = storage()?.getItem(adminStorageKey);
    return value === '1' ? true : value === '0' ? false : null;
  } catch {
    return null;
  }
}

export function storeAdminOpen(storage: () => Storage | undefined, open: boolean): void {
  try {
    storage()?.setItem(adminStorageKey, open ? '1' : '0');
  } catch {
    // Not kept; the choice lasts until the page is reloaded.
  }
}

// Wide: always open (no toggle). Narrow: open on an admin page, else the stored choice, else closed.
export const adminSectionOpen = (narrow: boolean, onAdminPage: boolean, stored: boolean | null): boolean =>
  !narrow || onAdminPage || stored === true;
