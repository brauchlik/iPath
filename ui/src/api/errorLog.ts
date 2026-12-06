import { request } from './http';

// ERRLOG1: Developer > Errors (api-for-ui.md). Developer role only; the server answers 403 to anyone else.
export type ErrorLevel = 'Error' | 'Fatal';

export interface ErrorLogRow {
  id: string;
  occurredOn: string;
  level: ErrorLevel;
  message: string;
  exceptionType: string | null;
  requestMethod: string | null;
  // The route template of the matched endpoint (/api/cases/{id}), the fixed text "(unmatched)", or null outside a request. Never a raw path.
  requestPath: string | null;
  // The same error again within a minute raises this instead of adding a row.
  count: number;
}

export interface ErrorLogDetail extends ErrorLogRow {
  stackTrace: string | null;
  traceId: string | null;
  userId: string | null;
  appVersion: string | null;
}

export interface ErrorLogPage {
  items: ErrorLogRow[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface ErrorLogQuery {
  level?: ErrorLevel;
  text?: string;
  // The period: from included, to excluded (ISO times).
  from?: string;
  to?: string;
  page: number;
  pageSize: number;
}

export const searchErrorLog = (query: ErrorLogQuery) => request<ErrorLogPage>('POST', '/api/errors/search', query);

export const getErrorLogEntry = (id: string) => request<ErrorLogDetail>('GET', `/api/errors/${encodeURIComponent(id)}`);
