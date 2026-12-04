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

export const isCommunityAdmin = (me: Roles): boolean => me?.memberships.some((m) => m.role === 'Admin') ?? false;

export const isAnyAdmin = (me: Roles): boolean => isSystemAdmin(me) || isCommunityAdmin(me);

export const administers = (me: Roles, communityId: string): boolean =>
  isSystemAdmin(me) || (me?.memberships.some((m) => m.role === 'Admin' && m.communityId === communityId) ?? false);
