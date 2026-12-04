import { getCase, getCases, markGroupRead, postComment, recordCaseVisit } from '@ui/api/content';
import type { ApiResult } from '@ui/api/http';
import type { CaseDetails, CasePage } from '@ui/api/types';
import { useGroups } from '@ui/content/useGroups';

// The one layer between the screens and the server. Network-only today (M2); M3 puts the encrypted local database under it (answers from the
// phone at once, a refresh in the background, an outbox for comments) without a screen changing. Screens, and the shared components that
// take a `loader` or `post` prop, call these functions and never the API client directly.
export interface DataLayer {
  cases: (groupId: string | null, query: URLSearchParams) => Promise<ApiResult<CasePage>>;
  caseDetails: (caseId: string) => Promise<ApiResult<CaseDetails>>;
  postComment: typeof postComment;
  markVisited: (caseId: string) => Promise<ApiResult<void>>;
  markGroupRead: (groupId: string) => Promise<ApiResult<{ count: number }>>;
  // Groups with their unread numbers, and the two badges.
  loadHome: (accountId: string) => Promise<void>;
  refreshCounts: () => Promise<void>;
}

export const networkData: DataLayer = {
  cases: getCases,
  caseDetails: getCase,
  postComment,
  markVisited: recordCaseVisit,
  markGroupRead,
  loadHome: (accountId) => useGroups().ensure(accountId, { reload: true }),
  refreshCounts: () => useGroups().refreshCounts(),
};
