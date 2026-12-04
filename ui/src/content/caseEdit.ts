import type { CaseDetails, CaseFields } from '../api/types';

export interface CaseEditHead {
  title: string;
  subtitle: string;
  accessionNo: string;
}

export const editHeadOf = (details: Pick<CaseDetails, 'title' | 'subtitle' | 'accessionNo'>): CaseEditHead => ({
  title: details.title,
  subtitle: details.subtitle ?? '',
  accessionNo: details.accessionNo ?? '',
});

// An empty subtitle is sent as '' (clears it); null or absent would keep the stored one.
export const editHeadFields = (head: CaseEditHead): Pick<CaseFields, 'title' | 'subtitle' | 'accessionNo'> => ({
  title: head.title.trim() || null,
  subtitle: head.subtitle.trim(),
  accessionNo: head.accessionNo.trim() || null,
});
