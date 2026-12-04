import type { GroupSummary, Me } from '@ui/api/types';
import { getCase, getCases, markGroupRead, postComment, recordCaseVisit } from '@ui/api/content';
import { useGroups } from '@ui/content/useGroups';
import { useSession } from '@ui/session/useSession';
import type { NetworkData } from './offlineData';

// The shared API client and the shared session and group state, as the offline layer needs them.
export const networkAdapter: NetworkData = {
  cases: getCases,
  caseDetails: getCase,
  post: postComment,
  markVisited: recordCaseVisit,
  markGroupRead,
  async loadMe() {
    const session = useSession();
    await session.refresh();
    return session.me.value ? (JSON.parse(JSON.stringify(session.me.value)) as Me) : null;
  },
  loadHome: (accountId) => useGroups().ensure(accountId, { reload: true }),
  refreshCounts: () => useGroups().refreshCounts(),
  seedMe: (me) => useSession().seed(me),
  seedHome: (accountId, groups, counts) => useGroups().seed(accountId, groups, counts),
  homeSnapshot() {
    const state = useGroups();
    if (state.failed.value || state.groups.value === null) return null;
    return { groups: JSON.parse(JSON.stringify(state.groups.value)) as GroupSummary[], counts: { ...state.counts.value } };
  },
};
