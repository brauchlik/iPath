import { describe, expect, it } from 'vitest';
import { formatDate, formatDateTime, formatShortDate, formatShortDateTime } from '../../src/i18n/formatDate';

describe('formatDate', () => {
  it.each([
    ['2026-09-12', 'en', '12 Sep 2026'],
    ['2026-06-12', 'en', '12 Jun 2026'],
    ['2026-07-03', 'en', '3 Jul 2026'],
    ['2026-10-28', 'en', '28 Oct 2026'],
    ['2026-09-12', 'de', '12. Sept. 2026'],
    ['2026-09-12', 'fr', '12 sept. 2026'],
    ['2026-07-03', 'fr', '3 juil. 2026'],
  ] as const)('formatDate_%s_%s_Returns %s', (date, locale, expected) => {
    expect(formatDate(date, locale)).toBe(expected);
  });
});

describe('formatDateTime', () => {
  it.each([
    ['2026-10-31T14:05:00Z', 'en', 'UTC', '31 Oct 2026, 14:05'],
    ['2026-10-31T23:30:00Z', 'de', 'Europe/Zurich', '1. Nov. 2026, 00:30'],
    ['2026-10-31T08:00:00+02:00', 'fr', 'UTC', '31 oct. 2026, 06:00'],
  ] as const)('formatDateTime_%s_%s_%s_Returns %s', (date, locale, zone, expected) => {
    expect(formatDateTime(date, locale, zone)).toBe(expected);
  });
});

describe('formatShortDateTime', () => {
  it.each([
    ['2027-11-17T14:35:00Z', 'de', 'UTC', '17.11.2027, 14:35'],
    ['2027-11-17T14:35:00Z', 'en', 'UTC', '17/11/2027, 14:35'],
    ['2026-10-31T23:30:00Z', 'de', 'Europe/Zurich', '1.11.2026, 00:30'],
  ] as const)('formatShortDateTime_%s_%s_%s_Returns %s', (date, locale, zone, expected) => {
    expect(formatShortDateTime(date, locale, zone)).toBe(expected);
  });

  it('formatShortDate_de_IsTheLocalNumericDate', () => {
    expect(formatShortDate('2027-11-17', 'de')).toBe('17.11.2027');
  });
});
