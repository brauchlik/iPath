import { isSystemAdmin } from '../session/adminRoles';
import { isDeveloper } from '../session/roles';

type Account = { readonly account: { readonly roles: readonly string[] }; readonly memberships: readonly { readonly role: string; readonly communityId: string }[] } | null | undefined;

// Who is offered "Download original" under an open file. Only the link is hidden: the file itself is reachable for every
// viewer (the viewer needs it). One place, so a later group setting (admins only / moderators / all members) changes only this.
export function canDownloadOriginal(_case: { readonly groupId: string }, me: Account): boolean {
  return isSystemAdmin(me) || isDeveloper(me);
}
