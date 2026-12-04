import type { ApiResult } from '@ui/api/http';
import type { CaseListItem, CasePage } from '@ui/api/types';
import type { ListFilter, Store } from '../offline/store';

// The case lists over the phone's copy, with the server behind it for what the copy does not hold.
//
// First pages come from the copy (at once, also offline). A page that ends the copy continues on the server ("S:" cursors): the server's own list
// from its first page, without the cases the copy already showed, and what it sends is not stored. Offline the list ends there and says so.
// What is new or unread belongs to the server (it knows what the person opened on any device): those lists ask the server first, and fall back to the
// numbers the last server list left on the phone only when the server cannot be reached. The cursors are ours: "L:<offset>" in the copy, "S:<server cursor>"
// at the server.
export interface ListDeps {
  store: Store;
  ownerId: () => string | null;
  online: () => boolean;
  server: (groupId: string | null, query: URLSearchParams) => Promise<ApiResult<CasePage>>;
  reached: (ok: boolean) => void;
}

export interface ListAnswer {
  page: ApiResult<CasePage>;
  // The list stopped for lack of a connection (the screen says "Older cases need a connection").
  endedOffline: boolean;
}

const maxServerPages = 5;

function filterOf(groupId: string | null, query: URLSearchParams, ownerId: string | null): ListFilter {
  const flag = query.get('new') === 'true' ? 'new' : query.get('newComments') === 'true' ? 'newComments' : query.get('unread') === 'true' ? 'unread' : undefined;
  return {
    groupId,
    ownerId: query.get('mine') === 'true' ? (ownerId ?? '-') : null,
    search: query.get('search') ?? '',
    ...(flag ? { flag } : {}),
  };
}

// totalCount stays what the copy holds: the screen shows "no cases" for a total of 0, and an empty last page must not say that about a list that has rows.
const emptyPage = (pageSize: number, totalCount = 0): CasePage => ({ items: [], page: 1, pageSize, totalCount, unreadCount: 0, nextCursor: null });

function columnFlags(items: CaseListItem[]): Pick<CasePage, 'hasAccessionNo' | 'hasBodySite' | 'hasCaseType'> {
  return { hasAccessionNo: items.some((i) => !!i.accessionNo), hasBodySite: items.some((i) => !!i.bodySiteCode), hasCaseType: items.some((i) => !!i.caseType) };
}

export async function loadList(deps: ListDeps, groupId: string | null, query: URLSearchParams): Promise<ListAnswer> {
  const pageSize = Math.max(1, Number(query.get('pageSize')) || 25);
  const sort = query.get('sort') ?? 'newest';
  const after = query.get('after');
  const filter = filterOf(groupId, query, deps.ownerId());
  const serverOwned = filter.flag !== undefined;
  const asked = (cursor: string | null): URLSearchParams => {
    const next = new URLSearchParams(query);
    next.delete('after');
    next.delete('page');
    if (cursor) next.set('after', cursor);
    else next.set('page', '1');
    return next;
  };

  async function fromServer(cursor: string | null, hide: Set<string>): Promise<ListAnswer> {
    let current = cursor;
    for (let pages = 0; pages < maxServerPages; pages++) {
      const result = await deps.server(groupId, asked(current));
      deps.reached(result.ok || result.status !== 0);
      if (!result.ok) {
        if (result.status === 0) return { page: { ok: true, status: 200, data: emptyPage(pageSize, await deps.store.countCases(filter)) }, endedOffline: true };
        return { page: result, endedOffline: false };
      }

      if (serverOwned) await deps.store.rememberListItems(result.data.items);
      const items = result.data.items.filter((i) => !hide.has(i.id));
      const next = result.data.nextCursor ? `S:${result.data.nextCursor}` : null;
      if (items.length > 0 || !next || pages === maxServerPages - 1) {
        return { page: { ok: true, status: 200, data: { ...result.data, items, nextCursor: next } }, endedOffline: false };
      }

      current = result.data.nextCursor;
    }

    return { page: { ok: true, status: 200, data: emptyPage(pageSize) }, endedOffline: false };
  }

  if (after?.startsWith('S:')) {
    const hide = serverOwned ? new Set<string>() : new Set(await deps.store.idsMatching(filter));
    return fromServer(after.slice(2) || null, hide);
  }

  if (serverOwned && !after && deps.online()) {
    const answer = await fromServer(null, new Set());
    if (!(answer.page.ok && answer.endedOffline)) return answer;
  }

  const offset = after?.startsWith('L:') ? Math.max(0, Number(after.slice(2)) || 0) : 0;
  const total = await deps.store.countCases(filter);
  const items = await deps.store.listCases({ ...filter, sort, offset, limit: pageSize });
  const more = offset + items.length < total;
  const base: CasePage = { items, page: 1, pageSize, totalCount: total, unreadCount: 0, nextCursor: more ? `L:${offset + items.length}` : null, ...columnFlags(items) };

  if (!more && !serverOwned) {
    // The copy is used up: the older cases are the server's.
    if (!deps.online()) return { page: { ok: true, status: 200, data: base }, endedOffline: true };
    if (items.length === 0) return fromServer(null, new Set());
    return { page: { ok: true, status: 200, data: { ...base, nextCursor: 'S:' } }, endedOffline: false };
  }

  return { page: { ok: true, status: 200, data: base }, endedOffline: !more && !deps.online() };
}
