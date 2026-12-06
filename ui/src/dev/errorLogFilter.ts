import type { ErrorLevel, ErrorLogDetail, ErrorLogQuery } from '../api/errorLog';

// The filter row of Developer > Errors as the server's query. Empty fields are left out. The two dates are calendar days in the person's own time zone:
// the period runs from the start of the first day to the start of the day after the last one (the server's `to` is exclusive).
export interface ErrorLogFilter {
  level: ErrorLevel | '';
  text: string;
  fromDate: string;
  toDate: string;
}

export const emptyFilter = (): ErrorLogFilter => ({ level: '', text: '', fromDate: '', toDate: '' });

const dayStart = (day: string, addDays = 0): string | undefined => {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(day);
  if (!match) {
    return undefined;
  }

  return new Date(Number(match[1]), Number(match[2]) - 1, Number(match[3]) + addDays).toISOString();
};

export function toQuery(filter: ErrorLogFilter, page: number, pageSize: number): ErrorLogQuery {
  const query: ErrorLogQuery = { page, pageSize };
  if (filter.level) {
    query.level = filter.level;
  }

  const text = filter.text.trim();
  if (text) {
    query.text = text;
  }

  const from = dayStart(filter.fromDate);
  if (from) {
    query.from = from;
  }

  const to = dayStart(filter.toDate, 1);
  if (to) {
    query.to = to;
  }

  return query;
}

// What the copy button copies: everything about the entry in plain text, the stack trace last.
export function copyText(entry: ErrorLogDetail): string {
  const lines = [
    `${entry.level} ${entry.occurredOn}${entry.count > 1 ? ` (x${entry.count})` : ''}`,
    entry.message,
    entry.requestMethod || entry.requestPath ? `${entry.requestMethod ?? ''} ${entry.requestPath ?? ''}`.trim() : null,
    entry.traceId ? `trace ${entry.traceId}` : null,
    entry.userId ? `user ${entry.userId}` : null,
    entry.appVersion ? `version ${entry.appVersion}` : null,
    entry.exceptionType,
    entry.stackTrace,
  ];
  return lines.filter((line): line is string => !!line).join('\n');
}
