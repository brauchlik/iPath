import type { GroupSubscription } from '../api/types';

// NOTIF1: the short words of the overview table. Pure, so the table and the phone line say the same.
export type FilterKind = 'default' | 'own' | 'none';

// "default": the group uses the profile's list; "own (n)": its own list; "none": no filter applies (own list empty, or nothing to inherit).
// NOTIF2: the case-type list counts like the body-site list: a filter is set when either list has an entry.
type FilterItem = Pick<GroupSubscription, 'useProfileFilter' | 'filterCodes' | 'effectiveFilterCodes'> & Partial<Pick<GroupSubscription, 'caseTypes' | 'effectiveCaseTypes'>>;

export function filterKind(item: FilterItem): FilterKind {
  if (item.useProfileFilter) return item.effectiveFilterCodes.length + (item.effectiveCaseTypes?.length ?? 0) > 0 ? 'default' : 'none';
  return item.filterCodes.length + (item.caseTypes?.length ?? 0) > 0 ? 'own' : 'none';
}

// The sources that are on, as the keys of their short names, in the dialog's order.
export function sourceKeys(sources: GroupSubscription['sources']): ('newCase' | 'commentOnAnyCase' | 'commentOnMyCase')[] {
  const order = ['newCase', 'commentOnAnyCase', 'commentOnMyCase'] as const;
  return order.filter((key) => sources[key]);
}
