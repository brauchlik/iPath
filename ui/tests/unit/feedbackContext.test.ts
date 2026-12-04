import { afterEach, describe, expect, it, vi } from 'vitest';
import { request } from '../../src/api/http';
import { buildFeedbackContext, cleanMessage, cleanPath, describeBrowser, pageOf, type ContextSource } from '../../src/feedback/context';
import { clearRecent, recentErrors, recentFailedCalls, recordClientError, recordFailedCall } from '../../src/feedback/recent';

const caseId = '8f3a6c1e-1b2d-4c3e-9a4b-5d6e7f8a9b0c';
const imageId = '41c2d3e4-f5a6-4b7c-8d9e-0a1b2c3d4e5f';
const title = 'Breast core biopsy, 54 F: lobular vs. ductal?';
const secrets = [title, 'lobular', 'melanoma', 'B26-04711', 'slide-12.svs', 'Dr. Meier', 'carcinoma in situ'];

// What a case page can hold around it: a title in the document, search text in the address, an image name, comment text in an error.
const source = (over: Partial<ContextSource> = {}): ContextSource => ({
  routePattern: '/cases/:caseId/images/:imageId',
  routeParams: { caseId, imageId },
  version: '1.4.0',
  commit: '2ed1698',
  userAgent: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36',
  width: 1440,
  height: 900.4,
  now: new Date('2026-11-06T17:42:00Z'),
  userId: '0193f0f2-0000-7000-8000-000000000001',
  failedCalls: [],
  errors: [],
  ...over,
});

afterEach(() => {
  clearRecent();
  vi.unstubAllGlobals();
});

describe('feedback context', () => {
  it('buildFeedbackContext_CasePage_HoldsIdsAndStateOnly', () => {
    const context = buildFeedbackContext(source());

    expect(context).toEqual({
      page: { route: '/cases/:caseId/images/:imageId', path: `/cases/${caseId}/images/${imageId}` },
      version: '1.4.0',
      commit: '2ed1698',
      browser: 'Chrome 131 · Windows',
      window: { width: 1440, height: 900 },
      time: '2026-11-06T17:42:00.000Z',
      userId: '0193f0f2-0000-7000-8000-000000000001',
      failedCalls: [],
      errors: [],
    });
  });

  it('buildFeedbackContext_ExtraPropertiesOnTheSource_NeverReachTheContext', () => {
    const polluted = { ...source(), caseTitle: title, caseText: 'carcinoma in situ', imageName: 'slide-12.svs', search: 'melanoma', comment: 'Dr. Meier says' };

    const json = JSON.stringify(buildFeedbackContext(polluted));

    for (const secret of secrets) expect(json).not.toContain(secret);
    expect(Object.keys(JSON.parse(json))).toEqual(['page', 'version', 'commit', 'browser', 'window', 'time', 'userId', 'failedCalls', 'errors']);
  });

  it('pageOf_ParametersThatAreNoIds_BecomeX', () => {
    expect(pageOf('/groups/:groupId', { groupId: 'Consultations B26-04711' })).toEqual({ route: '/groups/:groupId', path: '/groups/:x' });
    expect(pageOf('/admin/users/:id/:tab?', { id: caseId, tab: 'roles' })).toEqual({ route: '/admin/users/:id/:tab', path: `/admin/users/${caseId}/:x` });
    expect(pageOf('/:pathMatch(.*)*', { pathMatch: ['no', 'such', 'page'] })).toEqual({ route: '/:pathMatch', path: '/:x' });
  });

  it.each([
    ['/api/cases/' + caseId + '/comments?search=lobular+carcinoma', `/api/cases/${caseId}/comments`],
    ['/api/groups/Consultations B26-04711/cases', '/api/groups/:x/cases'],
    ['/api/files/slide-12.svs', '/api/files/slide-12.svs'.replace('slide-12.svs', ':x')],
    ['/api/cases/' + caseId + '#melanoma', `/api/cases/${caseId}`],
    ['/api/Cases/' + caseId, `/api/:x/${caseId}`],
  ])('cleanPath_%s_KeepsIdsAndWordsOnly', (path, expected) => {
    expect(cleanPath(path)).toBe(expected);
  });

  it('buildFeedbackContext_FailedCallsAndErrors_NoQueryNoBodyOnlyTheLastTen', () => {
    for (let i = 0; i < 14; i += 1) recordFailedCall('GET', `/api/cases/${caseId}/comments?q=melanoma${i}`, 500);
    recordFailedCall('POST', '/api/groups/Consultations/cases', 404);
    recordClientError(`TypeError: Cannot read ${'x'.repeat(300)}`);
    recordClientError('Failed to load https://example.test/api/cases?search=lobular vs ductal');

    const context = buildFeedbackContext(source({ failedCalls: recentFailedCalls(), errors: recentErrors() }));
    const json = JSON.stringify(context);

    expect(context.failedCalls).toHaveLength(10);
    expect(context.failedCalls.at(-1)).toMatchObject({ method: 'POST', path: '/api/groups/:x/cases', status: 404 });
    expect(context.errors[0]!.message.length).toBeLessThanOrEqual(200);
    expect(Object.keys(context.failedCalls[0]!)).toEqual(['method', 'path', 'status', 'time']);
    expect(Object.keys(context.errors[0]!)).toEqual(['message', 'time']);
    for (const secret of ['melanoma', 'lobular', 'ductal', 'Consultations']) expect(json).not.toContain(secret);
  });

  it('request_FailedCall_IsRecordedWithoutBodyOrQuery', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify({ detail: 'carcinoma in situ' }), { status: 404, headers: { 'Content-Type': 'application/json' } })));

    await request('GET', `/api/cases/${caseId}/comments?search=melanoma`);

    expect(recentFailedCalls()).toMatchObject([{ method: 'GET', path: `/api/cases/${caseId}/comments`, status: 404 }]);
    expect(JSON.stringify(recentFailedCalls())).not.toMatch(/melanoma|carcinoma/);
  });

  it('request_NetworkDown_IsRecordedAsStatusZero_AndASuccessIsNot', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));
    await request('GET', '/api/cases/counts');
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } })));
    await request('GET', '/api/groups');

    expect(recentFailedCalls()).toMatchObject([{ method: 'GET', path: '/api/cases/counts', status: 0 }]);
  });

  it.each([
    [`Unexpected token 'M', "Melanoma l"... is not valid JSON`, 'Unexpected token "…", "…"... is not valid JSON'],
    ["'Melanoma lobular' is not a valid selector", '"…" is not a valid selector'],
    [`Unexpected token 'M', "Melanoma l`, 'Unexpected token "…",'],
    ["Cannot read properties of undefined (reading 'title')", 'Cannot read properties of undefined (reading "…")'],
  ])('cleanMessage_QuotedInput_%s_NeverReachesTheContext', (message, expected) => {
    expect(cleanMessage(message)).toBe(expected);
  });

  it('cleanMessage_QueryStringsAndLongTextGo', () => {
    expect(cleanMessage('API paths start with /api/: cases?q=melanoma now')).toBe('API paths start with /api/: cases');
    expect(cleanMessage('a'.repeat(500))).toHaveLength(200);
  });

  it.each([
    ['Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.1 Safari/605.1.15', 'Safari 17 · macOS'],
    ['Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:132.0) Gecko/20100101 Firefox/132.0', 'Firefox 132 · Windows'],
    ['Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0', 'Edge 131 · Windows'],
    ['curl/8', 'Browser'],
  ])('describeBrowser_%s_IsShort', (agent, expected) => {
    expect(describeBrowser(agent)).toBe(expected);
  });
});
