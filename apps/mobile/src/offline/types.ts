import type { CaseDetails, ViewRegion } from '@ui/api/types';

// The sync answer's case: the case page's answer without the parts a phone cannot use (comment forms, value sets, writable types; docs/api-for-ui.md 7n).
export type SyncCase = Omit<CaseDetails, 'commentForms' | 'valueSets' | 'writableCommentTypes' | 'commentMorphology'> &
  Partial<Pick<CaseDetails, 'commentForms' | 'valueSets' | 'writableCommentTypes' | 'commentMorphology'>>;

export interface SyncRequest {
  position?: string;
  cursor?: string;
  limit?: number;
  visibleHash?: string;
  viewed?: string[];
  ids?: string[];
}

export interface SyncVisible {
  hash: string;
  ids: string[] | null;
}

export interface SyncResponse {
  serverTime: string;
  position: string | null;
  cursor: string | null;
  cases: SyncCase[];
  visible: SyncVisible | null;
  gone: string[];
}

// What is kept of a case: the answer (comments inside) and the numbers the lists and the cache rules read.
export interface StoredCase {
  id: string;
  details: CaseDetails;
  fetchedOn: string;
  openedOn: string | null;
  isNew: boolean;
  newComments: number;
}

export type OutboxStatus = 'waiting' | 'failed';

export interface OutboxItem {
  id: string;
  caseId: string;
  text: string;
  documentId: string | null;
  commentType: string | null;
  // VIEW1-APP: the area of a slide the comment saves, with the small picture of it when the canvas could be read. Null or missing: a plain comment
  // (rows written before schema version 2 have none).
  viewRegion?: ViewRegion | null;
  // A row read without its picture (the settings list, review M4): whether it has a view, so the list can say so without the picture crossing the bridge.
  hasView?: boolean;
  createdOn: string;
  status: OutboxStatus;
  error: string | null;
  attempts: number;
}

export interface StoredImage {
  path: string;
  caseId: string;
  kind: 'preview' | 'full';
  file: string;
  size: number;
  storedOn: string;
  usedOn: string;
}
