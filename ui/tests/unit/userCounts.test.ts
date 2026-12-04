import { afterEach, expect, it, vi } from 'vitest';
import { getUserCounts } from '../../src/api/admin';

afterEach(() => vi.unstubAllGlobals());

it.each([
  [{ search: 'meier', extra: 'c1' }, { text: 'meier', communityId: 'c1' }],
  [{ search: '', extra: '' }, { text: null, communityId: null }],
])('getUserCounts_SearchAndCommunity_SendsThemAsTheListDoes', async (request, body) => {
  const fetchMock = vi.fn().mockResolvedValue(new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } }));
  vi.stubGlobal('fetch', fetchMock);

  await getUserCounts(request);

  const [url, init] = fetchMock.mock.calls[0]!;
  expect(url).toBe('/api/admin/users/counts');
  expect(init.method).toBe('POST');
  expect(JSON.parse(init.body)).toEqual(body);
});
