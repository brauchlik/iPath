import { describe, expect, it } from 'vitest';
import { canDownloadOriginal } from '../../src/content/downloadOriginal';

const me = (roles: string[], memberships: { role: string; communityId: string }[] = []) => ({ account: { roles }, memberships });
const aCase = { groupId: 'g1' };

describe('canDownloadOriginal', () => {
  it.each([
    [['Admin'], [], true],
    [['Developer'], [], true],
    [['Admin', 'Developer'], [], true],
    [[], [], false],
    [['User'], [{ role: 'Admin', communityId: 'c1' }], false],
    [['User'], [{ role: 'Moderator', communityId: 'c1' }], false],
  ])('canDownloadOriginal_Roles%j_Memberships%j_is%j', (roles, memberships, expected) => {
    expect(canDownloadOriginal(aCase, me(roles, memberships))).toBe(expected);
  });

  it('canDownloadOriginal_NotSignedIn_IsFalse', () => {
    expect(canDownloadOriginal(aCase, null)).toBe(false);
  });
});
