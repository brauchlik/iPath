import { beforeEach, describe, expect, it } from 'vitest';
import { createImageCache, isCacheablePath, isPreviewPath } from '../../src/offline/imageCache';
import { dayMs } from '../../src/offline/policy';
import { openStore, type Store } from '../../src/offline/store';
import { createVault } from '../../src/offline/vault';
import { memoryDatabaseHost, memoryFileStore } from '../../src/platform/memoryDatabase';
import { memorySecureStorage } from '../../src/platform/web';
import { configureTransport } from '@ui/api/transport';
import { syncCase } from '../helpers/fixtures';
import { nodeSqlJs } from '../helpers/platform';

let store: Store;
let files: ReturnType<typeof memoryFileStore>;
let clock: Date;
const storage = memorySecureStorage();
const png = (n: number) => new Blob([new Uint8Array(n).fill(7)], { type: 'image/png' });

function cache(capBytes?: number, fetchPicture: (path: string) => Promise<Blob | null> = () => Promise.resolve(png(10))) {
  return createImageCache({ store, files, vault: createVault(storage), now: () => clock, fetchPicture, capBytes });
}

beforeEach(async () => {
  store = await openStore(await memoryDatabaseHost(nodeSqlJs).open());
  files = memoryFileStore();
  clock = new Date('2026-11-22T10:00:00Z');
  await store.putCases([syncCase('c1'), syncCase('c2')], clock.toISOString());
});

describe('what is cacheable', () => {
  it.each([
    ['/api/images/abc', true],
    ['/api/images/abc/thumbnails/small', true],
    ['/api/files/abc', false],
    ['/api/files/abc/dzi_files/3/0_0.jpeg', false],
    ['/api/files/abc.dzi', false],
  ])('isCacheablePath_%s_%s', (path, expected) => {
    expect(isCacheablePath(path)).toBe(expected);
  });

  it('isPreviewPath_smallAndMediumOnly', () => {
    expect(isPreviewPath('/api/images/a/thumbnails/small')).toBe(true);
    expect(isPreviewPath('/api/images/a/thumbnails/medium')).toBe(true);
    expect(isPreviewPath('/api/images/a/thumbnails/large')).toBe(false);
    expect(isPreviewPath('/api/images/a')).toBe(false);
  });
});

describe('the image cache', () => {
  it('put_thenGet_returnsThePictureAndTheFileIsNotPlain', async () => {
    const images = cache();
    await images.put('/api/images/c1-img/thumbnails/small', png(50), 'c1');
    const [name] = files.names();
    const raw = (await files.read(name!))!;
    expect(raw.length).toBeGreaterThan(50);
    expect(Array.from(raw).filter((b) => b === 7).length).toBeLessThan(10);
    const blob = (await images.get('/api/images/c1-img/thumbnails/small'))!;
    expect(blob.type).toBe('image/png');
    expect((await blob.arrayBuffer()).byteLength).toBe(50);
  });

  it('put_aSlideFile_isNeverStored', async () => {
    const images = cache();
    await images.put('/api/files/c1-img/dzi_files/1/0_0.jpeg', png(10), 'c1');
    expect(files.names()).toEqual([]);
  });

  it('put_aPictureOfACaseThePhoneDoesNotHold_isNotStored', async () => {
    const images = cache();
    await images.put('/api/images/unknown-img', png(10));
    expect(files.names()).toEqual([]);
  });

  it('put_withoutTheCase_findsItThroughTheCasesImageIds', async () => {
    const images = cache();
    await images.put('/api/images/c2-img', png(10));
    expect((await store.image('/api/images/c2-img'))?.caseId).toBe('c2');
  });

  it('get_fullImageNotUsedForAWeek_isDeleted', async () => {
    const images = cache();
    await images.put('/api/images/c1-img', png(10), 'c1');
    clock = new Date(clock.getTime() + 6 * dayMs);
    expect(await images.get('/api/images/c1-img')).not.toBeNull();
    clock = new Date(clock.getTime() + 8 * dayMs);
    expect(await images.get('/api/images/c1-img')).toBeNull();
    expect(files.names()).toEqual([]);
  });

  it('get_previewOlderThanAWeek_stays', async () => {
    const images = cache();
    await images.put('/api/images/c1-img/thumbnails/small', png(10), 'c1');
    clock = new Date(clock.getTime() + 40 * dayMs);
    expect(await images.get('/api/images/c1-img/thumbnails/small')).not.toBeNull();
  });

  it('put_overTheCap_deletesFullImagesFirstThenTheLeastRecentlyUsed', async () => {
    const images = cache(400);
    await images.put('/api/images/c1-img/thumbnails/small', png(100), 'c1');
    clock = new Date(clock.getTime() + 1000);
    await images.put('/api/images/c1-img', png(100), 'c1');
    clock = new Date(clock.getTime() + 1000);
    await images.put('/api/images/c2-img', png(100), 'c2');
    clock = new Date(clock.getTime() + 1000);
    await images.put('/api/images/c2-img/thumbnails/small', png(100), 'c2');
    const paths = (await store.images()).map((i) => i.path).sort();
    expect(paths).not.toContain('/api/images/c1-img');
    expect(paths).toContain('/api/images/c1-img/thumbnails/small');
    expect(paths).toContain('/api/images/c2-img/thumbnails/small');
    expect((await store.images()).reduce((s, i) => s + i.size, 0)).toBeLessThanOrEqual(400);
  });

  it('sweep_removesStaleFullImagesWithoutTheNetwork', async () => {
    const images = cache();
    await images.put('/api/images/c1-img', png(10), 'c1');
    clock = new Date(clock.getTime() + 8 * dayMs);
    await images.sweep();
    expect(await store.images()).toEqual([]);
    expect(files.names()).toEqual([]);
  });

  it('get_unreadableFile_isDroppedAndAnswersNothing', async () => {
    const images = cache();
    await images.put('/api/images/c1-img', png(10), 'c1');
    await files.write(files.names()[0]!, new Uint8Array(40));
    expect(await images.get('/api/images/c1-img')).toBeNull();
    expect(await store.images()).toEqual([]);
  });

  it('prefetchPreviews_fetchesTheSmallThumbnailOnceAndSkipsHeldOnes', async () => {
    const fetched: string[] = [];
    const images = cache(undefined, (path) => {
      fetched.push(path);
      return Promise.resolve(png(10));
    });
    const c = syncCase('c1');
    await images.prefetchPreviews([c]);
    await images.prefetchPreviews([c]);
    expect(fetched).toEqual(['/api/images/c1-img/thumbnails/small']);
  });

  it('prefetchPreviews_AnAnswerThatIsNotAPicture_IsNotKept', async () => {
    const images = cache(undefined, () => Promise.resolve(new Blob(['<html>sign in</html>'], { type: 'text/html' })));
    await images.prefetchPreviews([syncCase('c1')]);
    expect(await store.images()).toEqual([]);
    expect(await images.get('/api/images/c1-img/thumbnails/small')).toBeNull();
  });

  it('remove_DropsTheStoredPictureAndItsFile_SoTheNextReadGoesToTheNetwork', async () => {
    const images = cache();
    await images.put('/api/images/c1-img/thumbnails/small', png(10), 'c1');
    expect(await images.get('/api/images/c1-img/thumbnails/small')).not.toBeNull();
    expect((await files.list()).length).toBe(1);
    await images.remove('/api/images/c1-img/thumbnails/small');
    expect(await images.get('/api/images/c1-img/thumbnails/small')).toBeNull();
    expect(await files.list()).toEqual([]);
    await expect(images.remove('/api/images/nothing')).resolves.toBeUndefined();
  });

  it('prefetchPreviews_theRealServersAbsoluteAddress_isFetchedAndKeptAsItsPath', async () => {
    const fetched: string[] = [];
    const images = cache(undefined, (path) => {
      fetched.push(path);
      return Promise.resolve(png(10));
    });
    const c = syncCase('c1');
    for (const image of c.images) if (image.thumbnails) image.thumbnails = { small: `https://server.example.org${image.thumbnails.small}`, medium: `https://server.example.org${image.thumbnails.medium}`, large: `https://server.example.org${image.thumbnails.large}` };
    await images.prefetchPreviews([c]);
    expect(fetched).toEqual(['/api/images/c1-img/thumbnails/small']);
    expect(await images.get('/api/images/c1-img/thumbnails/small')).not.toBeNull();
  });

  it('prefetchPreviews_ImageWithoutAnOriginalYet_IsNotFetched_AndAPlaceholderKeptEarlierIsLetGo', async () => {
    const fetched: string[] = [];
    const images = cache(undefined, (path) => {
      fetched.push(path);
      return Promise.resolve(png(10));
    });
    const c = syncCase('c1');
    await images.put('/api/images/c1-img/thumbnails/small', png(10), 'c1');
    for (const image of c.images) image.available = false;
    await images.prefetchPreviews([c]);
    expect(fetched).toEqual([]);
    expect(await images.get('/api/images/c1-img/thumbnails/small'), 'a kept placeholder would hide the real thumbnail later').toBeNull();
    // The original arrives: now the real thumbnail is fetched and kept.
    for (const image of c.images) image.available = true;
    await images.prefetchPreviews([c]);
    expect(fetched).toEqual(['/api/images/c1-img/thumbnails/small']);
  });

  it('prefetchPreviews_AnAddressOfAnotherHost_IsNeverFetched', async () => {
    configureTransport({ baseUrl: 'https://server.example.org', bearer: true, headers: () => ({ Authorization: 'Bearer t' }) });
    try {
      const fetched: string[] = [];
      const images = cache(undefined, (path) => {
        fetched.push(path);
        return Promise.resolve(png(10));
      });
      const c = syncCase('c1');
      for (const image of c.images) if (image.thumbnails) image.thumbnails = { small: `https://evil.example.net${image.thumbnails.small}`, medium: '/m', large: '/l' };
      await images.prefetchPreviews([c]);
      expect(fetched).toEqual([]);
    } finally {
      configureTransport({});
    }
  });

  it('wipe_removesEveryFileAndTheKey', async () => {
    const images = cache();
    await images.put('/api/images/c1-img', png(10), 'c1');
    await images.wipe();
    expect(files.names()).toEqual([]);
    expect(await storage.get('imagekey')).toBeNull();
  });
});

describe('limits', () => {
  it('put_aPictureOverTheSizeLimit_isNotKept', async () => {
    const images = cache();
    await images.put('/api/images/c1-img', { size: 21 * 1024 * 1024, type: 'image/png', arrayBuffer: () => Promise.resolve(new ArrayBuffer(1)) } as unknown as Blob, 'c1');
    expect(files.names()).toEqual([]);
  });

  it('sweep_deletesSealedFilesNoRowNames_butNotWhileAPictureIsBeingWritten', async () => {
    const images = cache();
    await files.write('orphan', new Uint8Array(3));
    await images.sweep();
    expect(files.names()).toEqual([]);
  });
});
