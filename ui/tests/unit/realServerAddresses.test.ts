// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApp, h, nextTick, shallowRef, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import { createMemoryHistory, createRouter } from 'vue-router';
import { configureTransport, fetchPicture, HttpStatusError, NotAPictureError, pictureProblemOf, serverPath, setMediaCache, setPictureDiagnostics } from '../../src/api/transport';
import type { DocumentNode } from '../../src/api/types';
import { galleryTiles } from '../../src/content/documentTree';
import CaseGallery from '../../src/components/CaseGallery.vue';

// MOB7B: the strings the REAL server produces, not a stand-in's. ContentLinks builds every address as `new Uri(App:PublicBaseUrl, "api/images/{id}/thumbnails/small")`
// and `.ToString()`: with or without a trailing slash in the setting the result is the same absolute address (checked against the real Api, e2e/real/realserver.spec.ts).
const id = '01a21e59-3fec-7e2a-91b2-7e7fbfc1ceba';
const exact = {
  original: `https://ipath.example.org/api/images/${id}`,
  small: `https://ipath.example.org/api/images/${id}/thumbnails/small`,
  medium: `https://ipath.example.org/api/images/${id}/thumbnails/medium`,
  large: `https://ipath.example.org/api/images/${id}/thumbnails/large`,
  download: `https://ipath.example.org/api/files/${id}`,
};

// A picture answer. (jsdom's Blob is not undici's, so the body is bytes and the type a header.)
const pictureResponse = (type = 'image/jpeg') => new Response(new Uint8Array([1, 2, 3]), { status: 200, headers: { 'Content-Type': type } });

const configure = (baseUrl: string) => configureTransport({ baseUrl, bearer: true, headers: () => ({ Authorization: 'Bearer secret-token' }) });

afterEach(() => {
  configureTransport({});
  setPictureDiagnostics(null);
  setMediaCache(null);
  vi.unstubAllGlobals();
});

describe('serverPath with the strings of the real ContentLinks', () => {
  // How the app stores the paired address (normalizeServer: scheme and host in lower case, default port dropped, no trailing slash) and how a typed one may look.
  it.each(['https://ipath.example.org', 'https://ipath.example.org/', 'https://IPATH.EXAMPLE.ORG', 'https://ipath.example.org:443'])('serverPath_RealAddresses_BaseUrl_%s', (base) => {
    configure(base);
    expect(serverPath(exact.small)).toBe(`/api/images/${id}/thumbnails/small`);
    expect(serverPath(exact.medium)).toBe(`/api/images/${id}/thumbnails/medium`);
    expect(serverPath(exact.large)).toBe(`/api/images/${id}/thumbnails/large`);
    expect(serverPath(exact.original)).toBe(`/api/images/${id}`);
    expect(serverPath(exact.download)).toBe(`/api/files/${id}`);
  });

  it('serverPath_RealAddressOfAnotherHostThanThePairedOne_IsRefused', () => {
    configure('https://other.example.org');
    expect(serverPath(exact.small)).toBeNull();
  });
});

const node = (): DocumentNode => ({
  id, kind: 'Image', title: null, description: null, children: [], externalSlide: null, file: null, stain: null, magnification: null,
  image: {
    id, position: 1, originalFileName: 'sample-1-1.jpg', contentType: 'image/jpeg', size: 22047, original: exact.original,
    thumbnails: { small: exact.small, medium: exact.medium, large: exact.large }, available: true, kind: 'Image', download: exact.download,
  },
} as unknown as DocumentNode);

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
});

// Settles promises and renders without timers, so fake timers can stand for the retry's 3 seconds.
const flush = async () => {
  for (let i = 0; i < 30; i++) {
    await Promise.resolve();
    await nextTick();
  }
};

async function mountGallery(nodes: DocumentNode[]): Promise<{ root: HTMLElement; reread: (next: DocumentNode[]) => Promise<void> }> {
  const root = document.createElement('div');
  document.body.append(root);
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/:rest(.*)*', component: { render: () => null } }] });
  const i18n = createI18n({ legacy: false, locale: 'en', missingWarn: false, fallbackWarn: false, messages: { en: { shell: { case: { imageUnavailable: 'Image not available' } } } } });
  const tiles = shallowRef(galleryTiles(nodes));
  const app = createApp({
    render: () => h(CaseGallery, { caseId: 'case-1', tiles: tiles.value, folders: [], crumbs: [{ folderId: null, title: 'Case' }], description: null, highlightId: null }),
  });
  app.use(router).use(i18n);
  await router.push('/cases/case-1');
  app.mount(root);
  mounted.push({ app, root });
  await flush();
  return { root, reread: async (next) => { tiles.value = galleryTiles(next); await flush(); } };
}

const reasonLine = (root: HTMLElement) => root.querySelector('[data-testid="image-unavailable-reason"]')?.textContent;
const describeWithAttempts = (p: { reason: string; status: number | null }, attempts: number) => `${p.reason}/${p.status ?? '-'}/${attempts}`;

describe('CaseGallery in the app (token) with the real addresses', () => {
  beforeEach(() => {
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:tile', revokeObjectURL: () => undefined }));
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('gallery_RealAbsoluteThumbnailAddress_IsRequestedAsAPath_WithTheToken_AndShown', async () => {
    configure('https://ipath.example.org');
    const seen: { url: string; headers: Record<string, string> }[] = [];
    vi.stubGlobal('fetch', vi.fn((url: string, init: RequestInit) => {
      seen.push({ url, headers: init.headers as Record<string, string> });
      return Promise.resolve(pictureResponse());
    }));

    const { root } = await mountGallery([node()]);

    expect(seen.map((s) => s.url)).toEqual([`https://ipath.example.org/api/images/${id}/thumbnails/small`]);
    expect(seen[0]!.headers.Authorization).toBe('Bearer secret-token');
    expect(root.querySelector('a.th img')?.getAttribute('src')).toBe('blob:tile');
    expect(root.querySelector('[data-testid="image-unavailable"]')).toBeNull();
  });

  it('gallery_ARefusedAddress_ShowsThePlaceholder_SendsNothing_AndIsNeverRetried_NamesTheReasonOnlyWhenDiagnosticsAreInstalled', async () => {
    configure('https://other.example.org');
    const fetcher = vi.fn();
    vi.stubGlobal('fetch', fetcher);

    const plain = await mountGallery([node()]);
    expect(plain.root.querySelector('[data-testid="image-unavailable"]')).not.toBeNull();
    expect(reasonLine(plain.root)).toBeUndefined();

    setPictureDiagnostics({ record: () => undefined, describe: describeWithAttempts });
    const debug = await mountGallery([node()]);
    await vi.advanceTimersByTimeAsync(10_000);
    await flush();
    expect(reasonLine(debug.root)).toBe('address/-/1');
    expect(fetcher).not.toHaveBeenCalled();
  });

  it('gallery_AFirstFailureThenAnAnswer_IsRetriedAfterThreeSeconds_AndShowsThePicture', async () => {
    configure('https://ipath.example.org');
    const fetcher = vi.fn()
      .mockResolvedValueOnce(new Response('no', { status: 502 }))
      .mockResolvedValue(pictureResponse());
    vi.stubGlobal('fetch', fetcher);

    const { root } = await mountGallery([node()]);
    expect(fetcher).toHaveBeenCalledTimes(1);
    // While the retry waits there is neither a broken picture nor the placeholder.
    expect(root.querySelector('a.th img')).toBeNull();
    expect(root.querySelector('[data-testid="image-unavailable"]')).toBeNull();

    await vi.advanceTimersByTimeAsync(2900);
    await flush();
    expect(fetcher).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(200);
    await flush();

    expect(fetcher).toHaveBeenCalledTimes(2);
    expect(root.querySelector('a.th img')?.getAttribute('src')).toBe('blob:tile');
    expect(root.querySelector('[data-testid="image-unavailable"]')).toBeNull();
  });

  it.each([
    ['an HTTP refusal', () => Promise.resolve(new Response('no', { status: 504 })), 'http', 504],
    ['a connection that fails', () => Promise.reject(new TypeError('Failed to fetch')), 'network', null],
  ])('gallery_%s_Always_IsRetriedOnce_ThenThePlaceholderNamesTheLastReasonAndTheAttempts', async (_name, answer, reason, status) => {
    configure('https://ipath.example.org');
    const fetcher = vi.fn(answer);
    vi.stubGlobal('fetch', fetcher);
    const recorded: unknown[] = [];
    setPictureDiagnostics({ record: (p) => recorded.push(p), describe: describeWithAttempts });

    const { root } = await mountGallery([node()]);
    expect(reasonLine(root)).toBeUndefined();
    await vi.advanceTimersByTimeAsync(3100);
    await flush();
    await vi.advanceTimersByTimeAsync(60_000);
    await flush();

    expect(fetcher).toHaveBeenCalledTimes(2);
    expect(reasonLine(root)).toBe(`${reason}/${status ?? '-'}/2`);
    expect(recorded).toEqual([{ reason, status }, { reason, status }]);
  });

  it('gallery_ATileThatGaveUp_IsAskedAgainWhenTheCaseIsReadAgain_WithItsOwnSingleRetry', async () => {
    configure('https://ipath.example.org');
    const fetcher = vi.fn(() => Promise.resolve(new Response('no', { status: 503 })));
    vi.stubGlobal('fetch', fetcher);

    const { root, reread } = await mountGallery([node()]);
    await vi.advanceTimersByTimeAsync(3100);
    await flush();
    expect(fetcher).toHaveBeenCalledTimes(2);
    expect(root.querySelector('[data-testid="image-unavailable"]')).not.toBeNull();

    // Nothing more happens on its own, however long we wait.
    await vi.advanceTimersByTimeAsync(120_000);
    await flush();
    expect(fetcher).toHaveBeenCalledTimes(2);

    await reread([node()]);
    expect(fetcher).toHaveBeenCalledTimes(3);
    await vi.advanceTimersByTimeAsync(3100);
    await flush();
    await vi.advanceTimersByTimeAsync(120_000);
    await flush();
    expect(fetcher).toHaveBeenCalledTimes(4);
    expect(root.querySelector('[data-testid="image-unavailable"]')).not.toBeNull();
  });

  it('gallery_ATileThatLoaded_IsNotAskedAgainWhenTheCaseIsReadAgain', async () => {
    configure('https://ipath.example.org');
    const fetcher = vi.fn(() => Promise.resolve(pictureResponse()));
    vi.stubGlobal('fetch', fetcher);

    const { reread } = await mountGallery([node()]);
    await reread([node()]);

    expect(fetcher).toHaveBeenCalledTimes(1);
  });

  it('gallery_ATileWithoutAThumbnailAddress_IsNamedNoAddress_AndNeverRetried', async () => {
    configure('https://ipath.example.org');
    const fetcher = vi.fn();
    vi.stubGlobal('fetch', fetcher);
    setPictureDiagnostics({ record: () => undefined, describe: describeWithAttempts });
    const empty = node();
    (empty.image as { thumbnails: { small: string } }).thumbnails.small = '';

    const { root } = await mountGallery([empty]);
    await vi.advanceTimersByTimeAsync(10_000);
    await flush();

    expect(reasonLine(root)).toBe('noAddress/-/1');
    expect(fetcher).not.toHaveBeenCalled();
  });
});

describe('the reason classes (MOB7B review S2)', () => {
  it.each([
    ['an HTTP refusal', new HttpStatusError(404), { reason: 'http', status: 404 }],
    ['a failed connection', new TypeError('Failed to fetch'), { reason: 'network', status: null }],
    ['an answer that is not a picture', new NotAPictureError(), { reason: 'notAPicture', status: null }],
    ['an unexpected exception', new RangeError('boom'), { reason: 'other', status: null }],
    ['a thrown string', 'boom', { reason: 'other', status: null }],
  ])('pictureProblemOf_%s', (_name, error, expected) => {
    expect(pictureProblemOf(error)).toEqual(expected);
  });

  it('fetchPicture_A200ThatIsAProxysHtmlPage_IsNotAPicture_AndNothingIsStored', async () => {
    configure('https://ipath.example.org');
    const put = vi.fn();
    setMediaCache({ get: () => Promise.resolve(null), put });
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(new Response('<html>please sign in</html>', { status: 200, headers: { 'Content-Type': 'text/html' } }))));

    await expect(fetchPicture('/api/images/a/thumbnails/small')).rejects.toBeInstanceOf(NotAPictureError);
    expect(put).not.toHaveBeenCalled();
  });

  it.each(['image/jpeg', 'image/png', 'application/octet-stream'])('fetchPicture_%s_IsAPicture', async (type) => {
    configure('https://ipath.example.org');
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:x', revokeObjectURL: () => undefined }));
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(pictureResponse(type))));
    await expect(fetchPicture('/api/images/a')).resolves.toMatchObject({ cached: false });
  });
});

describe('CaseGallery reasons and retries, the rest of the classes', () => {
  beforeEach(() => {
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:tile', revokeObjectURL: () => undefined }));
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  const settle = async () => {
    await vi.advanceTimersByTimeAsync(3100);
    await flush();
    await vi.advanceTimersByTimeAsync(60_000);
    await flush();
  };

  it('gallery_AnAnswerThatIsNotAPicture_IsNamedAsSuch_AfterItsOneRetry', async () => {
    configure('https://ipath.example.org');
    const fetcher = vi.fn(() => Promise.resolve(new Response('<html></html>', { status: 200, headers: { 'Content-Type': 'text/html' } })));
    vi.stubGlobal('fetch', fetcher);
    setPictureDiagnostics({ record: () => undefined, describe: describeWithAttempts });
    const { root } = await mountGallery([node()]);
    await settle();
    expect(reasonLine(root)).toBe('notAPicture/-/2');
    expect(fetcher).toHaveBeenCalledTimes(2);
  });

  it('gallery_AnUnexpectedException_IsNamedOther_NotAddressRefused_AndNotRetried', async () => {
    configureTransport({ baseUrl: 'https://ipath.example.org', bearer: true, headers: () => { throw new RangeError('boom'); } });
    const fetcher = vi.fn();
    vi.stubGlobal('fetch', fetcher);
    setPictureDiagnostics({ record: () => undefined, describe: describeWithAttempts });
    const { root } = await mountGallery([node()]);
    await settle();
    expect(reasonLine(root)).toBe('other/-/1');
    expect(fetcher).not.toHaveBeenCalled();
  });

  it.each([401, 403, 404, 429])('gallery_Http%i_IsNotRetried', async (status) => {
    configure('https://ipath.example.org');
    const fetcher = vi.fn(() => Promise.resolve(new Response('no', { status })));
    vi.stubGlobal('fetch', fetcher);
    setPictureDiagnostics({ record: () => undefined, describe: describeWithAttempts });
    const { root } = await mountGallery([node()]);
    await settle();
    expect(reasonLine(root)).toBe(`http/${status}/1`);
    expect(fetcher).toHaveBeenCalledTimes(1);
  });

  it.each([500, 502, 503, 504, 408])('gallery_Http%i_IsRetriedOnce', async (status) => {
    configure('https://ipath.example.org');
    const fetcher = vi.fn(() => Promise.resolve(new Response('no', { status })));
    vi.stubGlobal('fetch', fetcher);
    await mountGallery([node()]);
    await settle();
    expect(fetcher).toHaveBeenCalledTimes(2);
  });

  // MOB7B review M2: the web UI (cookie) has no retry; and nothing waits after the gallery is gone.
  it('gallery_InTheWebUi_AnImageErrorIsThePlaceholderAtOnce_NoTimerNoSecondAttempt', async () => {
    configureTransport({});
    const fetcher = vi.fn();
    vi.stubGlobal('fetch', fetcher);
    const { root } = await mountGallery([node()]);
    root.querySelector('a.th img')!.dispatchEvent(new Event('error'));
    await flush();
    expect(root.querySelector('[data-testid="image-unavailable"]')).not.toBeNull();
    expect(vi.getTimerCount()).toBe(0);
    await vi.advanceTimersByTimeAsync(10_000);
    await flush();
    expect(root.querySelector('[data-testid="image-unavailable"]')).not.toBeNull();
    expect(fetcher).not.toHaveBeenCalled();
  });

  it('gallery_Unmounted_WhileTheRetryWaits_LeavesNoTimer', async () => {
    configure('https://ipath.example.org');
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(new Response('no', { status: 503 }))));
    await mountGallery([node()]);
    expect(vi.getTimerCount()).toBe(1);
    for (const { app, root } of mounted.splice(0)) {
      app.unmount();
      root.remove();
    }

    expect(vi.getTimerCount()).toBe(0);
  });
});

describe('a stored picture that cannot be shown (MOB7B review S1)', () => {
  beforeEach(() => {
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: () => 'blob:tile', revokeObjectURL: () => undefined }));
  });

  const stored = () => {
    const forget = vi.fn(() => Promise.resolve());
    const get = vi.fn(() => Promise.resolve(new Blob(['this is not an image'], { type: 'text/plain' })));
    const put = vi.fn();
    setMediaCache({ get, put, forget });
    return { forget, get, put };
  };

  it('gallery_ACachedBlobTheWebViewCannotDecode_IsDropped_AndTheNetworkIsAskedOnce_SoThePictureShows', async () => {
    configure('https://ipath.example.org');
    const { forget, get, put } = stored();
    const fetcher = vi.fn(() => Promise.resolve(pictureResponse()));
    vi.stubGlobal('fetch', fetcher);
    const recorded: unknown[] = [];
    setPictureDiagnostics({ record: (p) => recorded.push(p), describe: describeWithAttempts });

    const { root } = await mountGallery([node()]);
    expect(get).toHaveBeenCalledTimes(1);
    expect(fetcher).not.toHaveBeenCalled();
    root.querySelector('a.th img')!.dispatchEvent(new Event('error'));
    await flush();

    expect(forget).toHaveBeenCalledWith(`/api/images/${id}/thumbnails/small`);
    expect(fetcher).toHaveBeenCalledTimes(1);
    // The network read did not ask the copy again, and replaced the dropped entry.
    expect(get).toHaveBeenCalledTimes(1);
    expect(put).toHaveBeenCalledTimes(1);
    expect(root.querySelector('a.th img')).not.toBeNull();
    expect(root.querySelector('[data-testid="image-unavailable"]')).toBeNull();
    expect(recorded).toEqual([{ reason: 'cache', status: null }]);
  });

  it('gallery_TheNetworkBytesFailToDecodeToo_IsNotAPicture_NotAnotherCacheRound', async () => {
    configure('https://ipath.example.org');
    const { forget } = stored();
    const fetcher = vi.fn(() => Promise.resolve(pictureResponse()));
    vi.stubGlobal('fetch', fetcher);
    const recorded: unknown[] = [];
    setPictureDiagnostics({ record: (p) => recorded.push(p), describe: describeWithAttempts });

    const { root } = await mountGallery([node()]);
    root.querySelector('a.th img')!.dispatchEvent(new Event('error'));
    await flush();
    root.querySelector('a.th img')!.dispatchEvent(new Event('error'));
    await flush();

    expect(forget).toHaveBeenCalledTimes(1);
    expect(fetcher).toHaveBeenCalledTimes(1);
    expect(recorded).toEqual([{ reason: 'cache', status: null }, { reason: 'notAPicture', status: null }]);
  });
});
