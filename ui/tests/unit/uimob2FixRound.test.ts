import { describe, expect, it } from 'vitest';
import { adminFoldable } from '../../src/components/drawerAdmin';
import { adoptSavedProfile, languageToSave } from '../../src/components/profileLanguage';

describe('languageToSave (the profile form\'s Save)', () => {
  it('languageToSave_OwnNoLanguage_SavesTheShownPageLanguage', () => {
    expect(languageToSave(true, null, 'de')).toBe('de');
  });

  it('languageToSave_OwnWithLanguage_SavesIt', () => {
    expect(languageToSave(true, 'fr', 'de')).toBe('fr');
  });

  it('languageToSave_OwnUnknownPageLanguage_LeavesItOut', () => {
    expect(languageToSave(true, null, 'xx')).toBeNull();
  });

  it('languageToSave_AnotherPersonsProfile_NeverSends', () => {
    expect(languageToSave(false, 'fr', 'de')).toBeNull();
  });
});

describe('adoptSavedProfile (the language was saved from the menu while the form is open)', () => {
  const original = { version: 'v1', language: null as string | null, phone: '1' };

  it('adoptSavedProfile_TakesTheNewVersionAndLanguage_KeepsTypedEdits', () => {
    const form = { ...original, phone: '999' };

    const adopted = adoptSavedProfile(original, form, { version: 'v2', language: 'fr' });

    expect(adopted.form).toEqual({ version: 'v2', language: 'fr', phone: '999' });
    expect(adopted.original).toEqual({ version: 'v2', language: 'fr', phone: '1' });
  });

  it('adoptSavedProfile_LanguageChosenOnTheForm_KeepsThatChoice', () => {
    const form = { ...original, language: 'de' };

    const adopted = adoptSavedProfile(original, form, { version: 'v2', language: 'fr' });

    expect(adopted.form.language).toBe('de');
    expect(adopted.form.version).toBe('v2');
  });
});

describe('adminFoldable (the ADMINISTRATION toggle exists only in the full drawer)', () => {
  it('adminFoldable_Wide_Never', () => {
    expect(adminFoldable(false, false, true)).toBe(false);
  });

  it('adminFoldable_Phone_DrawerOpenOrNot', () => {
    expect(adminFoldable(true, true, false)).toBe(true);
    expect(adminFoldable(true, true, true)).toBe(true);
  });

  it('adminFoldable_BetweenPhoneAndNarrow_OnlyWithTheDrawerOpen_NotInTheRail', () => {
    expect(adminFoldable(true, false, false)).toBe(false);
    expect(adminFoldable(true, false, true)).toBe(true);
  });
});
