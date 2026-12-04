import type { MediaCache } from '@ui/api/transport';
import { isPictureBlob, serverPath } from '@ui/api/transport';
import type { FileStore } from '../platform/types';
import { dayMs, isoMinus, policy } from './policy';
import type { Store } from './store';
import type { SyncCase } from './types';
import type { Vault } from './vault';

// The cache rules for pictures (mobile plan section 6):
//  - only /api/images/ addresses (pictures and the thumbnails of slides); a slide itself (/api/files/...) is never stored;
//  - small and medium thumbnails are "previews": kept as long as their case is kept (fetched ahead for the cases a sync stores);
//  - everything else (the large thumbnail, the original) is a full image: stored when it was shown, kept about a week from its last use;
//  - one cap for all pictures: when over it, full images go first, the least recently used first, then previews the same way.
export const isPreviewPath = (path: string) => /\/thumbnails\/(small|medium)$/.test(path);
export const isCacheablePath = (path: string) => path.startsWith('/api/images/') && !path.includes('?');
const imageIdOf = (path: string) => path.split('/')[3] ?? '';

export interface ImageCacheDeps {
  store: Store;
  files: FileStore;
  vault: Vault;
  now: () => Date;
  fetchPicture: (path: string) => Promise<Blob | null>;
  capBytes?: number;
}

export function createImageCache(deps: ImageCacheDeps) {
  const { store, files, vault } = deps;
  const cap = deps.capBytes ?? policy.imageCapBytes;
  const pending = new Set<string>();

  async function drop(paths: string[], names: string[]) {
    await store.removeImages(paths);
    for (const name of names) await files.remove(name);
  }

  async function enforceCap(): Promise<void> {
    const all = await store.images();
    let total = all.reduce((sum, i) => sum + i.size, 0);
    if (total <= cap) return;
    const order = [...all.filter((i) => i.kind === 'full'), ...all.filter((i) => i.kind === 'preview')];
    const paths: string[] = [];
    const names: string[] = [];
    for (const image of order) {
      if (total <= cap) break;
      total -= image.size;
      paths.push(image.path);
      names.push(image.file);
    }

    await drop(paths, names);
  }

  async function put(path: string, blob: Blob, caseId?: string): Promise<void> {
    if (!isCacheablePath(path) || pending.has(path) || blob.size > policy.imageMaxBytes) return;
    pending.add(path);
    try {
      const owner = caseId ?? (await store.ownerOfImage(imageIdOf(path)));
      // A picture of a case the phone does not hold is not kept: nothing would ever delete it with its case.
      if (!owner || !(await store.getCase(owner))) return;
      const sealed = await vault.seal(new Uint8Array(await blob.arrayBuffer()), blob.type || 'application/octet-stream');
      const previous = await store.image(path);
      const name = crypto.randomUUID().replaceAll('-', '');
      await files.write(name, sealed);
      const now = deps.now().toISOString();
      await store.putImage({ path, caseId: owner, kind: isPreviewPath(path) ? 'preview' : 'full', file: name, size: sealed.length, storedOn: now, usedOn: now });
      if (previous) await files.remove(previous.file);
      await enforceCap();
    } catch {
      // A picture that cannot be kept is shown from the network next time; it never fails the screen.
    } finally {
      pending.delete(path);
    }
  }

  async function get(path: string): Promise<Blob | null> {
    if (!isCacheablePath(path)) return null;
    const row = await store.image(path);
    if (!row) return null;
    const now = deps.now();
    if (row.kind === 'full' && row.usedOn < isoMinus(now, policy.fullImageDays * dayMs)) {
      await drop([row.path], [row.file]);
      return null;
    }

    const sealed = await files.read(row.file);
    const opened = sealed ? await vault.open(sealed) : null;
    if (!opened) {
      await drop([row.path], [row.file]);
      return null;
    }

    await store.touchImage(path, now.toISOString());
    return new Blob([opened.bytes as BlobPart], { type: opened.contentType });
  }

  // A picture the web view could not show: the stored row and its sealed file go, so the next read asks the network.
  async function remove(path: string): Promise<void> {
    const row = await store.image(path);
    if (row) await drop([row.path], [row.file]);
  }

  return {
    get,
    put,
    remove,

    // The hook for the shared image loader (ui/src/api/transport.ts).
    mediaCache: {
      get,
      put: (path, blob) => void put(path, blob),
      forget: (path) => remove(path),
    } satisfies MediaCache,

    // After a sync: the small thumbnail of every picture of the stored cases, one at a time (a phone on a slow line is not flooded).
    async prefetchPreviews(cases: SyncCase[]): Promise<void> {
      for (const c of cases) {
        for (const image of c.images) {
          const path = image.thumbnails?.small ? serverPath(image.thumbnails.small) : null;
          if (!path || !isCacheablePath(path)) continue;
          const held = await store.image(path);
          // No original is stored yet: the server answers its placeholder ("not kept"), which must never become the picture's preview (it would stay for as long as
          // the case, long after the original arrives). One kept by an older build is let go, so the real thumbnail is fetched when the image becomes available.
          if (image.available === false) {
            if (held) await drop([held.path], [held.file]);
            continue;
          }

          if (held) continue;
          const blob = await deps.fetchPicture(path).catch(() => null);
          // Only a picture is kept: a proxy's page that answered 200 would otherwise be the preview, and fail to show, for as long as the case is kept.
          if (blob && isPictureBlob(blob)) await put(path, blob, c.id);
        }
      }
    },

    // Full images not used for a week go, also while offline.
    // Also sealed files that no row names (a crash between the rows and the files, a lost case): skipped while a picture is being written.
    async sweep(): Promise<void> {
      const cutoff = isoMinus(deps.now(), policy.fullImageDays * dayMs);
      const old = (await store.images()).filter((i) => i.kind === 'full' && i.usedOn < cutoff);
      await drop(old.map((i) => i.path), old.map((i) => i.file));
      await enforceCap();
      if (pending.size === 0) {
        const known = new Set((await store.images()).map((i) => i.file));
        for (const name of await files.list()) if (!known.has(name) && pending.size === 0) await files.remove(name);
      }
    },

    forget: async (names: string[]) => {
      for (const name of names) await files.remove(name);
    },

    // Unpair, removed, expired: every file, the index and the key.
    async wipe(): Promise<void> {
      await files.removeAll();
      await vault.forgetKey();
    },
  };
}

export type ImageCache = ReturnType<typeof createImageCache>;
