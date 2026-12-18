// Hides what the account cannot use; the server still decides every call (api-for-ui.md §1).
type Roles = {
  readonly account: { readonly roles: readonly string[] };
  readonly memberships: readonly { readonly role: string; readonly communityId: string }[];
} | null | undefined;

export const isSystemAdmin = (me: Roles): boolean => me?.account.roles.includes('Admin') ?? false;

// the architect, 7 Nov: feedback is for system admins and developers (the server decides the same).
export const seesFeedback = (me: Roles): boolean => isSystemAdmin(me) || (me?.account.roles.includes('Developer') ?? false);

// S1: the System page: system admins (settings, languages, event log) and developers (event log, server).
export const seesSystem = (me: Roles): boolean => isSystemAdmin(me) || (me?.account.roles.includes('Developer') ?? false);

// QROLE1: the global role QuestionnaireAdmin maintains the questionnaires and nothing else (the server needs 2FA for it).
export const isQuestionnaireAdmin = (me: Roles): boolean => me?.account.roles.includes('QuestionnaireAdmin') ?? false;

export const seesQuestionnaires = (me: Roles): boolean => isSystemAdmin(me) || isQuestionnaireAdmin(me);

// The 2FA block of the Security page and the code gate: the roles whose functions need a code.
export const needsTwoFactor = (me: Roles): boolean => isSystemAdmin(me) || isQuestionnaireAdmin(me);

export const isCommunityAdmin = (me: Roles): boolean => me?.memberships.some((m) => m.role === 'Admin') ?? false;

export const isAnyAdmin = (me: Roles): boolean => isSystemAdmin(me) || isCommunityAdmin(me);

export const administers = (me: Roles, communityId: string): boolean =>
  isSystemAdmin(me) || (me?.memberships.some((m) => m.role === 'Admin' && m.communityId === communityId) ?? false);

// The entries of the sidebar's Administration section, in their order; empty: no section. One place, so the menu and its test agree.
export type AdminNavItem = 'users' | 'groups' | 'communities' | 'questionnaires' | 'content' | 'email' | 'system' | 'feedback';

export function adminNav(me: Roles): AdminNavItem[] {
  const items: [AdminNavItem, boolean][] = [
    ['users', isSystemAdmin(me)],
    ['groups', isAnyAdmin(me)],
    ['communities', isAnyAdmin(me)],
    ['questionnaires', seesQuestionnaires(me)],
    ['content', isSystemAdmin(me)],
    ['email', isSystemAdmin(me)],
    ['system', seesSystem(me)],
    ['feedback', seesFeedback(me)],
  ];
  return items.filter(([, shown]) => shown).map(([item]) => item);
}

// Where /admin leads: the first entry the account sees (communities for an admin, as before).
export const adminHome = (me: Roles): string => {
  const items = adminNav(me);
  return items.includes('communities') || items.length === 0 ? '/admin/communities' : `/admin/${items[0]}`;
};
