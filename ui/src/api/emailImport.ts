import type { Paged } from './admin';
import { request } from './http';

// EMAILIN1: Admin > System > Mail import (system admins only). The password is write-only: sent when typed, never read back; the page only learns
// whether one is saved, and since when. Saving and removing a mailbox are sensitive admin functions (request() handles the code dialog).
export type MailboxSecurity = 'Auto' | 'StartTls' | 'Tls';

export type MailboxAfterImport = 'Delete' | 'Move';

// What the last run did (kept by the server in memory: empty after a restart). lastResult: Ok, or a code (AuthenticationFailed, Unreachable, ...).
export interface MailboxRunStatus {
  lastRunOn: string | null;
  lastResult: string | null;
  lastMessages: number;
}

export interface Mailbox {
  id: string;
  name: string;
  host: string;
  port: number;
  security: MailboxSecurity;
  userName: string;
  passwordSet: boolean;
  passwordSetOn: string | null;
  passwordUnreadable: boolean;
  folder: string;
  quarantineFolder: string | null;
  afterImport: MailboxAfterImport;
  processedFolder: string | null;
  defaultGroupId: string;
  defaultGroupName: string | null;
  lookBackDays: number;
  publishDirectly: boolean;
  requireSenderCheck: boolean;
  maxAttachmentMb: number;
  maxAttachments: number;
  enabled: boolean;
  status: MailboxRunStatus | null;
}

export interface EmailImportGroupChoice {
  id: string;
  name: string;
  community: string;
}

export interface EmailImportSettings {
  mailboxes: Mailbox[];
  groups: EmailImportGroupChoice[];
  running: boolean;
  version: string;
}

// password: a text replaces, null keeps, clearPassword drops.
export interface MailboxForm {
  version: string;
  name: string;
  host: string;
  port: number | null;
  security: MailboxSecurity;
  userName: string;
  folder: string | null;
  quarantineFolder: string | null;
  afterImport: MailboxAfterImport;
  processedFolder: string | null;
  defaultGroupId: string | null;
  lookBackDays: number | null;
  publishDirectly: boolean;
  requireSenderCheck: boolean;
  maxAttachmentMb: number | null;
  maxAttachments: number | null;
  enabled: boolean;
  password: string | null;
  clearPassword: boolean;
}

export interface MailboxCheck {
  ok: boolean;
  code: string;
  messages: number | null;
}

export type EmailImportStatus = 'Retrying' | 'Published' | 'Draft' | 'UnknownSender' | 'SenderNotVerified' | 'Rejected' | 'Ignored' | 'Failed';

// Ids, codes and counts only: never a subject, a text or a file name.
export interface EmailImportLogRow {
  id: string;
  mailboxId: string;
  sender: string | null;
  status: EmailImportStatus;
  reason: string | null;
  caseId: string | null;
  files: number;
  filesSkipped: number;
  attempts: number;
  createdOn: string;
  processedOn: string | null;
}

export interface EmailImportLogCounts {
  all: number;
  byStatus: Record<string, number>;
}

export const getEmailImport = () => request<EmailImportSettings>('GET', '/api/admin/email-import');

export const saveMailbox = (id: string, form: MailboxForm) => request<EmailImportSettings>('PUT', `/api/admin/email-import/mailboxes/${encodeURIComponent(id)}`, form);

export const deleteMailbox = (id: string, version: string) =>
  request<EmailImportSettings>('DELETE', `/api/admin/email-import/mailboxes/${encodeURIComponent(id)}?version=${encodeURIComponent(version)}`);

export const checkMailbox = (id: string) => request<MailboxCheck>('POST', `/api/admin/email-import/mailboxes/${encodeURIComponent(id)}/check`);

export const fetchEmailImportNow = () => request<{ started: boolean }>('POST', '/api/admin/email-import/fetch');

export const searchEmailImportLog = (mailboxId: string | null, status: EmailImportStatus | null, page: number, pageSize: number) =>
  request<Paged<EmailImportLogRow>>('POST', '/api/admin/email-import/log/search', { mailboxId, status, page, pageSize });

export const countEmailImportLog = (mailboxId: string | null) => request<EmailImportLogCounts>('POST', '/api/admin/email-import/log/counts', { mailboxId });
