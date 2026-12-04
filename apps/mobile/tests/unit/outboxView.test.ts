import { describe, expect, it } from 'vitest';
import type { ApiResult } from '@ui/api/http';
import type { CaseComment } from '@ui/api/types';
import { memoryDatabaseHost } from '../../src/platform/memoryDatabase';
import { flushOutbox } from '../../src/offline/outbox';
import { openStore } from '../../src/offline/store';
import type { OutboxItem } from '../../src/offline/types';
import { comment } from '../helpers/fixtures';
import { nodeSqlJs } from '../helpers/platform';

// VIEW1-APP review S1: a view the server refuses must not sink the comment. The server checks the view before anything is written, so the same comment id can be sent again
// without the view; the text is delivered once as plain text. Rule: for every view code (Invalid, NeedsDocument, NotOnThisDocument, ThumbnailInvalid) the second send has NO
// view at all (the simplest rule; a refused picture does not keep its area). The row's view is cleared first, so no later retry repeats it.
const view = { x: 0.1, y: 0.2, width: 0.3, height: 0.25, thumbnail: '/9j/QUJD' };
const now = '2026-11-22T10:00:00Z';
const refusal = (code: string, status = 400): ApiResult<CaseComment> => ({ ok: false, status, code, errors: {} });
const accepted = (): ApiResult<CaseComment> => ({ ok: true, status: 201, data: comment('g1', 'x', now) });

async function withRow(viewRegion: typeof view | null = view) {
  const store = await openStore(await memoryDatabaseHost(nodeSqlJs).open());
  await store.addOutbox({ id: 'g1', caseId: 'c1', text: 'the text of the person', documentId: 'slide', commentType: null, viewRegion, createdOn: now });
  return store;
}

describe('a view the server refuses', () => {
  it.each(['Comment.ViewRegionInvalid', 'Comment.ViewRegionNeedsDocument', 'Comment.ViewRegionNotOnThisDocument', 'Comment.ViewThumbnailInvalid'])('flush_%s_ResendsOnceWithTheSameIdAndNoView_TheTextIsDelivered', async (code) => {
    const store = await withRow();
    const sent: OutboxItem[] = [];

    const result = await flushOutbox(store, (item) => {
      sent.push(item);
      return Promise.resolve(sent.length === 1 ? refusal(code) : accepted());
    });

    expect(sent.map((i) => [i.id, i.text, i.viewRegion ?? null])).toEqual([['g1', 'the text of the person', view], ['g1', 'the text of the person', null]]);
    expect(result).toMatchObject({ sent: 1, failed: 0, stopped: false, touched: ['c1'] });
    expect(await store.outbox()).toEqual([]);
  });

  it('flush_TheResendIsRefusedForTheText_TheItemFailsWithThatCode_NoThirdSend', async () => {
    const store = await withRow();
    let calls = 0;

    const result = await flushOutbox(store, () => {
      calls++;
      return Promise.resolve(refusal(calls === 1 ? 'Comment.ViewRegionInvalid' : 'Comment.TextRequired'));
    });

    expect(calls).toBe(2);
    expect(result).toMatchObject({ sent: 0, failed: 1 });
    expect(await store.outbox()).toMatchObject([{ id: 'g1', status: 'failed', error: 'Comment.TextRequired', text: 'the text of the person', viewRegion: null }]);
    // Nothing more happens on the next flush: a failed row is not sent again.
    await flushOutbox(store, () => {
      calls++;
      return Promise.resolve(accepted());
    });
    expect(calls).toBe(2);
  });

  it('flush_TheResendHitsABadLine_TheRowWaitsWithoutItsView_AndTheNextFlushSendsPlain', async () => {
    const store = await withRow();
    const seen: (unknown)[] = [];
    let step = 0;

    await flushOutbox(store, (item) => {
      seen.push(item.viewRegion ?? null);
      step++;
      return Promise.resolve(step === 1 ? refusal('Comment.ViewThumbnailInvalid') : { ok: false, status: 0, code: null, errors: {} });
    });
    expect(await store.outbox()).toMatchObject([{ id: 'g1', status: 'waiting', viewRegion: null }]);

    await flushOutbox(store, (item) => {
      seen.push(item.viewRegion ?? null);
      return Promise.resolve(accepted());
    });

    expect(seen).toEqual([view, null, null]);
    expect(await store.outbox()).toEqual([]);
  });

  it('flush_AViewCodeOnARowWithoutAView_IsAnOrdinaryRefusal_NoResend', async () => {
    const store = await withRow(null);
    let calls = 0;

    const result = await flushOutbox(store, () => {
      calls++;
      return Promise.resolve(refusal('Comment.ViewRegionInvalid'));
    });

    expect(calls).toBe(1);
    expect(result.failed).toBe(1);
  });

  it('flush_OtherRefusalsOfARowWithAView_StayFailedForGood_NoResend', async () => {
    const store = await withRow();
    let calls = 0;

    const result = await flushOutbox(store, () => {
      calls++;
      return Promise.resolve(refusal('Comment.TextLength'));
    });

    expect(calls).toBe(1);
    expect(result.failed).toBe(1);
    expect(await store.outbox()).toMatchObject([{ status: 'failed', error: 'Comment.TextLength' }]);
  });
});
