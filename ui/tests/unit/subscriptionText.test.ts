import { describe, expect, it } from 'vitest';
import { anySourceOn, contentUsesProfile, filterKind, mailOn, mailUsesProfile, sourceKeys } from '../../src/notifications/subscriptionText';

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

// NOTIF3: the e-mail channel has its own switch; a group keeps following the profile default until the person changes the switch.
describe('mailUsesProfile', () => {
  const following = (profileOn: boolean) => ({ mailUsesProfile: true, sources: { newCaseMail: profileOn } });
  const own = (value: boolean) => ({ mailUsesProfile: false, sources: { newCaseMail: value } });

  it.each([
    [following(true), true, true],
    [following(false), false, true],
    [following(false), true, false],
    [following(true), false, false],
    [own(true), true, false],
    [own(false), false, false],
  ])('mailUsesProfile_%j_switch%s_is%s', (item, switchValue, expected) => {
    expect(mailUsesProfile(item, switchValue)).toBe(expected);
  });

  it('mailUsesProfile_OnlyTheBellChanged_StillFollowsTheProfile', () => {
    // The dialog opened with the profile default on (mail shown on); the person only turned the bell off: the switch is still on, still following.
    expect(mailUsesProfile(following(true), following(true).sources.newCaseMail)).toBe(true);
  });

  it('mailOn_ReadsTheEffectiveValue', () => {
    expect(mailOn(following(true))).toBe(true);
    expect(mailOn(own(false))).toBe(false);
  });
});

// NOTIF4: the case description in the mail follows the same rule as the e-mail channel: the group follows the profile default until the person changes the switch.
describe('contentUsesProfile', () => {
  const following = (profileOn: boolean) => ({ contentUsesProfile: true, sources: { newCaseContent: profileOn } });
  const own = (value: boolean) => ({ contentUsesProfile: false, sources: { newCaseContent: value } });

  it.each([
    [following(true), true, true],
    [following(false), false, true],
    [following(true), false, false],
    [following(false), true, false],
    [own(true), true, false],
    [own(false), false, false],
  ])('contentUsesProfile_%j_switch%s_is%s', (item, switchValue, expected) => {
    expect(contentUsesProfile(item, switchValue)).toBe(expected);
  });
});

// GRPBELL1: the group page's bell is on when any source is on in any channel.
describe('anySourceOn', () => {
  const off = { newCase: false, commentOnAnyCase: false, commentOnMyCase: false, newCaseMail: false, newCaseContent: true, commentOnAnyCaseMail: false, commentOnMyCaseMail: false };
  it.each([
    ['none', off, false],
    ['bell new case', { ...off, newCase: true }, true],
    ['bell any comment', { ...off, commentOnAnyCase: true }, true],
    ['bell my comment', { ...off, commentOnMyCase: true }, true],
    ['mail only', { ...off, newCaseMail: true }, true],
    ['NOTIF5 comment mail on any case only', { ...off, commentOnAnyCaseMail: true }, true],
    ['NOTIF5 comment mail on my case only', { ...off, commentOnMyCaseMail: true }, true],
    ['case description in the mail alone is no source', { ...off, newCaseContent: true }, false],
  ])('anySourceOn_%s_is%s', (_name, sources, expected) => {
    expect(anySourceOn(sources)).toBe(expected);
  });

  it('anySourceOn_noSubscription_isOff', () => {
    expect(anySourceOn(undefined)).toBe(false);
  });
});
