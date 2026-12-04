import { afterEach, describe, expect, it, vi } from 'vitest';
import { configureTransport } from '@ui/api/transport';
import type { LiveEvent, StreamState } from '@ui/notifications/liveStream';
import { FetchEventStream } from '../../src/live/fetchStream';
import { backoff, createLiveConnection, nextDelay } from '../../src/live/liveConnection';
import { createSseParser, type SseEvent } from '../../src/live/sse';

afterEach(() => configureTransport({}));

describe('sse parser', () => {
  const parse = (chunks: string[]) => {
    const events: SseEvent[] = [];
    const parser = createSseParser((e) => events.push(e));
    for (const chunk of chunks) parser.push(chunk);
    return events;
  };

  it('push_NamedEventsAndHeartbeatComments', () => {
    expect(parse([': heartbeat\n\nevent: count\ndata: {"total":1}\n\nevent: case-posted\ndata: {"groupId":"g","caseId":"c"}\n\n'])).toEqual([
      { type: 'count', data: '{"total":1}' },
      { type: 'case-posted', data: '{"groupId":"g","caseId":"c"}' },
    ]);
  });

  it('push_EventsSplitAcrossChunksAndCrLf', () => {
    expect(parse(['event: replaced\r', '\ndata: {}\r\n', '\r\n'])).toEqual([{ type: 'replaced', data: '{}' }]);
    expect(parse(['event: cou', 'nt\nda', 'ta: 1\n', '\n'])).toEqual([{ type: 'count', data: '1' }]);
  });

  it('push_MultiLineDataIsJoined_AndAnEventWithoutDataIsNotDispatched', () => {
    expect(parse(['data: a\ndata: b\n\nevent: x\n\n'])).toEqual([{ type: 'message', data: 'a\nb' }]);
  });
});

describe('fetch stream', () => {
  const body = (chunks: string[]) =>
    new ReadableStream<Uint8Array>({
      start(controller) {
        for (const chunk of chunks) controller.enqueue(new TextEncoder().encode(chunk));
        controller.close();
      },
    });

  it('stream_SendsTheTokenInTheHeaderOnly_AndDispatchesTheEvents', async () => {
    configureTransport({ baseUrl: 'https://ipath.example.test', bearer: true, headers: () => ({ Authorization: 'Bearer ipd_x' }) });
    const seen: { url: string; headers: Headers; credentials: RequestCredentials | undefined }[] = [];
    const fetcher = ((url: string, init: RequestInit) => {
      seen.push({ url, headers: new Headers(init.headers), credentials: init.credentials });
      return Promise.resolve(new Response(body(['event: case-posted\ndata: {"groupId":"g","caseId":"c"}\n\n']), { status: 200 }));
    }) as unknown as typeof fetch;
    const events: string[] = [];

    const stream = new FetchEventStream('/api/notifications/stream', fetcher);
    stream.addEventListener('open', () => events.push('open'));
    stream.addEventListener('case-posted', (e) => events.push(`case-posted ${e.data}`));
    stream.addEventListener('error', () => events.push('error'));
    await vi.waitFor(() => expect(events).toContain('error'));

    expect(events).toEqual(['open', 'case-posted {"groupId":"g","caseId":"c"}', 'error']);
    expect(seen[0]?.url).toBe('https://ipath.example.test/api/notifications/stream');
    expect(seen[0]?.url).not.toContain('ipd_x');
    expect(seen[0]?.headers.get('Authorization')).toBe('Bearer ipd_x');
    expect(seen[0]?.credentials).toBe('omit');
  });

  it('stream_Status429WithRetryAfter_IsReportedAsFailure', async () => {
    const fetcher = (() => Promise.resolve(new Response('{}', { status: 429, headers: { 'Retry-After': '90' } }))) as unknown as typeof fetch;
    const stream = new FetchEventStream('/api/notifications/stream', fetcher);
    const errors: number[] = [];
    stream.addEventListener('error', () => errors.push(1));
    await vi.waitFor(() => expect(errors).toHaveLength(1));
    expect(stream.lastFailure).toEqual({ status: 429, retryAfterSeconds: 90 });
  });

  it('stream_Closed_StaysSilent', async () => {
    let release: () => void = () => {};
    const fetcher = (() => new Promise<Response>((resolve) => { release = () => resolve(new Response(body([]), { status: 200 })); })) as unknown as typeof fetch;
    const stream = new FetchEventStream('/api/notifications/stream', fetcher);
    const events: string[] = [];
    stream.addEventListener('open', () => events.push('open'));
    stream.addEventListener('error', () => events.push('error'));
    stream.close();
    release();
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(events).toEqual([]);
  });
});

describe('nextDelay', () => {
  const middle = () => 0.5;

  it('nextDelay_DoublesFromTwoSecondsToAMinute', () => {
    const delays = [0, 1, 2, 3, 4, 5, 6, 7].map((attempt) => nextDelay(attempt, null, middle));
    expect(delays[0]).toBeCloseTo(1500);
    expect(delays[1]).toBeCloseTo(3000);
    expect(delays.at(-1)).toBeLessThanOrEqual(backoff.maxMs);
    for (let i = 1; i < delays.length; i++) expect(delays[i] as number).toBeGreaterThanOrEqual(delays[i - 1] as number);
  });

  it('nextDelay_JitterKeepsItBetweenHalfAndFull', () => {
    expect(nextDelay(3, null, () => 0)).toBe(8000);
    expect(nextDelay(3, null, () => 1)).toBe(16000);
  });

  it('nextDelay_429WaitsAtLeastAMinuteOrRetryAfter_503AtLeastThirtySeconds', () => {
    expect(nextDelay(0, { status: 429, retryAfterSeconds: null }, () => 0)).toBeGreaterThanOrEqual(30_000);
    expect(nextDelay(0, { status: 429, retryAfterSeconds: 120 }, () => 0)).toBeGreaterThanOrEqual(120_000);
    expect(nextDelay(0, { status: 503, retryAfterSeconds: null }, () => 0)).toBeGreaterThanOrEqual(15_000);
    expect(nextDelay(0, { status: 503, retryAfterSeconds: null }, () => 1)).toBeGreaterThanOrEqual(30_000);
  });

  it('nextDelay_HugeRetryAfter_IsCappedAtFiveMinutes_NeverAnImmediateLoop', () => {
    for (const status of [429, 503]) {
      const delay = nextDelay(0, { status, retryAfterSeconds: 99_999_999 }, () => 0.5) as number;
      expect(delay).toBe(backoff.retryAfterCapMs);
      expect(delay).toBeLessThan(2 ** 31);
    }
  });

  it('nextDelay_401And403_NeverRetry', () => {
    expect(nextDelay(0, { status: 401, retryAfterSeconds: null }, middle)).toBeNull();
    expect(nextDelay(0, { status: 403, retryAfterSeconds: null }, middle)).toBeNull();
  });
});

// A fake stream the test drives by hand, and a manual clock.
class Fake {
  lastFailure: { status: number | null; retryAfterSeconds: number | null } | null = null;
  closed = false;
  private readonly listeners = new Map<string, ((event: MessageEvent<string>) => void)[]>();
  addEventListener(type: string, listener: (event: MessageEvent<string>) => void) {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }

  close() {
    this.closed = true;
  }

  fire(type: string, data = '') {
    for (const listener of this.listeners.get(type) ?? []) listener({ data } as MessageEvent<string>);
  }
}

function harness() {
  const streams: Fake[] = [];
  const timers: { id: number; at: number; run: () => void }[] = [];
  let clock = 0;
  let nextId = 1;
  const states: StreamState[] = [];
  const events: LiveEvent[] = [];
  let reconnects = 0;
  let polls = 0;
  let refused = 0;
  const live = createLiveConnection({
    connect: () => {
      const stream = new Fake();
      streams.push(stream);
      return stream as unknown as FetchEventStream;
    },
    handlers: { count: () => {}, notification: () => {}, live: (e) => events.push(e), reconnected: () => reconnects++, state: (s) => states.push(s) },
    poll: () => polls++,
    setTimer: (run, ms) => {
      const timer = { id: nextId++, at: clock + ms, run };
      timers.push(timer);
      return timer.id;
    },
    clearTimer: (id) => {
      const at = timers.findIndex((t) => t.id === id);
      if (at >= 0) timers.splice(at, 1);
    },
    random: () => 0.5,
    onRefused: () => refused++,
  });
  const advance = (ms: number) => {
    clock += ms;
    for (const timer of [...timers].sort((a, b) => a.at - b.at)) {
      if (timer.at <= clock && timers.includes(timer)) {
        timers.splice(timers.indexOf(timer), 1);
        timer.run();
      }
    }
  };
  return { live, streams, states, events, advance, timers, counts: () => ({ reconnects, polls, refused }) };
}

describe('live connection', () => {
  it('start_OpensOneStream_AndStartTwiceDoesNotOpenAnother', () => {
    const h = harness();
    h.live.start();
    h.live.start();
    expect(h.streams).toHaveLength(1);
  });

  it('open_FirstOpenIsNotAReconnect_ButOpenAfterABackgroundIs', () => {
    const h = harness();
    h.live.start();
    h.streams[0]?.fire('open');
    expect(h.counts().reconnects).toBe(0);
    h.live.stop();
    h.live.start();
    h.streams[1]?.fire('open');
    expect(h.counts().reconnects).toBe(1);
  });

  it('open_ThenAnEvent_ReachesTheSharedHandlers', () => {
    const h = harness();
    h.live.start();
    h.streams[0]?.fire('open');
    h.streams[0]?.fire('case-posted', '{"groupId":"g","caseId":"c"}');
    expect(h.states).toEqual(['open']);
    expect(h.events).toEqual([{ type: 'case-posted', groupId: 'g', caseId: 'c' }]);
  });

  it('stop_InTheBackground_ClosesTheStream_CancelsRetriesAndPolling_AndStartAgainOpensANewOne', () => {
    const h = harness();
    h.live.start();
    h.streams[0]?.fire('open');
    h.live.stop();
    expect(h.streams[0]?.closed).toBe(true);
    expect(h.timers).toHaveLength(0);
    h.advance(10 * 60_000);
    expect(h.streams).toHaveLength(1);
    h.live.start();
    expect(h.streams).toHaveLength(2);
  });

  it('drop_WaitsBeforeReconnecting_BacksOff_AndAnOpenResetsIt_AndTellsToRefetch', () => {
    const h = harness();
    h.live.start();
    h.streams[0]?.fire('error');
    expect(h.streams).toHaveLength(1);
    h.advance(1_400);
    expect(h.streams).toHaveLength(1);
    h.advance(200);
    expect(h.streams).toHaveLength(2);
    h.streams[1]?.fire('error');
    h.advance(2_900);
    expect(h.streams).toHaveLength(2);
    h.advance(200);
    expect(h.streams).toHaveLength(3);
    h.streams[2]?.fire('open');
    expect(h.counts().reconnects).toBe(1);
    h.streams[2]?.fire('error');
    h.advance(1_600);
    expect(h.streams).toHaveLength(4);
  });

  it('drop_WhileDown_PollsEveryMinute_AndStopsPollingWhenTheStreamIsBack', () => {
    const h = harness();
    h.live.start();
    h.streams[0]?.fire('error');
    h.advance(backoff.pollMs);
    expect(h.counts().polls).toBe(1);
    h.streams[1]?.fire('open');
    h.advance(backoff.pollMs * 3);
    expect(h.counts().polls).toBe(1);
  });

  it('replaced_IsNotFought_NoRetry_UntilTheAppComesBackToTheFront', () => {
    const h = harness();
    h.live.start();
    h.streams[0]?.fire('open');
    h.streams[0]?.fire('replaced');
    expect(h.states.at(-1)).toBe('replaced');
    h.advance(10 * 60_000);
    expect(h.streams).toHaveLength(1);
    h.live.stop();
    h.live.start();
    expect(h.streams).toHaveLength(2);
  });

  it('status429_WaitsAtLeastTheRateLimitPause_Not2Seconds', () => {
    const h = harness();
    h.live.start();
    h.streams[0]!.lastFailure = { status: 429, retryAfterSeconds: null };
    h.streams[0]?.fire('error');
    h.advance(20_000);
    expect(h.streams).toHaveLength(1);
    h.advance(backoff.rateLimitedMs);
    expect(h.streams).toHaveLength(2);
  });

  it('status503_WaitsAtLeastHalfTheUnavailablePause', () => {
    const h = harness();
    h.live.start();
    h.streams[0]!.lastFailure = { status: 503, retryAfterSeconds: null };
    h.streams[0]?.fire('error');
    h.advance(10_000);
    expect(h.streams).toHaveLength(1);
    h.advance(backoff.unavailableMs);
    expect(h.streams).toHaveLength(2);
  });

  it('status401_EndsTheStreamForGood_AndTellsTheConnection', () => {
    const h = harness();
    h.live.start();
    h.streams[0]!.lastFailure = { status: 401, retryAfterSeconds: null };
    h.streams[0]?.fire('error');
    h.advance(10 * 60_000);
    expect(h.streams).toHaveLength(1);
    expect(h.counts().refused).toBe(1);
  });
});
