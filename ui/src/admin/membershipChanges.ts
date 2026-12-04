import type { MemberRole, MemberSaveItem, MembershipRow } from '../api/memberships';

export const banReasonMax = 500;

export interface RowState {
  role: MemberRole | null;
  consultant: boolean;
  banReason: string;
}

// original: the row as the server last sent it. expected: what the server must still have (an inherited member has no row of their
// own, so nothing is expected).
export interface Pending extends RowState {
  original: RowState;
  expected: RowState;
}

export type Changes = ReadonlyMap<string, Pending>;
export type KeyField = 'groupId' | 'userId' | 'communityId';

export const noChanges: Changes = new Map();

export const stateOf = (row: MembershipRow): RowState => ({ role: row.role, consultant: row.consultant ?? false, banReason: row.banReason ?? '' });

export const expectedOf = (row: MembershipRow): RowState => (row.inherited ? { role: null, consultant: false, banReason: '' } : stateOf(row));

const raw = (changes: Changes, row: MembershipRow): RowState => changes.get(row.id) ?? stateOf(row);

// A banned or removed row has no consultant flag; the pending state keeps the chosen one, so choosing the old role again gets it back.
const hasNoFlag = (role: RowState['role']) => role === 'Banned' || role === null;

export const effective = (changes: Changes, row: MembershipRow): RowState => {
  const state = raw(changes, row);
  return hasNoFlag(state.role) ? { ...state, consultant: false } : state;
};

const same = (a: RowState, b: RowState) =>
  a.role === b.role && (hasNoFlag(a.role) || a.consultant === b.consultant) && (a.role !== 'Banned' || a.banReason === b.banReason);

function commit(changes: Changes, row: MembershipRow, next: RowState): Changes {
  const existing = changes.get(row.id);
  const original = existing?.original ?? stateOf(row);
  const expected = existing?.expected ?? expectedOf(row);
  const out = new Map(changes);
  if (same(next, original)) {
    out.delete(row.id);
  } else {
    out.set(row.id, { ...next, original, expected });
  }

  return out;
}

// allowedRoles leaves out the role the row has now; a row with nothing allowed is read-only, so even that role stays fixed.
export const allows = (row: MembershipRow, role: MemberRole | 'None') =>
  row.allowedRoles.includes(role) || (role !== 'None' && row.role === role && row.allowedRoles.length > 0);

// A radio: choosing the role the row already has changes nothing. Clearing is the remove control (removeRow).
export function chooseRole(changes: Changes, row: MembershipRow, role: MemberRole): Changes {
  const now = raw(changes, row);
  if (!allows(row, role) || now.role === role) return changes;
  return commit(changes, row, { ...now, role });
}

export function removeRow(changes: Changes, row: MembershipRow): Changes {
  if (!allows(row, 'None')) return changes;
  return commit(changes, row, { ...raw(changes, row), role: null });
}

export function undoRemove(changes: Changes, row: MembershipRow): Changes {
  const original = changes.get(row.id)?.original ?? stateOf(row);
  return original.role === null ? changes : commit(changes, row, original);
}

export const consultantEditable = (row: MembershipRow, state: RowState) =>
  !!row.canEditConsultant && !!row.consultantAvailable && state.role !== null && state.role !== 'Banned';

export function setConsultant(changes: Changes, row: MembershipRow, on: boolean): Changes {
  const now = effective(changes, row);
  if (!consultantEditable(row, now) || now.consultant === on) return changes;
  return commit(changes, row, { ...raw(changes, row), consultant: on });
}

export function setBanReason(changes: Changes, row: MembershipRow, text: string): Changes {
  const now = raw(changes, row);
  if (now.role !== 'Banned') return changes;
  return commit(changes, row, { ...now, banReason: text });
}

export const reasonProblem = (state: RowState): 'required' | 'length' | null => {
  if (state.role !== 'Banned') return null;
  const text = state.banReason.trim();
  return text === '' ? 'required' : text.length > banReasonMax ? 'length' : null;
};

export const missingReasons = (changes: Changes): string[] => [...changes].filter(([, p]) => reasonProblem(p) !== null).map(([key]) => key);

// Changed rows only; role null removes. The consultant flag is always sent: the server reads a missing one as "no".
export function saveItems(changes: Changes, keyField: KeyField, withConsultant: boolean): MemberSaveItem[] {
  return [...changes].map(([key, p]) => {
    const item: MemberSaveItem = { [keyField]: key, role: p.role };
    if (withConsultant) item.consultant = hasNoFlag(p.role) ? false : p.consultant;
    item.banReason = p.role === 'Banned' ? p.banReason.trim() : null;
    item.expectedRole = p.expected.role;
    if (withConsultant) item.expectedConsultant = p.expected.consultant;
    return item;
  });
}

// After a refused Save (409 Membership.Stale) the row the server named (staleId) is dropped first: it may be gone, or off the loaded
// page. Then, if the page loaded again (loaded is null when the reload failed), a pending change whose row now differs from the row
// it was made on is dropped too; rows not on the loaded page cannot be compared and stay.
export function settleStale(changes: Changes, staleId: string | null, loaded: MembershipRow[] | null): Changes {
  let out = changes;
  if (staleId !== null && changes.has(staleId)) {
    const dropped = new Map(changes);
    dropped.delete(staleId);
    out = dropped;
  }

  return loaded === null ? out : reconcile(out, loaded);
}

export function reconcile(changes: Changes, loaded: MembershipRow[]): Changes {
  const out = new Map(changes);
  for (const row of loaded) {
    const p = changes.get(row.id);
    if (!p) continue;
    const now = stateOf(row);
    if (!same(now, p.original) || (p.expected.role === null) !== !!row.inherited) out.delete(row.id);
  }

  return out;
}
