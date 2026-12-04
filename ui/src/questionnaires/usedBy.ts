import type { UsedBy } from '../api/questionnaires';

export const ownerRoute = (owner: Pick<UsedBy, 'kind' | 'id'>) => (owner.kind === 'Community' ? `/admin/communities/${owner.id}` : `/admin/groups/${owner.id}`);

// One entry per community or group: it can link the same questionnaire for several usages.
export function distinctOwners(usedBy: UsedBy[]): UsedBy[] {
  const seen = new Set<string>();
  return usedBy.filter((owner) => {
    const key = `${owner.kind}:${owner.id}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}
