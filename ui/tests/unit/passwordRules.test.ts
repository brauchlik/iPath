import { describe, expect, it } from 'vitest';
import { brokenRules, parseRules, ruleLabelKey } from '../../src/account/passwordRules';
import type { PasswordRule } from '../../src/api/types';

// Today's defaults, as GET /api/account/password-rules sends them.
const defaults: PasswordRule[] = [{ rule: 'length', min: 10 }, { rule: 'upper' }, { rule: 'lower' }, { rule: 'digit' }, { rule: 'symbol' }];

describe('brokenRules', () => {
  it.each([
    ['', ['length', 'upper', 'lower', 'digit', 'symbol']],
    ['Pathology1', ['symbol']],
    ['pathology-1x', ['upper']],
    ['PATHOLOGY-1X', ['lower']],
    ['Pathology-xy', ['digit']],
    ['Patho-1x', ['length']],
    ['Pathology-1', []],
    ['Ünïcödé-Ab1', []],
    ['Abcdefghi 1', []],
  ])('brokenRules_DefaultRules_%j_Returns%j', (password, expected) => {
    expect(brokenRules(defaults, password)).toEqual(expected);
  });

  // Identity counts only ASCII letters as upper or lower case, and anything else as a symbol.
  it('brokenRules_NonAsciiLettersOnly_NeedAsciiCase', () => {
    expect(brokenRules(defaults, 'ÄÖÜäöü-1234')).toEqual(['upper', 'lower']);
  });

  it('brokenRules_WeakDevelopmentRules_OnlyWhatTheServerSent', () => {
    expect(brokenRules([{ rule: 'length', min: 4 }], 'abc')).toEqual(['length']);
    expect(brokenRules([{ rule: 'length', min: 4 }], 'simple1')).toEqual([]);
  });

  it('brokenRules_UniqueChars_CountsDistinctCharacters', () => {
    expect(brokenRules([{ rule: 'uniqueChars', min: 4 }], 'aaabbb')).toEqual(['uniqueChars']);
    expect(brokenRules([{ rule: 'uniqueChars', min: 4 }], 'abcd')).toEqual([]);
  });

  it('brokenRules_UnknownRule_NeverBlocks', () => {
    expect(brokenRules([{ rule: 'somethingNew' }], '')).toEqual([]);
    expect(ruleLabelKey({ rule: 'somethingNew' })).toBe('account.password.rule.other');
  });
});

describe('parseRules', () => {
  it('parseRules_WellFormed_KeepsRulesAndMinimums', () => {
    expect(parseRules([{ rule: 'length', min: 12 }, { rule: 'upper', min: null }])).toEqual([
      { rule: 'length', min: 12 },
      { rule: 'upper', min: null },
    ]);
  });

  it.each([[null], ['length'], [[{ min: 3 }]], [[{ rule: 3 }]], [[null]]])('parseRules_%j_Null', (value) => {
    expect(parseRules(value)).toBeNull();
  });
});
