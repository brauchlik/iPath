import type { GridRequest, Paged } from './admin';
import { request } from './http';
import type { FeedbackContext } from '../feedback/context';

export interface FeedbackRow {
  id: string;
  createdOn: string;
  from: string | null;
  text: string;
  exportedOn: string | null;
}

// FB1 (api-for-ui.md §7f). The search text goes in the body, never in the address.
export const sendFeedback = (text: string, context: FeedbackContext) => request<void>('POST', '/api/feedback', { text, context });

export const searchFeedback = (r: GridRequest) =>
  request<Paged<FeedbackRow>>('POST', '/api/admin/feedback/search', { text: r.search || null, page: r.page, pageSize: r.pageSize });

export const getNewFeedbackCount = () => request<{ count: number }>('GET', '/api/admin/feedback/new-count');

export const deleteFeedback = (ids: string[]) => request<void>('POST', '/api/admin/feedback/delete', { ids });

export type ExportResult = { ok: true; blob: Blob; fileName: string } | { ok: false; status: number };

// ids null: everything not yet exported. A zip, so not through request() (which reads JSON).
export async function exportFeedback(ids: string[] | null): Promise<ExportResult> {
  let response: Response;
  try {
    response = await fetch('/api/admin/feedback/export', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ ids }),
    });
  } catch {
    return { ok: false, status: 0 };
  }

  if (!response.ok) return { ok: false, status: response.status };
  const name = /filename="?([^";]+)"?/.exec(response.headers.get('Content-Disposition') ?? '')?.[1];
  return { ok: true, blob: await response.blob(), fileName: name ?? 'feedback.zip' };
}
