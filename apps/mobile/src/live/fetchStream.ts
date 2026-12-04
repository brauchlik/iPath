import { apiUrl, transport } from '@ui/api/transport';
import type { EventSourceLike } from '@ui/notifications/liveStream';
import { createSseParser } from './sse';

export interface StreamFailure {
  status: number | null;
  retryAfterSeconds: number | null;
}

type Listener = (event: MessageEvent<string>) => void;

async function problemCode(response: Response): Promise<string | null> {
  try {
    const body = (await response.json()) as { code?: unknown };
    return typeof body.code === 'string' ? body.code : null;
  } catch {
    return null;
  }
}

// One connection of the live stream, read with fetch and the device token in the header (never in the address). It has the shape of an
// EventSource ("open", "error", and the named events) so the web UI's event handling is reused; unlike an EventSource it never reconnects
// by itself: the app's LiveConnection decides when, so a flaky link cannot make it fight the server.
export class FetchEventStream implements EventSourceLike {
  lastFailure: StreamFailure | null = null;
  private readonly listeners = new Map<string, Listener[]>();
  private readonly abort = new AbortController();
  private closed = false;

  constructor(path: string, private readonly fetcher: typeof fetch = (input, init) => fetch(input, init)) {
    void this.run(path);
  }

  addEventListener(type: string, listener: Listener): void {
    this.listeners.set(type, [...(this.listeners.get(type) ?? []), listener]);
  }

  close(): void {
    this.closed = true;
    this.abort.abort();
  }

  private emit(type: string, data = ''): void {
    if (this.closed) return;
    for (const listener of this.listeners.get(type) ?? []) listener({ data } as MessageEvent<string>);
  }

  private fail(failure: StreamFailure | null): void {
    this.lastFailure = failure;
    this.emit('error');
  }

  private async run(path: string): Promise<void> {
    if (!path.startsWith('/api/')) {
      this.fail(null);
      return;
    }

    let response: Response;
    try {
      response = await this.fetcher(apiUrl(path), {
        headers: { ...transport().headers(), Accept: 'text/event-stream' },
        credentials: 'omit',
        redirect: 'error',
        cache: 'no-store',
        signal: this.abort.signal,
      });
    } catch {
      this.fail(null);
      return;
    }

    if (!response.ok || !response.body) {
      if (response.status === 401) transport().onUnauthorized?.(await problemCode(response));
      const retry = Number(response.headers.get('Retry-After'));
      this.fail({ status: response.status, retryAfterSeconds: Number.isFinite(retry) && retry > 0 ? retry : null });
      return;
    }

    this.emit('open');
    const parser = createSseParser((event) => this.emit(event.type, event.data));
    const decoder = new TextDecoder();
    const reader = response.body.getReader();
    try {
      for (;;) {
        const { done, value } = await reader.read();
        if (done) break;
        parser.push(decoder.decode(value, { stream: true }));
      }
    } catch {
      // A dropped link, or our own close(): reported below unless we closed it.
    }

    this.fail(null);
  }
}
