import { describe, expect, it } from 'vitest';
import { badgeText, badgeTitle } from '../../src/content/badgeCount';

describe('REVIEW3 R18: count badges cap at 99+', () => {
  it('shows the number up to 99 and 99+ from 100', () => {
    expect(badgeText(1)).toBe('1');
    expect(badgeText(99)).toBe('99');
    expect(badgeText(100)).toBe('99+');
    expect(badgeText(57468)).toBe('99+');
  });

  it('keeps the exact number in the tooltip only for a capped badge', () => {
    expect(badgeTitle(99)).toBeUndefined();
    expect(badgeTitle(100)).toBe('100');
    expect(badgeTitle(57468)).toBe('57468');
  });
});
