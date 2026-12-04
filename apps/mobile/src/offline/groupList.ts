import type { GroupSummary } from '@ui/api/types';

// Whether the group list the server just gave differs from the one the copy holds: a group is new or gone, or one changed its name, community, mode or the
// person's role in it. The unread and total numbers are left out on purpose (a "mark read" changes only those). Nothing stored yet counts as changed.
const key = (g: GroupSummary) =>
  JSON.stringify([g.id, g.name, g.communityId, g.communityName, g.communitySlug, g.membershipMode, g.access.isMember, g.access.isModerator, g.access.canManage, g.access.canConfigure, g.access.canStartCase]);

export function groupListChanged(stored: readonly GroupSummary[] | null, fresh: readonly GroupSummary[]): boolean {
  if (stored === null || stored.length !== fresh.length) return true;
  const held = new Set(stored.map(key));
  return fresh.some((g) => !held.has(key(g)));
}
