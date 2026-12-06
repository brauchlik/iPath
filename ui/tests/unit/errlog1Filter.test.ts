import { describe, expect, it } from 'vitest';
import type { ErrorLogDetail } from '../../src/api/errorLog';
import { copyText, emptyFilter, toQuery } from '../../src/dev/errorLogFilter';

describe('ERRLOG1 filter', () => {
  it('an empty filter sends only the paging', () => {
    expect(toQuery(emptyFilter(), 2, 25)).toEqual({ page: 2, pageSize: 25 });
  });

  it('level and trimmed text are sent, blanks are not', () => {
    expect(toQuery({ ...emptyFilter(), level: 'Fatal', text: '  timeout  ' }, 1, 25)).toEqual({ level: 'Fatal', text: 'timeout', page: 1, pageSize: 25 });
    expect(toQuery({ ...emptyFilter(), text: '   ' }, 1, 25)).toEqual({ page: 1, pageSize: 25 });
  });

  it('the period runs from the start of the first day to the start of the day after the last (to is exclusive)', () => {
    const query = toQuery({ ...emptyFilter(), fromDate: '2026-12-01', toDate: '2026-12-31' }, 1, 25);

    expect(query.from).toBe(new Date(2026, 11, 1).toISOString());
    expect(query.to).toBe(new Date(2027, 0, 1).toISOString());
  });

  it('a date that is not a day is left out', () => {
    expect(toQuery({ ...emptyFilter(), fromDate: 'soon', toDate: '' }, 1, 25)).toEqual({ page: 1, pageSize: 25 });
  });

  it('the copied text has the facts and ends with the stack trace', () => {
    const entry: ErrorLogDetail = {
      id: '1', occurredOn: '2026-12-06T10:00:00Z', level: 'Error', message: 'Unhandled exception for POST /api/cases', exceptionType: 'System.InvalidOperationException',
      requestMethod: 'POST', requestPath: '/api/cases', count: 3, stackTrace: '   at A.B()', traceId: 'abc', userId: null, appVersion: '0.1.0',
    };

    const lines = copyText(entry).split('\n');

    expect(lines[0]).toBe('Error 2026-12-06T10:00:00Z (x3)');
    expect(lines).toContain('POST /api/cases');
    expect(lines).toContain('trace abc');
    expect(lines.some((line) => line.startsWith('user '))).toBe(false);
    expect(lines.at(-1)).toBe('   at A.B()');
  });
});
