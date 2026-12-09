import { describe, expect, it } from 'vitest';
import { groupNewSymbols } from '../../src/content/groupNewSymbols';

// UIMOB3 (R43): which of the two symbols a row of My groups shows.
describe('groupNewSymbols', () => {
  it.each([
    [{ newCasesCount: 0, newCommentsCount: 0 }, false, false],
    [{ newCasesCount: 3, newCommentsCount: 0 }, true, false],
    [{ newCasesCount: 0, newCommentsCount: 2 }, false, true],
    [{ newCasesCount: 1, newCommentsCount: 1 }, true, true],
  ])('shows the symbols for %j', (counts, cases, comments) => {
    expect(groupNewSymbols(counts)).toEqual({ cases, comments });
  });

  it('shows nothing for a list without the counts (an older offline copy)', () => {
    expect(groupNewSymbols({})).toEqual({ cases: false, comments: false });
  });
});
