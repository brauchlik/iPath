import type { GridRequest, Paged } from './admin';
import { periodRange } from './system';
import { request } from './http';

// E1 (mockup 19, Sending and Settings). System admins only. The password is write-only: it is sent when typed, never read back; the page
// only learns whether one is set, and since when.
export type MailSecurity = 'Auto' | 'None' | 'StartTls' | 'Tls';

export type MailSource = 'None' | 'Settings' | 'Configuration';

// SETSRC1: what the sender really uses, from the server's own decision. The password is only "set" or not.
export interface MailEffective {
  source: MailSource;
  host: string | null;
  port: number | null;
  security: MailSecurity | null;
  userName: string | null;
  fromAddress: string | null;
  fromName: string | null;
  replyTo: string | null;
  passwordSet: boolean;
}

export interface MailSettings {
  host: string | null;
  port: number | null;
  security: MailSecurity | null;
  userName: string | null;
  fromAddress: string | null;
  fromName: string | null;
  replyTo: string | null;
  passwordSet: boolean;
  passwordSetOn: string | null;
  // The key ring that protected the password is gone: it has to be entered again.
  passwordUnreadable: boolean;
  source: MailSource;
  // In force now (from the sender's own resolver), and what the server configuration alone would use (null: it holds none).
  effective: MailEffective;
  serverConfiguration: MailEffective | null;
  sendingPaused: boolean;
  sendingPausedOn: string | null;
  sendingPausedBy: string | null;
  version: string;
}

// The form's fields; password: a text replaces, null keeps, clearPassword drops.
export interface MailSettingsForm {
  version: string;
  host: string | null;
  port: number | null;
  security: MailSecurity | null;
  userName: string | null;
  fromAddress: string | null;
  fromName: string | null;
  replyTo: string | null;
  password: string | null;
  clearPassword: boolean;
}

export const getMailSettings = () => request<MailSettings>('GET', '/api/admin/mail/settings');

export const saveMailSettings = (form: MailSettingsForm) => request<MailSettings>('PUT', '/api/admin/mail/settings', form);

export const pauseMailSending = () => request<null>('POST', '/api/admin/mail/pause');

export const resumeMailSending = () => request<null>('POST', '/api/admin/mail/resume');

export const sendMailNow = () => request<{ queued: number }>('POST', '/api/admin/mail/send-now');

export interface MailSendingStatus {
  source: MailSource;
  paused: boolean;
  pausedOn: string | null;
  pausedBy: string | null;
  lastSentOn: string | null;
  queued: number;
  failedToday: number;
  suspendedAlerts: number;
}

export const getMailSendingStatus = () => request<MailSendingStatus>('GET', '/api/admin/mail/status');

export type MailLogState = 'Queued' | 'Sent' | 'Failed';

export interface MailLogRow {
  id: string;
  createdOn: string;
  finishedOn: string | null;
  type: string;
  recipient: string;
  userId: string | null;
  userName: string | null;
  state: MailLogState;
  attempts: number;
  details: string | null;
}

export interface MailLogCounts {
  all: number;
  queued: number;
  sent: number;
  failed: number;
}

export const searchMailLog = (r: GridRequest) =>
  request<Paged<MailLogRow>>('POST', '/api/admin/mail/log/search', {
    search: r.search || null,
    state: r.filter && r.filter !== 'all' ? r.filter : null,
    ...periodRange(r.extra),
    page: r.page,
    pageSize: r.pageSize,
  });

export const countMailLog = (r: Pick<GridRequest, 'search' | 'extra'>) =>
  request<MailLogCounts>('POST', '/api/admin/mail/log/counts', { search: r.search || null, ...periodRange(r.extra) });

export interface SuspendedAlertUser {
  userId: string;
  userName: string | null;
  address: string | null;
  since: string;
}

export const listSuspendedAlerts = (page = 1, pageSize = 50) =>
  request<Paged<SuspendedAlertUser>>('GET', `/api/admin/mail/suspended?page=${page}&pageSize=${pageSize}`);

export const restoreAlerts = (userId: string) => request<null>('POST', `/api/admin/mail/suspended/${userId}/restore`);

// The recipient is the signed-in admin's own address; the request names none.
export const sendAdminTestMail = (message: string | null) => request<{ sentTo: string; milliseconds: number }>('POST', '/api/admin/mail/test', { message });
