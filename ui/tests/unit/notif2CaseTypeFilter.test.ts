import { describe, expect, it } from 'vitest';
import { caseTypeChoices, isTicked, mailLanguageShown, toggleCaseType } from '../../src/notifications/caseTypeFilter';

// NOTIF2: the case-type choices of the notification settings.
describe('caseTypeChoices', () => {
  it('caseTypeChoices_Nothing_TheFourBuiltInTypesWithTheirNames', () => {
    expect(caseTypeChoices([])).toEqual([
      { code: 'biopsy', key: 'shell.caseType.biopsy' },
      { code: 'cytology', key: 'shell.caseType.cytology' },
      { code: 'resection', key: 'shell.caseType.resection' },
      { code: 'secondOpinion', key: 'shell.caseType.secondOpinion' },
    ]);
  });

  it('caseTypeChoices_GroupListAndTickedOther_AddedOnceAndShownAsTyped', () => {
    const choices = caseTypeChoices(['Skin biopsy', 'BIOPSY'], ['Skin biopsy', 'Imaging', 'biopsy']);

    expect(choices.map((c) => c.code)).toEqual(['biopsy', 'cytology', 'resection', 'secondOpinion', 'Skin biopsy', 'Imaging']);
    expect(choices.filter((c) => c.key === null).map((c) => c.code)).toEqual(['Skin biopsy', 'Imaging']);
  });
});

describe('toggleCaseType', () => {
  it('toggleCaseType_TickAndUntick_WithoutRegardToCase', () => {
    expect(toggleCaseType([], 'biopsy')).toEqual(['biopsy']);
    expect(toggleCaseType(['biopsy', 'cytology'], 'BIOPSY')).toEqual(['cytology']);
    expect(isTicked(['Biopsy'], 'biopsy')).toBe(true);
    expect(isTicked([], 'biopsy')).toBe(false);
  });
});

describe('mailLanguageShown', () => {
  it('mailLanguageShown_SavedWins_ElseThePageLanguage', () => {
    expect(mailLanguageShown('fr', 'de')).toBe('fr');
    expect(mailLanguageShown(null, 'de')).toBe('de');
  });
});
