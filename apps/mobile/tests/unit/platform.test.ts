import { describe, expect, it, vi } from 'vitest';
import { createQrScanner, type ScannerDeps } from '../../src/platform/qrScanner';
import { ScanError } from '../../src/platform/types';
import { memorySecureStorage, webPlatform } from '../../src/platform/web';

describe('secure storage (browser stand-in)', () => {
  it('set_Get_Remove', async () => {
    const storage = memorySecureStorage();
    expect(await storage.get('k')).toBeNull();
    await storage.set('k', 'v');
    expect(await storage.get('k')).toBe('v');
    await storage.remove('k');
    expect(await storage.get('k')).toBeNull();
  });

  it('set_NeverTouchesTheWebViewStorage', async () => {
    const touched: string[] = [];
    const fake = { getItem: () => (touched.push('get'), null), setItem: () => touched.push('set'), removeItem: () => touched.push('remove'), clear: () => touched.push('clear'), key: () => null, length: 0 };
    vi.stubGlobal('localStorage', fake);
    vi.stubGlobal('sessionStorage', fake);
    vi.stubGlobal('indexedDB', { open: () => touched.push('idb') });
    const storage = memorySecureStorage();

    await storage.set('pairing', 'ipd_secret');
    await storage.get('pairing');

    expect(touched).toEqual([]);
    vi.unstubAllGlobals();
  });

  it('webPlatform_NamesItselfWeb_AndHasTheInterface', () => {
    const platform = webPlatform();
    expect(platform.name).toBe('web');
    expect(typeof platform.qrScanner.start).toBe('function');
    expect(typeof platform.lifecycle.onActiveChange).toBe('function');
  });
});

describe('qr scanner', () => {
  const tracks = [{ stop: vi.fn() }];
  const stream = { getTracks: () => tracks } as unknown as MediaStream;
  const video = () => ({ srcObject: null as unknown, videoWidth: 4, videoHeight: 4, play: () => Promise.resolve(), setAttribute: () => {} }) as unknown as HTMLVideoElement;
  const canvas = () => ({
    width: 0,
    height: 0,
    getContext: () => ({ drawImage: () => {}, getImageData: () => ({ data: new Uint8ClampedArray(64), width: 4, height: 4 }) }) as unknown as CanvasRenderingContext2D,
  });

  function deps(overrides: Partial<ScannerDeps>): () => ScannerDeps {
    return () => ({
      getUserMedia: () => Promise.resolve(stream),
      decode: () => null,
      schedule: (frame) => {
        const timer = setTimeout(frame, 0);
        return () => clearTimeout(timer);
      },
      canvas,
      ...overrides,
    });
  }

  it('start_FramesDecode_ReportsTheTextOnce_AndStopReleasesTheCamera', async () => {
    const decode = vi.fn().mockReturnValueOnce(null).mockReturnValueOnce('ipath://pair?server=x&code=y');
    const texts: string[] = [];
    const element = video();

    const handle = await createQrScanner(deps({ decode })).start(element, (text) => texts.push(text));
    await vi.waitFor(() => expect(texts).toHaveLength(1));
    handle.stop();

    expect(texts).toEqual(['ipath://pair?server=x&code=y']);
    expect(tracks[0]?.stop).toHaveBeenCalled();
    expect(element.srcObject).toBeNull();
  });

  it.each([
    ['NotAllowedError', 'denied'],
    ['SecurityError', 'denied'],
    ['NotFoundError', 'unavailable'],
  ])('start_CameraError_%s_Is_%s', async (name, reason) => {
    const refuse = () => Promise.reject(Object.assign(new Error('x'), { name }));
    const error = await createQrScanner(deps({ getUserMedia: refuse })).start(video(), () => {}).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ScanError);
    expect((error as ScanError).reason).toBe(reason);
  });
});
