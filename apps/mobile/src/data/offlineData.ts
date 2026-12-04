import { ref } from 'vue';
import type { ApiFailure, ApiResult } from '@ui/api/http';
import type { CaseComment, CaseDetails, CasePage, GroupSummary, Me, ViewRegion } from '@ui/api/types';
import { postComment } from '@ui/api/content';
import { storedFilesDeep } from '@ui/content/documentTree';
import type { DataLayer } from './dataLayer';
import { loadList } from './localLists';
import { groupListChanged } from '../offline/groupList';
import type { OfflineManager } from '../offline/manager';
import type { OutboxItem } from '../offline/types';
import { checkedView } from '../offline/viewCheck';

interface Counts {
  newCases: number;
  newComments: number;
}

export interface NetworkData {
  cases: (groupId: string | null, query: URLSearchParams) => Promise<ApiResult<CasePage>>;
  caseDetails: (caseId: string) => Promise<ApiResult<CaseDetails>>;
  post: typeof postComment;
  markVisited: DataLayer['markVisited'];
  markGroupRead: DataLayer['markGroupRead'];
  loadMe: () => Promise<Me | null>;
  loadHome: (accountId: string) => Promise<void>;
  refreshCounts: () => Promise<void>;
  seedMe: (me: Me) => void;
  seedHome: (accountId: string, groups: GroupSummary[], counts: Counts) => void;
  // What the home screen shows now, or null when its last load failed.
  homeSnapshot: () => { groups: GroupSummary[]; counts: Counts } | null;
}

export interface OfflineDataLayer extends DataLayer {
  // The account as the app shows it: from the server when it answers, else the copy the phone kept.
  loadMe: () => Promise<string | null>;
  // The comments of a case that are written but not confirmed by the server yet (waiting or failed).
  pendingComments: (caseId: string) => Promise<OutboxItem[]>;
  isPending: (commentId: string) => boolean;
  discardPending: (commentId: string) => Promise<void>;
  // The last list ended for lack of a connection: "Older cases need a connection".
  olderNeedsConnection: ReturnType<typeof ref<boolean>>;
}

const needsConnection = (): ApiFailure => ({ ok: false, status: 0, code: 'App.NeedsConnection', errors: {} });
const locked = (): ApiFailure => ({ ok: false, status: 0, code: 'App.Locked', errors: {} });
const fullFor = 60_000;

// The one layer between the screens and the server, now over the phone's copy (MOB3). Reads come from the copy first and the server refreshes it;
// writes go through the outbox. When the copy is not open (a browser without it, a database that cannot be opened, a lock) the layer is the
// network-only layer of MOB2 or answers "locked": the screens do not change either way.
export function createOfflineData(manager: OfflineManager, network: NetworkData, deps: { now?: () => Date; accountId: () => string | null; accountName: () => string | null }): OfflineDataLayer {
  const now = deps.now ?? (() => new Date());
  const olderNeedsConnection = ref(false);
  const pending = new Set<string>();
  // The full answers read in the last minute, each with the copy's revision of that case when it was read: a sync (or anything else) that changes the case
  // afterwards moves the revision, and the older answer is no longer what the screen should get (MOB7: a new upload and the thumbnails that came with it
  // stayed invisible for up to a minute after a sync).
  const full = new Map<string, { at: number; details: CaseDetails; rev: number }>();
  const remember = (id: string, details: CaseDetails) => full.set(id, { at: Date.now(), details, rev: manager.revisions.get(id) ?? 0 });
  const refreshing = new Set<string>();
  manager.onForget(() => {
    full.clear();
    pending.clear();
    olderNeedsConnection.value = false;
  });

  const copy = () => manager.phase.value === 'open';
  // The group list is written only into a copy that is open and not locked, when the answer arrives (the same gate as the live events: a lock or a wipe may have come meanwhile).
  const writable = () => copy() && manager.dataLock.value === 'none';
  const track = <T>(result: ApiResult<T>): ApiResult<T> => {
    if (result.ok || result.status !== 0) manager.markReachable(true);
    else manager.markReachable(false);
    return result;
  };

  // The server's group list and counts, into memory and into the copy (what the phone shows offline). Says whether the stored list changed (a group is new or gone,
  // or its name or the person's role): the follow-up of a counts-reset syncs only then, and for it an unchanged list is not written again (LIVE2).
  // Refreshes can overlap (the follow-up of an event, a pull to refresh, a screen) and end in any order: each takes a number when it starts, and only an answer
  // newer than the last one stored is written, so an older list never replaces a newer one in the copy (the shared store in memory has the same rule).
  let asked = 0;
  let stored = 0;
  async function refresh(followUp: boolean): Promise<boolean> {
    if (!manager.online.value) return false;
    const mine = ++asked;
    await network.refreshCounts();
    const snapshot = network.homeSnapshot();
    if (!writable() || !snapshot || mine < stored) return false;
    stored = mine;
    const before = await manager.store.getMeta<GroupSummary[]>('groups');
    if (!writable() || mine < stored) return false;
    const changed = groupListChanged(before, snapshot.groups);
    if (changed || !followUp) await manager.store.setMetaMany({ groups: snapshot.groups, counts: snapshot.counts });
    return changed;
  }

  const refreshCounts = async (): Promise<void> => {
    await refresh(false);
  };

  // A membership change seen on the live stream: the manager waits a moment, then calls this and syncs when it says the list changed (LIVE2).
  manager.setGroupRefresher(() => refresh(true));

  async function keep(details: CaseDetails, opened: boolean): Promise<void> {
    if (!copy() || details.state !== 'Published') return;
    const store = manager.store;
    await store.putCases([details], now().toISOString());
    if (opened) await store.markOpened(details.id, now().toISOString());
    void manager.images?.prefetchPreviews([details]);
  }

  // The full answer (with the comment types and forms the sync leaves out) replaces the copy's, once, in the background.
  async function refreshCase(id: string): Promise<void> {
    if (refreshing.has(id) || !manager.online.value) return;
    refreshing.add(id);
    try {
      const result = track(await network.caseDetails(id));
      if (result.ok) {
        await keep(result.data, false);
        manager.notify([id]);
        remember(id, result.data);
      } else if (result.status === 404 && copy()) {
        await manager.dropCases([id]);
        full.delete(id);
        manager.notify([id]);
      }
    } finally {
      refreshing.delete(id);
    }
  }

  const pendingView = (item: OutboxItem): CaseComment => ({
    id: item.id, author: { userId: deps.accountId() ?? '', userName: deps.accountName(), city: null }, text: item.text, postedOn: item.createdOn, documentId: item.documentId,
    locked: false, canEdit: false, editableUntil: null, canLock: false, type: null, removed: false, removedBy: null, canDelete: false, viewRegion: item.viewRegion ?? null,
  });

  // VIEW1-APP: a saved view belongs to a comment on a slide (document kind Wsi) and to nothing else. The screen only offers it for a slide; this is the second
  // lock before the outbox: a view on any other document, or on one this copy does not know, is left off and the comment goes as plain text.
  async function viewFor(caseId: string, documentId: string | null, view: ViewRegion | null): Promise<ViewRegion | null> {
    if (!view || !documentId) return null;
    const details = full.get(caseId)?.details ?? (await manager.store.getCase(caseId))?.details;
    const document = details ? storedFilesDeep(details.documents).find((file) => file.id === documentId) : undefined;
    // Also the shared range and picture checks (offline/viewCheck.ts): a bad picture goes, a bad area drops the view.
    return document?.file.kind === 'Wsi' ? checkedView(view) : null;
  }

  return {
    olderNeedsConnection,

    async cases(groupId, query) {
      if (!copy()) return track(await network.cases(groupId, query));
      if (!manager.readable.value) return locked();
      const answer = await loadList(
        {
          store: manager.store,
          ownerId: deps.accountId,
          online: () => manager.online.value,
          server: network.cases,
          reached: (ok) => manager.markReachable(ok),
        },
        groupId,
        query,
      );
      if (!query.get('after')) olderNeedsConnection.value = false;
      if (answer.endedOffline) olderNeedsConnection.value = true;
      return answer.page;
    },

    async caseDetails(caseId) {
      if (!copy()) return track(await network.caseDetails(caseId));
      if (!manager.readable.value) return locked();
      const recent = full.get(caseId);
      if (recent && Date.now() - recent.at < fullFor && recent.rev === (manager.revisions.get(caseId) ?? 0)) {
        await manager.store.markOpened(caseId, now().toISOString()).catch(() => undefined);
        return { ok: true, status: 200, data: recent.details };
      }

      const stored = await manager.store.getCase(caseId);
      if (stored) {
        await manager.store.markOpened(caseId, now().toISOString());
        void refreshCase(caseId);
        return { ok: true, status: 200, data: stored.details };
      }

      const result = track(await network.caseDetails(caseId));
      if (result.ok) {
        await keep(result.data, true);
        remember(caseId, result.data);
        return result;
      }

      return result.status === 0 ? needsConnection() : result;
    },

    // The outbox first, then the line: a comment is never only in memory. The id is chosen here, so a retry cannot duplicate it.
    postComment: async (caseId, text, documentId = null, type = null, morphologyCode = null, form = null, ...rest) => {
      // The 7th argument (a comment id) is the web's; the app chooses its own. The 8th is the area a slide comment saves.
      const viewRegion = rest[1] ?? null;
      if (!copy() || !manager.readable.value) return track(await network.post(caseId, text, documentId, type, morphologyCode, form, crypto.randomUUID(), viewRegion));
      const id = crypto.randomUUID();
      const view = await viewFor(caseId, documentId, viewRegion);
      const item = { id, caseId, text, documentId, commentType: type, viewRegion: view, createdOn: now().toISOString() };
      await manager.enqueue(item);
      const waiting = (): ApiResult<CaseComment> => {
        pending.add(id);
        return { ok: true, status: 202, data: pendingView({ ...item, status: 'waiting', error: null, attempts: 0 }) };
      };

      if (!manager.online.value) return waiting();
      const answer = track(await network.post(caseId, text, documentId, type, morphologyCode, form, id, view));
      if (answer.ok) {
        await manager.settleOutbox(id, 'sent');
        void manager.syncCase(caseId);
        return answer;
      }

      const transient = answer.status === 0 || answer.status === 401 || answer.status === 408 || answer.status === 429 || answer.status >= 500;
      if (transient) return waiting();
      await manager.settleOutbox(id, 'sent');
      return answer;
    },

    async markVisited(caseId) {
      if (!manager.online.value) return { ok: true, status: 204, data: undefined };
      const result = track(await network.markVisited(caseId));
      return result.ok || result.status !== 0 ? result : { ok: true, status: 204, data: undefined };
    },

    markGroupRead: async (groupId) => track(await network.markGroupRead(groupId)),

    async loadMe() {
      const me = await network.loadMe();
      if (me) {
        if (copy()) await manager.store.setMeta('me', me);
        return me.account.id;
      }

      if (!copy() || !manager.readable.value) return null;
      const stored = await manager.store.getMeta<Me>('me');
      if (!stored) return null;
      network.seedMe(stored);
      return stored.account.id;
    },

    async loadHome(accountId) {
      await network.loadHome(accountId);
      const snapshot = network.homeSnapshot();
      if (snapshot) {
        if (copy()) await manager.store.setMetaMany({ groups: snapshot.groups, counts: snapshot.counts });
        return;
      }

      if (!copy() || !manager.readable.value) return;
      const groups = await manager.store.getMeta<GroupSummary[]>('groups');
      const counts = await manager.store.getMeta<Counts>('counts');
      if (groups) network.seedHome(accountId, groups, counts ?? { newCases: 0, newComments: 0 });
    },

    refreshCounts,

    pendingComments: (caseId) => manager.outboxFor(caseId),
    isPending: (commentId) => pending.has(commentId),
    discardPending: async (commentId) => {
      pending.delete(commentId);
      await manager.discardOutbox(commentId);
    },
  };
}
