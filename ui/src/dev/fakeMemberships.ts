import type { Candidate, CommunityChoice, GroupChoice, MembershipRow } from '../api/memberships';

// Fake answers of the membership endpoints for the design catalog: synthetic rows, with the cases the grid has to show (an Inherit
// row, a banned row, a read-only row, a row whose profile is not available as consultant, a group banned in the community).
const all = ['Member', 'Moderator', 'Banned', 'None'];
const base = { banReason: null, consultant: false, canEditConsultant: true, consultantAvailable: true, bannedInCommunity: false };

const groupRows: MembershipRow[] = [
  { ...base, id: 'g1', name: 'Bone tumour board', communityName: 'iPath', membershipMode: 'Own', role: 'Moderator', consultant: true, allowedRoles: all },
  { ...base, id: 'g2', name: 'Sarcoma working group', communityName: 'Example Hospital', membershipMode: 'InheritDelta', role: 'Member', allowedRoles: all },
  { ...base, id: 'g3', name: 'Sample consultations', communityName: 'iPath', membershipMode: 'Inherit', role: 'Moderator', allowedRoles: ['Moderator', 'None'] },
  { ...base, id: 'g4', name: 'Spam trap', communityName: 'iPath', membershipMode: 'Own', role: 'Banned', banReason: 'Repeated advertising (synthetic).', canEditConsultant: false, allowedRoles: ['Member', 'None'] },
  { ...base, id: 'g5', name: 'Read-only group', communityName: 'Example Hospital', membershipMode: 'Own', role: 'Member', canEditConsultant: false, allowedRoles: [] },
  { ...base, id: 'g6', name: 'No consultant profile', communityName: 'iPath', membershipMode: 'Own', role: 'Member', consultantAvailable: false, allowedRoles: all },
  { ...base, id: 'g7', name: 'Out of this community', communityName: 'Example Radiology', membershipMode: 'Own', role: 'Member', canEditConsultant: false, bannedInCommunity: true, allowedRoles: [] },
];

const people = [
  ['Ada Lovelace', 'ada', 'Example Hospital'], ['Grace Hopper', 'grace', 'Example Clinic'], ['Alan Turing', 'alan', 'Example Laboratory'],
  ['Edsger Dijkstra', 'edsger', 'Example Hospital'], ['Barbara Liskov', 'barbara', 'Example Clinic'],
] as const;

const personRow = (i: number, role: MembershipRow['role'], allowedRoles: string[], extra: Partial<MembershipRow> = {}): MembershipRow => {
  const [name, userName, organisation] = people[i % people.length]!;
  const [firstName, familyName] = name.split(' ');
  return { ...base, id: `u${i}`, userName, firstName: firstName ?? null, familyName: familyName ?? null, organisation, email: null, role, allowedRoles, ...extra };
};

const memberRows: MembershipRow[] = [
  personRow(0, 'Moderator', all, { consultant: true, email: 'ada@example.org' }),
  personRow(1, 'Member', all),
  personRow(2, 'Banned', ['Member', 'None'], { banReason: 'Harassed another member (synthetic).', canEditConsultant: false }),
  personRow(3, 'Member', [], { canEditConsultant: false }),
  personRow(4, 'Member', all, { consultantAvailable: false }),
  { ...personRow(5, 'Member', ['Banned', 'Moderator'], { canEditConsultant: false }), id: 'u-inh', userName: 'inherited', inherited: true },
];

const communityRows: MembershipRow[] = [
  { id: 'c1', name: 'iPath', role: 'Admin', banReason: null, allowedRoles: ['Member', 'Admin', 'Banned', 'None'] },
  { id: 'c2', name: 'Example Hospital', role: 'Member', banReason: null, allowedRoles: ['Member', 'Admin', 'Banned', 'None'] },
  { id: 'c3', name: 'Example Radiology', role: 'Banned', banReason: 'Left the programme (synthetic).', allowedRoles: ['Member', 'None'] },
  { id: 'c4', name: 'Read-only community', role: 'Member', banReason: null, allowedRoles: [] },
];

const communityMemberRows: MembershipRow[] = memberRows.map((r, i) => ({
  ...r, id: `m${i}`, role: i === 0 ? 'Admin' : r.role, allowedRoles: r.allowedRoles.length ? ['Member', 'Admin', 'Banned', 'None'] : [],
}));

interface Body { page?: number; pageSize?: number; sort?: string | null; desc?: boolean; search?: string | null; filter?: string | null; communityId?: string | null; text?: string; allUsers?: boolean }

const text = (row: MembershipRow) => [row.name, row.communityName, row.userName, row.firstName, row.familyName, row.organisation].filter(Boolean).join(' ').toLowerCase();
const sortKey = (row: MembershipRow, sort: string): string | number => {
  if (sort === 'consultant') return row.consultant ? 0 : 1;
  if (sort === 'community') return row.communityName ?? row.name ?? '';
  if (sort === 'organisation') return row.organisation ?? '';
  if (sort === 'group') return row.name ?? '';
  return row.name ?? row.userName ?? '';
};

function page(rows: MembershipRow[], body: Body, extra: Record<string, unknown> = {}) {
  const filter = body.filter ?? 'all';
  let list = rows.filter((r) => (filter === 'all' ? true : filter === 'consultant' ? r.consultant : filter === 'inherited' ? !!r.inherited : filter === 'member' ? r.role === 'Member' : r.role.toLowerCase() === filter));
  if (body.search) list = list.filter((r) => text(r).includes(body.search!.toLowerCase()));
  if (body.communityId) list = list.filter((r) => r.communityName === body.communityId);
  const sort = body.sort ?? '';
  list = [...list].sort((a, b) => String(sortKey(a, sort)).localeCompare(String(sortKey(b, sort))) * (body.desc ? -1 : 1));
  const size = body.pageSize ?? 25;
  const current = body.page ?? 1;
  return { items: list.slice((current - 1) * size, current * size), page: current, pageSize: size, totalCount: list.length, ...extra };
}

const candidates: Candidate[] = [
  { userId: 'n1', userName: 'chiara', firstName: 'Chiara', familyName: 'Rossi', organisation: 'Example Hospital', banned: false, listed: false },
  { userId: 'n2', userName: 'christoph', firstName: 'Christoph', familyName: 'Roth', organisation: 'Example Clinic', banned: false, listed: false },
  { userId: 'u2', userName: 'alan', firstName: 'Alan', familyName: 'Turing', organisation: 'Example Laboratory', banned: true, listed: false },
  { userId: 'u1', userName: 'grace', firstName: 'Grace', familyName: 'Hopper', organisation: 'Example Clinic', banned: false, listed: true },
];

const groupChoices: GroupChoice[] = [
  { groupId: 'n1', name: 'Sample Bone Club', communityId: 'c2', communityName: 'Example Hospital', membershipMode: 'Own', banned: false, listed: false },
  { groupId: 'n2', name: 'Sample reference panel', communityId: 'c1', communityName: 'iPath', membershipMode: 'Inherit', banned: false, listed: false },
  { groupId: 'g4', name: 'Spam trap', communityId: 'c1', communityName: 'iPath', membershipMode: 'Own', banned: true, listed: false },
  { groupId: 'g1', name: 'Bone tumour board', communityId: 'c1', communityName: 'iPath', membershipMode: 'Own', banned: false, listed: true },
];

const communityChoices: CommunityChoice[] = [
  { communityId: 'n1', name: 'Example Association', banned: false, listed: false },
  { communityId: 'c3', name: 'Example Radiology', banned: true, listed: false },
  { communityId: 'c1', name: 'iPath', banned: false, listed: true },
];

const matching = <T extends { userName?: string | null; name?: string }>(list: T[], needle: string) => list.filter((x) => JSON.stringify(x).toLowerCase().includes(needle.toLowerCase()));

// undefined: not a membership endpoint.
export function fakeMembershipAnswer(url: string, method: string, raw: unknown): unknown {
  const body = (raw ?? {}) as Body;
  if (method === 'PUT' && /\/(group-memberships|community-memberships|member-rows)$/.test(url)) return null;
  if (method === 'GET' && url === '/api/communities') return [{ id: 'iPath', name: 'iPath' }, { id: 'Example Hospital', name: 'Example Hospital' }];
  if (method !== 'POST') return undefined;
  if (/\/group-memberships\/search$/.test(url)) return page(groupRows, body);
  if (/\/community-memberships\/search$/.test(url)) return page(communityRows, body);
  if (/\/groups\/[^/]+\/member-rows\/search$/.test(url)) return page(memberRows, body, { membershipMode: 'InheritDelta', canAdd: true, canSearchAllUsers: true });
  if (/\/communities\/[^/]+\/member-rows\/search$/.test(url)) return page(communityMemberRows, body);
  if (/\/group-choices$/.test(url)) return matching(groupChoices, body.text ?? '');
  if (/\/community-choices$/.test(url)) return matching(communityChoices, body.text ?? '');
  if (/\/member-candidates$/.test(url)) return matching(candidates, body.text ?? '');
  return undefined;
}
