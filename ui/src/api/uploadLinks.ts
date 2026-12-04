import { request } from './http';

// UPLINK1 (api-for-ui.md §7w). A case's upload link for the slide converter. The ticket (and the address that holds it) comes back in the body of the
// create call and nowhere else; the caller keeps it in a component's state and drops it when the dialog closes.
export interface UploadLinkPerson {
  id: string;
  displayName: string | null;
}

export interface UploadLinkRow {
  id: string;
  displayPrefix: string;
  createdOn: string;
  expiresOn: string;
  lastUsedOn: string | null;
  createdBy: UploadLinkPerson;
  mine: boolean;
}

export interface CreatedUploadLink {
  id: string;
  ticket: string;
  url: string;
  expiresOn: string;
}

export const createUploadLink = (caseId: string) => request<CreatedUploadLink>('POST', `/api/cases/${caseId}/upload-links`);

export const listUploadLinks = (caseId: string) => request<UploadLinkRow[]>('GET', `/api/cases/${caseId}/upload-links`);

export const revokeUploadLink = (caseId: string, linkId: string) => request<void>('DELETE', `/api/cases/${caseId}/upload-links/${linkId}`);
