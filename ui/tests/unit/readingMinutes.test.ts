import { describe, expect, it } from 'vitest';
import { readingMinutes } from '../../src/account/readingMinutes';

describe('readingMinutes', () => {
  it.each([
    ['', 1],
    ['one two three', 1],
    [Array(400).fill('word').join(' '), 2],
    [Array(1000).fill('word').join('\n'), 5],
  ])('readingMinutes_%#_RoundsToAtLeastOneMinute', (text, minutes) => {
    expect(readingMinutes(text)).toBe(minutes);
  });
});
