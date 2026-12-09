import { beforeEach, describe, expect, it, vi } from 'vitest';

const me = { value: null as { account: { id: string }; profile: { language: string | null } } | null };
const refresh = vi.fn();
vi.mock('../../src/session/useSession', () => ({ useSession: () => ({ me, refresh }) }));
const getUserProfile = vi.fn();
const putUserProfile = vi.fn();
vi.mock('../../src/api/admin', () => ({ getUserProfile: (id: string) => getUserProfile(id), putUserProfile: (id: string, body: unknown) => putUserProfile(id, body) }));

const { accountLanguageToApply, saveAccountLanguage } = await import('../../src/session/accountLanguage');

describe('accountLanguageToApply (the sign-in switch decision)', () => {
  it('accountLanguageToApply_SetAndOffered_SwitchesToIt', () => {
    expect(accountLanguageToApply('de', null, 'en')).toBe('de');
    expect(accountLanguageToApply('fr', ['de', 'fr'], 'en')).toBe('fr');
  });

  it('accountLanguageToApply_NoLanguage_KeepsTheBrowserChoice', () => {
    expect(accountLanguageToApply(null, null, 'fr')).toBeNull();
    expect(accountLanguageToApply(undefined, null, 'fr')).toBeNull();
    expect(accountLanguageToApply('', null, 'fr')).toBeNull();
  });

  it('accountLanguageToApply_AlreadyInUse_NothingToDo', () => {
    expect(accountLanguageToApply('de', null, 'de')).toBeNull();
  });

  it('accountLanguageToApply_NoLongerOffered_FallsBack', () => {
    expect(accountLanguageToApply('fr', ['de'], 'en')).toBeNull();
    expect(accountLanguageToApply('de', [], 'fr')).toBeNull();
  });

  it('accountLanguageToApply_English_IsAlwaysOffered', () => {
    expect(accountLanguageToApply('en', ['de'], 'de')).toBe('en');
  });

  it('accountLanguageToApply_NotAShippedLanguage_Ignored', () => {
    expect(accountLanguageToApply('xx', null, 'en')).toBeNull();
  });
});

describe('saveAccountLanguage (the avatar menu)', () => {
  const profile = { firstName: 'A', familyName: 'B', language: null, version: 'v1' };
  beforeEach(() => {
    me.value = { account: { id: 'u1' }, profile: { language: null } };
    getUserProfile.mockReset().mockResolvedValue({ ok: true, data: profile });
    putUserProfile.mockReset().mockResolvedValue({ ok: true, data: { ...profile, language: 'de', version: 'v2' } });
    refresh.mockReset();
  });

  it('saveAccountLanguage_SignedIn_SendsTheProfileAsLoadedWithTheLanguage', async () => {
    expect(await saveAccountLanguage('de')).toBe(true);

    expect(putUserProfile).toHaveBeenCalledWith('u1', { firstName: 'A', familyName: 'B', language: 'de', version: 'v1' });
    expect(refresh).toHaveBeenCalled();
  });

  it('saveAccountLanguage_SignedOut_CallsNothing', async () => {
    me.value = null;

    expect(await saveAccountLanguage('de')).toBe(true);

    expect(getUserProfile).not.toHaveBeenCalled();
    expect(putUserProfile).not.toHaveBeenCalled();
  });

  it('saveAccountLanguage_AlreadyStored_NoSecondCall', async () => {
    getUserProfile.mockResolvedValue({ ok: true, data: { ...profile, language: 'de' } });

    expect(await saveAccountLanguage('de')).toBe(true);

    expect(putUserProfile).not.toHaveBeenCalled();
  });

  it('saveAccountLanguage_PutFails_ReportsFalse', async () => {
    putUserProfile.mockResolvedValue({ ok: false, status: 500, code: null });

    expect(await saveAccountLanguage('de')).toBe(false);
    expect(refresh).not.toHaveBeenCalled();
  });

  it('saveAccountLanguage_ReadFails_ReportsFalse', async () => {
    getUserProfile.mockResolvedValue({ ok: false, status: 500, code: null });

    expect(await saveAccountLanguage('de')).toBe(false);
    expect(putUserProfile).not.toHaveBeenCalled();
  });
});
