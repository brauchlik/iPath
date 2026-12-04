import { describe, expect, it } from 'vitest';
import type { CaseComment } from '../../src/api/types';
import { hiddenHintKey } from '../../src/content/opinions';

const comment = (canLock: boolean) => ({ canLock }) as CaseComment;

describe('hiddenHintKey', () => {
  it.each([
    [[], 0, null],
    [[comment(false)], 0, null],
    [[], 2, 'shell.case.opinionsHiddenUntilGiven'],
    [[comment(false)], 1, 'shell.case.opinionsHiddenUntilGiven'],
    [[comment(true)], 3, 'shell.case.opinionsHiddenUntilLocked'],
  ])('hiddenHintKey_%j_%i_%s', (comments, count, expected) => {
    expect(hiddenHintKey(comments as CaseComment[], count)).toBe(expected);
  });
});
