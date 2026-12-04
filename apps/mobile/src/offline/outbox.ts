import type { ApiResult } from '@ui/api/http';
import type { postComment } from '@ui/api/content';
import type { CaseComment, CommentType } from '@ui/api/types';
import { policy } from './policy';
import type { Store } from './store';
import type { OutboxItem } from './types';

export type SendComment = (item: OutboxItem) => Promise<ApiResult<CaseComment>>;

// How a waiting comment goes to the server: the app's own id (a retry returns the same comment) and, for a slide comment that saved its view, the area and the
// small picture it was written with (VIEW1-APP). A row without a view, as every row written before schema version 2, goes as a plain comment.
export const sendWith = (post: typeof postComment): SendComment => (item) =>
  post(item.caseId, item.text, item.documentId, item.commentType as CommentType | null, null, null, item.id, item.viewRegion ?? null);

const viewCodes = new Set(['Comment.ViewRegionInvalid', 'Comment.ViewRegionNeedsDocument', 'Comment.ViewRegionNotOnThisDocument', 'Comment.ViewThumbnailInvalid']);
const isViewRefusal = (code: string | null): boolean => code !== null && viewCodes.has(code);

export interface FlushResult {
  sent: number;
  failed: number;
  // The line is down or the server is busy: the rest waits for the next sync.
  stopped: boolean;
  touched: string[];
}

// A comment is written to the outbox (in the encrypted database) before anything is sent, and carries the id the app chose: sending it again after
// a bad line returns the same comment, never a second one (docs/api-for-ui.md 7n). Sending is in the order written.
//  - 201: gone from the outbox (the next sync brings the comment inside its case);
//  - no answer, 401, 408, 429, 5xx: stays "waiting", the rest of the outbox waits too (an answer was not seen, or the server asked to slow down);
//  - 400 about the view (Comment.ViewRegionInvalid, ...NeedsDocument, ...NotOnThisDocument, Comment.ViewThumbnailInvalid) on a row that carries a view: the server checks the
//    view before it writes anything, so the same comment id is sent ONCE more with no view at all (the simplest rule: a refused picture does not keep its area), after the
//    row's view was cleared so no later retry repeats it. The text is delivered as a plain comment, which is what the web tells the person to do; the answer to that second
//    send is judged by the rules above and below (a text problem is "failed", a bad line leaves it waiting without the view);
//  - any other 4xx (the case is gone, the account may not comment, the text is invalid): "failed" with the code, shown to the person, never retried.
export async function flushOutbox(store: Store, send: SendComment): Promise<FlushResult> {
  const result: FlushResult = { sent: 0, failed: 0, stopped: false, touched: [] };
  for (const item of await store.outbox()) {
    if (item.status !== 'waiting') continue;
    let answer = await send(item);
    if (!answer.ok && answer.status === 400 && item.viewRegion && isViewRefusal(answer.code)) {
      await store.clearOutboxView(item.id);
      answer = await send({ ...item, viewRegion: null });
    }

    if (answer.ok) {
      await store.removeOutbox(item.id);
      result.sent++;
      result.touched.push(item.caseId);
      continue;
    }

    const transient = answer.status === 0 || answer.status === 401 || answer.status === 408 || answer.status === 429 || answer.status >= 500;
    if (transient) {
      const errored = answer.status === 408 || answer.status >= 500;
      // One comment the server always answers with an error must not block the rest: after some answers it is failed and stays visible.
      if (errored && item.attempts + 1 >= policy.outboxAttempts) {
        await store.setOutboxState(item.id, 'failed', answer.code ?? `HTTP ${answer.status}`, true);
        result.failed++;
        continue;
      }

      await store.setOutboxState(item.id, 'waiting', null, errored);
      result.stopped = true;
      break;
    }

    await store.setOutboxState(item.id, 'failed', answer.code ?? `HTTP ${answer.status}`, true);
    result.failed++;
  }

  return result;
}
