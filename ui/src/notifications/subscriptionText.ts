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
export function sourceKeys(sources: Pick<GroupSubscription['sources'], 'newCase' | 'commentOnAnyCase' | 'commentOnMyCase'>): ('newCase' | 'commentOnAnyCase' | 'commentOnMyCase')[] {
  const order = ['newCase', 'commentOnAnyCase', 'commentOnMyCase'] as const;
  return order.filter((key) => sources[key]);
}

// NOTIF3: does this group's e-mail for new cases still follow the profile default after the person set the switch to `mail`? It does only if it followed
// before and the switch still shows the value that counted when the dialog opened; any other state is the group's own choice (which beats the profile
// default, on or off). A row that only changed something else (the bell, a filter, the summary) therefore keeps following the profile default.
export function mailUsesProfile(item: Pick<GroupSubscription, 'mailUsesProfile'> & { sources: Pick<GroupSubscription['sources'], 'newCaseMail'> }, mail: boolean): boolean {
  return item.mailUsesProfile && mail === item.sources.newCaseMail;
}

// NOTIF4: the same rule for the case description in the mail (the group follows the profile default until the person sets the switch to something else).
export function contentUsesProfile(item: Pick<GroupSubscription, 'contentUsesProfile'> & { sources: Pick<GroupSubscription['sources'], 'newCaseContent'> }, content: boolean): boolean {
  return item.contentUsesProfile && content === item.sources.newCaseContent;
}

// The e-mail channel as a word for the overview: on or off (the profile default included). NOTIF5: on when any of the three events is mailed.
export const mailOn = (item: { sources: Pick<GroupSubscription['sources'], 'newCaseMail'> & Partial<Pick<GroupSubscription['sources'], 'commentOnAnyCaseMail' | 'commentOnMyCaseMail'>> }): boolean =>
  item.sources.newCaseMail || !!item.sources.commentOnAnyCaseMail || !!item.sources.commentOnMyCaseMail;

// GRPBELL1: is anything switched on for this group, in any channel (the three bell sources or an e-mail: new cases, NOTIF5 comments)? The group page's bell shows this.
// The case description in the mail is a setting of the mail, not a source, so it does not count.
export function anySourceOn(sources: GroupSubscription['sources'] | undefined): boolean {
  return !!sources && (sources.newCase || sources.commentOnAnyCase || sources.commentOnMyCase || sources.newCaseMail || !!sources.commentOnAnyCaseMail || !!sources.commentOnMyCaseMail);
}
