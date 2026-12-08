import { describe, expect, it } from 'vitest';
import { filterKind, sourceKeys } from '../../src/notifications/subscriptionText';

describe('filterKind', () => {
  it.each([
    [{ useProfileFilter: true, filterCodes: [], effectiveFilterCodes: ['C34'] }, 'default'],
    [{ useProfileFilter: true, filterCodes: ['C18'], effectiveFilterCodes: [] }, 'none'],
    [{ useProfileFilter: false, filterCodes: ['C18', 'C50'], effectiveFilterCodes: ['C18', 'C50'] }, 'own'],
    [{ useProfileFilter: false, filterCodes: [], effectiveFilterCodes: [] }, 'none'],
    // NOTIF2: a case-type list counts like a body-site list.
    [{ useProfileFilter: true, filterCodes: [], effectiveFilterCodes: [], caseTypes: [], effectiveCaseTypes: ['biopsy'] }, 'default'],
    [{ useProfileFilter: false, filterCodes: [], effectiveFilterCodes: [], caseTypes: ['cytology'], effectiveCaseTypes: ['cytology'] }, 'own'],
    [{ useProfileFilter: false, filterCodes: [], effectiveFilterCodes: [], caseTypes: [], effectiveCaseTypes: ['biopsy'] }, 'none'],
  ])('filterKind_%j_is%s', (item, expected) => {
    expect(filterKind(item)).toBe(expected);
  });
});

describe('sourceKeys', () => {
  it('sourceKeys_Defaults_NewCaseAndMyComment', () => {
    expect(sourceKeys({ newCase: true, commentOnAnyCase: false, commentOnMyCase: true })).toEqual(['newCase', 'commentOnMyCase']);
  });

  it('sourceKeys_NoneOn_Empty', () => {
    expect(sourceKeys({ newCase: false, commentOnAnyCase: false, commentOnMyCase: false })).toEqual([]);
  });
});
