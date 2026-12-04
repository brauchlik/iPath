import { afterEach, describe, expect, it, vi } from 'vitest';
import { postComment } from '@ui/api/content';
import { configureTransport } from '@ui/api/transport';
import { sendWith } from '../../src/offline/outbox';
import type { OutboxItem } from '../../src/offline/types';

// VIEW1-APP: the body of the post call as the real client writes it, for a comment sent at once and for one that waited in the outbox.
afterEach(() => {
  configureTransport({});
  vi.unstubAllGlobals();
});

function capture() {
  configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({ Authorization: 'Bearer t' }) });
  const fetcher = vi.fn().mockResolvedValue(new Response('{}', { status: 201, headers: { 'Content-Type': 'application/json' } }));
  vi.stubGlobal('fetch', fetcher);
  return () => JSON.parse((fetcher.mock.calls.at(-1) as [string, RequestInit])[1].body as string) as Record<string, unknown>;
}

const view = { x: 0.1, y: 0.2, width: 0.3, height: 0.25, thumbnail: 'QUJD' };
const row = (extra: Partial<OutboxItem> = {}): OutboxItem => ({ id: 'g1', caseId: 'c1', text: 'hello', documentId: 'slide', commentType: null, createdOn: '2026-11-22T10:00:00Z', status: 'waiting', error: null, attempts: 0, ...extra });

describe('the post call with and without a view', () => {
  it('postComment_withAView_putsViewRegionInTheBody', async () => {
    const body = capture();
    await postComment('c1', 'hello', 'slide', null, null, null, 'g1', view);
    expect(body()).toMatchObject({ text: 'hello', documentId: 'slide', id: 'g1', viewRegion: view });
  });

  it('postComment_withoutAView_hasNoViewRegionKey', async () => {
    const body = capture();
    await postComment('c1', 'hello', 'slide', null, null, null, 'g1');
    expect(body()).not.toHaveProperty('viewRegion');
  });

  it('postComment_aViewWithoutAPicture_sendsTheRegionOnly', async () => {
    const body = capture();
    await postComment('c1', 'hello', 'slide', null, null, null, 'g1', { x: 0, y: 0, width: 1, height: 1 });
    expect(body().viewRegion).toEqual({ x: 0, y: 0, width: 1, height: 1 });
  });
});

describe('a comment from the outbox', () => {
  it('sendWith_aRowWithAView_postsTheRegionAndPictureAndTheAppsOwnId', async () => {
    const body = capture();
    await sendWith(postComment)(row({ viewRegion: view }));
    expect(body()).toMatchObject({ id: 'g1', documentId: 'slide', viewRegion: view });
  });

  it.each([['written before schema version 2 (no field)', undefined], ['without a view', null]])('sendWith_aRow_%s_postsAPlainComment', async (_name, viewRegion) => {
    const body = capture();
    await sendWith(postComment)(row({ viewRegion }));
    expect(body()).toEqual({ text: 'hello', documentId: 'slide', id: 'g1' });
  });
});
