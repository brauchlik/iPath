import type { Locale } from './locale';

// Day, short month name, year in every language. English follows mockup 05 ("12 Sep 2026"): en-GB's month is cut to
// three letters, because Intl writes "Sept". de and fr keep Intl's own abbreviation ("12. Sept. 2026", "12 sept. 2026"):
// cutting those to three letters would make French "juin" and "juil." both "jui".
export function formatDate(isoDate: string, locale: Locale): string {
  const format = new Intl.DateTimeFormat(locale === 'en' ? 'en-GB' : locale, {
    day: 'numeric',
    month: 'short',
    year: 'numeric',
    timeZone: 'UTC',
  });
  return format
    .formatToParts(new Date(isoDate))
    .map((part) => (locale === 'en' && part.type === 'month' ? part.value.slice(0, 3) : part.value))
    .join('');
}

// Date and time, for comments: the time in the reader's own zone unless one is given (tests).
export function formatDateTime(isoDate: string, locale: Locale, timeZone?: string): string {
  const time = new Intl.DateTimeFormat(locale === 'en' ? 'en-GB' : locale, { hour: '2-digit', minute: '2-digit', timeZone })
    .format(new Date(isoDate));
  const zonedDay = timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone;
  const day = new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit', timeZone: zonedDay })
    .format(new Date(isoDate));
  return `${formatDate(`${day}T00:00:00Z`, locale)}, ${time}`;
}

// The time of day only (D1: "you may edit until 14:35"), in the reader's own zone unless one is given (tests).
export function formatTime(isoDate: string, locale: Locale, timeZone?: string): string {
  return new Intl.DateTimeFormat(locale === 'en' ? 'en-GB' : locale, { hour: '2-digit', minute: '2-digit', timeZone })
    .format(new Date(isoDate));
}

// Month and year ("Mar 2024"), for "member since".
export function formatMonthYear(isoDate: string, locale: Locale): string {
  return new Intl.DateTimeFormat(locale === 'en' ? 'en-GB' : locale, { month: 'short', year: 'numeric', timeZone: 'UTC' }).format(new Date(isoDate));
}

// The language's short date, numeric: 1.11.2026 (de), 01/11/2026 (en, fr). The case list's date column.
export function formatShortDate(isoDate: string, locale: Locale): string {
  return new Intl.DateTimeFormat(locale === 'en' ? 'en-GB' : locale, { day: 'numeric', month: 'numeric', year: 'numeric', timeZone: 'UTC' })
    .format(new Date(isoDate));
}

// REVIEW2: the table version of date and time: the language's short numeric date (17.11.2027 in de), then the time ("17.11.2027, 14:35"), in the reader's own
// zone unless one is given (tests). Tables show every date this way, so a column is the same width in every row and never wraps (see `.nowrap-date`).
export function formatShortDateTime(isoDate: string, locale: Locale, timeZone?: string): string {
  const intl = locale === 'en' ? 'en-GB' : locale;
  const date = new Intl.DateTimeFormat(intl, { day: 'numeric', month: 'numeric', year: 'numeric', timeZone }).format(new Date(isoDate));
  return `${date}, ${formatTime(isoDate, locale, timeZone)}`;
}
