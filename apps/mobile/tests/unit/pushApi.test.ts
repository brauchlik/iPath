import { beforeEach, describe, expect, it, vi } from 'vitest';

const request = vi.fn();
vi.mock('@ui/api/http', () => ({ request }));

describe('push api', () => {
  beforeEach(() => request.mockReset());

  it('putToken_TokenInTheBodyOnly_NeverInTheAddress', async () => {
    request.mockResolvedValue({ ok: true, data: undefined });
    const { pushApi } = await import('../../src/notices/pushApi');
    expect(await pushApi.putToken('abc-123')).toBe('stored');
    expect(request).toHaveBeenCalledWith('PUT', '/api/devices/self/push-token', { token: 'abc-123' });
    expect(String(request.mock.calls[0]?.[1])).not.toContain('abc-123');
  });

  it('putToken_PushOffAndOtherFailures_AreTold', async () => {
    const { pushApi } = await import('../../src/notices/pushApi');
    request.mockResolvedValue({ ok: false, status: 409, code: 'Push.Off', errors: {} });
    expect(await pushApi.putToken('t')).toBe('off');
    request.mockResolvedValue({ ok: false, status: 429, code: null, errors: {} });
    expect(await pushApi.putToken('t')).toBe('failed');
  });

  it('serverUsesPush_ReadsTheDevicesOwnRow_UnreachableIsNull', async () => {
    const { pushApi } = await import('../../src/notices/pushApi');
    request.mockResolvedValue({ ok: true, data: { pushOn: true } });
    expect(await pushApi.serverUsesPush()).toBe(true);
    expect(request).toHaveBeenLastCalledWith('GET', '/api/devices/self');
    request.mockResolvedValue({ ok: true, data: { pushOn: false } });
    expect(await pushApi.serverUsesPush()).toBe(false);
    request.mockResolvedValue({ ok: false, status: 0, code: null, errors: {} });
    expect(await pushApi.serverUsesPush()).toBeNull();
  });
});
