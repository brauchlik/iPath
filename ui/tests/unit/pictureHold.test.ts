// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { configureTransport, setMediaCache } from '../../src/api/transport';
import { adoptPicture, heldPicture, pictureShown, preloadMaxBytes, preloadPicture, wantPictures } from '../../src/content/pictureHold';

// MOB7: the neighbours of the picture in full screen. In the app (device token) a held picture is an object URL the viewer takes instead of asking again.
const image = (url: string) => ({ kind: 'image' as const, url });
const small = 1234;
let counter = 0;
let fetched: string[];
let revoked: string[];

beforeEach(() => {
  counter = 0;
  fetched = [];
  revoked = [];
  configureTransport({ baseUrl: 'https://server.example.org', bearer: true, headers: () => ({ Authorization: 'Bearer test-token' }) });
  vi.stubGlobal('fetch', vi.fn((address: string) => {
    fetched.push(address);
    return Promise.resolve(new Response(new Uint8Array([1, 2, 3]), { status: 200, headers: { 'Content-Type': 'image/png' } }));
  }));
  URL.createObjectURL = () => `blob:test/${++counter}`;
  URL.revokeObjectURL = (url: string) => {
    revoked.push(url);
  };
});

afterEach(() => {
  wantPictures([]);
  setMediaCache(null);
  Reflect.deleteProperty(navigator, 'connection');
  configureTransport({});
  vi.unstubAllGlobals();
});

describe('pictureHold', () => {
  it('preloadPicture_AnAddressNobodyWants_IsNotFetched', () => {
    wantPictures(['/api/images/a']);
    preloadPicture(image('/api/images/b'), small);
    expect(fetched).toEqual([]);
  });

  it('preloadPicture_AWantedImage_IsFetchedOnceWithTheHeader_AndHeld', async () => {
    wantPictures(['/api/images/a']);
    preloadPicture(image('/api/images/a'), small);
    preloadPicture(image('/api/images/a'), small);
    expect(fetched).toEqual(['https://server.example.org/api/images/a']);
    await expect(heldPicture('/api/images/a')).resolves.toBe('blob:test/1');
  });

  it('preloadPicture_ASlideOrNothing_IsSkipped', () => {
    wantPictures(['/api/files/s/dzi']);
    preloadPicture({ kind: 'dzi', url: '/api/files/s/dzi' });
    preloadPicture({ kind: 'tiff', url: '/api/files/s' });
    preloadPicture(null);
    expect(fetched).toEqual([]);
  });

  it('wantPictures_LetsGoOfWhatIsNoLongerNeighbour_RevokesItsUrl', async () => {
    wantPictures(['/api/images/a', '/api/images/b']);
    preloadPicture(image('/api/images/a'), small);
    preloadPicture(image('/api/images/b'), small);
    await heldPicture('/api/images/b');
    wantPictures(['/api/images/b']);
    await Promise.resolve();
    await Promise.resolve();
    expect(heldPicture('/api/images/a')).toBeNull();
    expect(revoked).toEqual(['blob:test/1']);
    expect(heldPicture('/api/images/b')).not.toBeNull();
  });

  it('adoptPicture_APictureTheViewerIsLeaving_IsHeldOnlyWhileItIsWanted', async () => {
    wantPictures(['/api/images/a']);
    expect(adoptPicture('/api/images/a', 'blob:mine/1')).toBe(true);
    await expect(heldPicture('/api/images/a')).resolves.toBe('blob:mine/1');
    expect(adoptPicture('/api/images/a', 'blob:mine/2'), 'already held').toBe(false);
    expect(adoptPicture('/api/images/z', 'blob:mine/3'), 'not wanted').toBe(false);
  });

  it('preloadPicture_AFailedFetch_IsForgotten_SoTheViewerAsksItself', async () => {
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(new Response('no', { status: 500 }))));
    wantPictures(['/api/images/a']);
    preloadPicture(image('/api/images/a'), small);
    await heldPicture('/api/images/a')?.catch(() => undefined);
    await Promise.resolve();
    expect(heldPicture('/api/images/a')).toBeNull();
  });

  it('preloadPicture_UnknownOrLargeSize_IsSkipped_TheLimitItselfIsFetched', () => {
    wantPictures(['/api/images/a', '/api/images/b', '/api/images/c', '/api/images/d']);
    preloadPicture(image('/api/images/a'), undefined);
    preloadPicture(image('/api/images/b'), 0);
    preloadPicture(image('/api/images/c'), preloadMaxBytes + 1);
    expect(fetched, 'unknown, zero and over the limit').toEqual([]);
    preloadPicture(image('/api/images/d'), preloadMaxBytes);
    expect(fetched).toEqual(['https://server.example.org/api/images/d']);
    expect(preloadMaxBytes).toBe(8 * 1024 * 1024);
  });

  it('preloadPicture_ThePhoneSaysDataSaver_IsSkipped', () => {
    Object.defineProperty(navigator, 'connection', { configurable: true, value: { saveData: true } });
    wantPictures(['/api/images/a']);
    preloadPicture(image('/api/images/a'), small);
    expect(fetched).toEqual([]);
    Object.defineProperty(navigator, 'connection', { configurable: true, value: { saveData: false } });
    preloadPicture(image('/api/images/a'), small);
    expect(fetched).toEqual(['https://server.example.org/api/images/a']);
  });

  it('preloadPicture_NeverWritesTheOfflineCopy_OnlyAPictureThatWasShownIsStored', async () => {
    const put = vi.fn();
    setMediaCache({ get: () => Promise.resolve(null), put });
    wantPictures(['/api/images/a']);
    preloadPicture(image('/api/images/a'), small);
    await heldPicture('/api/images/a');
    expect(put, 'a preloaded picture nobody looked at is not stored').not.toHaveBeenCalled();
    pictureShown('/api/images/a');
    pictureShown('/api/images/a');
    expect(put, 'shown: stored, once').toHaveBeenCalledTimes(1);
    expect(put.mock.calls[0]?.[0]).toBe('/api/images/a');
  });

  it('pictureShown_APictureAlreadyInTheCopy_IsNotWrittenAgain', async () => {
    const put = vi.fn();
    setMediaCache({ get: () => Promise.resolve(new Blob(['x'])), put });
    wantPictures(['/api/images/a']);
    preloadPicture(image('/api/images/a'), small);
    await heldPicture('/api/images/a');
    pictureShown('/api/images/a');
    expect(put).not.toHaveBeenCalled();
  });

  it('wantPictures_ANeighbourNoLongerNeeded_AbortsItsFetch', async () => {
    const signals: AbortSignal[] = [];
    vi.stubGlobal('fetch', vi.fn((_address: string, init: RequestInit) => {
      signals.push(init.signal as AbortSignal);
      return new Promise<Response>((_resolve, reject) => {
        (init.signal as AbortSignal).addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')));
      });
    }));
    wantPictures(['/api/images/a', '/api/images/b']);
    preloadPicture(image('/api/images/a'), small);
    preloadPicture(image('/api/images/b'), small);
    expect(signals.map((signal) => signal.aborted)).toEqual([false, false]);
    wantPictures(['/api/images/b']);
    expect(signals.map((signal) => signal.aborted), 'the one the person moved away from is aborted, the other goes on').toEqual([true, false]);
    wantPictures([]);
    expect(signals.every((signal) => signal.aborted), 'leaving full screen aborts all').toBe(true);
    await Promise.resolve();
    expect(heldPicture('/api/images/a')).toBeNull();
  });
});
