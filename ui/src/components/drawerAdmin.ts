// UIMOB2: the ADMINISTRATION section of the side drawer folds on a phone (under 760 px). Its decisions, apart from the component.

export const adminStorageKey = 'ipath.drawer.admin';
// The drawer section folds below this width (the same breakpoint as the header's phone layout).
export const narrowQuery = '(max-width: 760px)';
// Under this width the closed drawer is off screen (a phone); between it and the narrow limit the closed sidebar is the 60 px icon rail.
// Keep in step with the phone block of main.css (.side is translated away and hidden at max-width: 560px).
export const phoneQuery = '(max-width: 560px)';

// NAVRAIL1: over this width the sidebar is the full 264 px one; ☰ then folds it to the 60 px icon rail and back (the same rail the tablet has). Keep in step with the tablet block of main.css (max-width: 960px).
export const wideQuery = '(min-width: 961px)';
export const foldStorageKey = 'ipath.nav.folded';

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

// The section only folds where the sidebar really is the full drawer: narrow, and either on a phone (where the sidebar is a drawer, open or not) or with the drawer open
// (between a phone and 760 px the closed sidebar is the icon rail: no toggle there, the entries show as icons). Wide: never.
export const adminFoldable = (narrow: boolean, phone: boolean, drawerOpen: boolean): boolean => narrow && (phone || drawerOpen);

// NAVRAIL1: the wide sidebar is expanded unless the user folded it; the choice applies to every page and is kept in the browser.
export function readFolded(storage: () => Storage | undefined): boolean {
  try {
    return storage()?.getItem(foldStorageKey) === '1';
  } catch {
    return false;
  }
}

export function storeFolded(storage: () => Storage | undefined, folded: boolean): void {
  try {
    storage()?.setItem(foldStorageKey, folded ? '1' : '0');
  } catch {
    // Not kept; the choice lasts until the page is reloaded.
  }
}
