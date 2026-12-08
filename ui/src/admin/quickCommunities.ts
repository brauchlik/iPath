import { saveUserCommunities } from '../api/memberships';
import type { AdminCommunity } from '../api/admin';
import type { ApiFailure } from '../api/http';

// ADMUSER1: the quick "Add to communities" of the admin user page. Every selected community is saved by itself (the plain Member role, a new row: nothing
// expected), so a refusal in one (banned there, not allowed) leaves the others added; the result says which worked and which not.
export interface QuickAddResult {
  added: string[];
  failed: { name: string; failure: ApiFailure }[];
}

// The communities the admin may add to (the list the grid's community filter uses), less those the user is already in.
export const offeredCommunities = (all: readonly AdminCommunity[], memberOf: readonly { communityId: string }[]): AdminCommunity[] => {
  const taken = new Set(memberOf.map((m) => m.communityId));
  return all.filter((c) => !taken.has(c.id));
};

export async function addAsMember(userId: string, communities: readonly { id: string; name: string }[]): Promise<QuickAddResult> {
  const result: QuickAddResult = { added: [], failed: [] };
  for (const community of communities) {
    const saved = await saveUserCommunities(userId, [{ communityId: community.id, role: 'Member', banReason: null, expectedRole: null }]);
    if (saved.ok) result.added.push(community.name);
    else result.failed.push({ name: community.name, failure: saved });
  }

  return result;
}
