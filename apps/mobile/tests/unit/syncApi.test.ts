import { afterEach, describe, expect, it, vi } from 'vitest';
import { configureTransport } from '@ui/api/transport';
import { isSyncAnswer, normalise, postSync } from '../../src/offline/syncApi';

afterEach(() => {
  configureTransport({});
  vi.unstubAllGlobals();
});

describe('the sync answer as the engine reads it', () => {
  it('normalise_fieldsTheServerLeavesOut_areNullOrEmpty', () => {
    expect(normalise({ serverTime: 't' })).toEqual({ serverTime: 't', position: null, cursor: null, cases: [], visible: null, gone: [] });
    expect(normalise({ visible: { hash: 'h' } as never })).toMatchObject({ visible: { hash: 'h', ids: null } });
  });

  it('postSync_answerWithoutNullFields_endsThePaging', async () => {
    configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({ Authorization: 'Bearer t' }) });
    vi.stubGlobal('fetch', () => Promise.resolve(new Response(JSON.stringify({ serverTime: 't', position: 'p1', cases: [], visible: { hash: 'h' } }), { status: 200, headers: { 'Content-Type': 'application/json' } })));
    const result = await postSync({ limit: 25 });
    expect(result.ok && result.data.cursor).toBeNull();
    expect(result.ok && result.data.gone).toEqual([]);
  });

  it('postSync_sendsTheTokenInTheHeaderOnly_noCookie_noRedirect_noStore', async () => {
    configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({ Authorization: 'Bearer t' }) });
    const fetcher = vi.fn().mockResolvedValue(new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } }));
    vi.stubGlobal('fetch', fetcher);
    await postSync({ ids: ['a'] });
    const [url, init] = fetcher.mock.calls[0] as [string, RequestInit];
    expect(url).toBe('https://ipath.example.test/api/sync');
    expect(init).toMatchObject({ method: 'POST', credentials: 'omit', redirect: 'error', cache: 'no-store' });
    expect((init.headers as Record<string, string>).Authorization).toBe('Bearer t');
    expect(Object.keys(init.headers as Record<string, string>).map((k) => k.toLowerCase())).not.toContain('accept-encoding');
  });

  it('postSync_429WithRetryAfter_carriesTheWait_401TellsTheConnection', async () => {
    const unauthorized = vi.fn();
    configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({}), onUnauthorized: unauthorized });
    vi.stubGlobal('fetch', () => Promise.resolve(new Response(JSON.stringify({ code: 'Rate.Limited' }), { status: 429, headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '17' } })));
    expect(await postSync({})).toMatchObject({ ok: false, status: 429, retryAfterSeconds: 17 });
    vi.stubGlobal('fetch', () => Promise.resolve(new Response(JSON.stringify({ code: 'Device.Removed' }), { status: 401, headers: { 'Content-Type': 'application/problem+json' } })));
    expect(await postSync({})).toMatchObject({ ok: false, status: 401, code: 'Device.Removed' });
    expect(unauthorized).toHaveBeenCalledWith('Device.Removed');
  });

  it.each([
    ['empty object', {}, {}],
    ['null', null, {}],
    ['cases not a list', { cases: 'x', visible: { hash: 'h' }, position: 'p' }, {}],
    ['first page without visible', { cases: [], position: 'p' }, {}],
    ['last page without position', { cases: [], visible: { hash: 'h' } }, {}],
    ['last page with an empty position', { cases: [], visible: { hash: 'h' }, position: '' }, {}],
    ['fetch answer without cases', { gone: [] }, { ids: ['a'] }],
  ])('isSyncAnswer_%s_isRefused', (_name, json, request) => {
    expect(isSyncAnswer(request, json)).toBe(false);
  });

  it('isSyncAnswer_completeAnswers_areAccepted', () => {
    expect(isSyncAnswer({}, { cases: [], visible: { hash: 'h' }, position: 'p' })).toBe(true);
    expect(isSyncAnswer({ cursor: 'c' }, { cases: [], cursor: 'd' })).toBe(true);
    expect(isSyncAnswer({ ids: ['a'] }, { cases: [] })).toBe(true);
  });

  it('postSync_200WithAnEmptyObject_isAFailureNotAnEmptySync', async () => {
    configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({}) });
    vi.stubGlobal('fetch', () => Promise.resolve(new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } })));
    expect(await postSync({ limit: 25 })).toMatchObject({ ok: false, code: 'Sync.BadAnswer' });
    vi.stubGlobal('fetch', () => Promise.resolve(new Response('null', { status: 200, headers: { 'Content-Type': 'application/json' } })));
    expect(await postSync({ limit: 25 })).toMatchObject({ ok: false, code: 'Sync.BadAnswer' });
  });

  it('postSync_noAnswer_isStatusZero', async () => {
    configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({}) });
    vi.stubGlobal('fetch', () => Promise.reject(new TypeError('offline')));
    expect(await postSync({})).toMatchObject({ ok: false, status: 0 });
  });
});
