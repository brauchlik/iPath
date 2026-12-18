import { describe, expect, it } from 'vitest';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';
import { adminHome, adminNav, needsTwoFactor, seesQuestionnaires } from '../../src/session/adminRoles';

// QROLE1: the global role QuestionnaireAdmin sees Questionnaires in the Administration section and nothing else; a system admin sees everything.
const me = (roles: string[], communityAdmin = false) => ({
  account: { roles },
  memberships: communityAdmin ? [{ role: 'Admin', communityId: 'c1' }] : [],
});

describe('QROLE1 admin menu', () => {
  it('adminNav_QuestionnaireAdminOnly_ShowsOnlyQuestionnaires', () => {
    expect(adminNav(me(['User', 'QuestionnaireAdmin']))).toEqual(['questionnaires']);
    expect(adminHome(me(['User', 'QuestionnaireAdmin']))).toBe('/admin/questionnaires');
    expect(needsTwoFactor(me(['User', 'QuestionnaireAdmin']))).toBe(true);
  });

  it('adminNav_SystemAdmin_ShowsEverything', () => {
    expect(adminNav(me(['User', 'Admin']))).toEqual(['users', 'groups', 'communities', 'questionnaires', 'content', 'email', 'system', 'feedback']);
    expect(adminHome(me(['User', 'Admin']))).toBe('/admin/communities');
  });

  it('adminNav_CommunityAdmin_NoQuestionnaires', () => {
    expect(adminNav(me(['User'], true))).toEqual(['groups', 'communities']);
    expect(seesQuestionnaires(me(['User'], true))).toBe(false);
  });

  it('adminNav_PlainUser_NoSection', () => {
    expect(adminNav(me(['User']))).toEqual([]);
    expect(needsTwoFactor(me(['User', 'Developer']))).toBe(false);
  });

  it('roleLabel_EnDeFr_Present', () => {
    for (const locale of [en, de, fr] as Record<string, string>[]) {
      expect(locale['admin.user.role.questionnaireAdmin']).toBeTruthy();
    }
  });
});
