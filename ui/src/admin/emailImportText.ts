import type { ApiFailure } from '../api/http';
import { failText } from './failText';

type Translate = (key: string, named?: Record<string, unknown>) => string;

const errorKeys: Readonly<Record<string, string>> = {
  'Mailbox.IdInvalid': 'admin.mailimport.error.id',
  'Mailbox.TooMany': 'admin.mailimport.error.tooMany',
  'Mailbox.Name': 'admin.mailimport.error.name',
  'Mailbox.Host': 'admin.mailimport.error.host',
  'Mailbox.Port': 'admin.mailimport.error.port',
  'Mailbox.Security': 'admin.mailimport.error.security',
  'Mailbox.UserName': 'admin.mailimport.error.userName',
  'Mailbox.Folder': 'admin.mailimport.error.folder',
  'Mailbox.AfterImport': 'admin.mailimport.error.afterImport',
  'Mailbox.ProcessedFolderRequired': 'admin.mailimport.error.processedFolder',
  'Mailbox.Group': 'admin.mailimport.error.group',
  'Mailbox.GroupNotFound': 'admin.mailimport.error.group',
  'Mailbox.LookBack': 'admin.mailimport.error.lookBack',
  'Mailbox.MaxAttachmentMb': 'admin.mailimport.error.maxMb',
  'Mailbox.MaxAttachments': 'admin.mailimport.error.maxFiles',
  'Mailbox.Password': 'admin.mailimport.error.password',
  'Mailbox.PasswordBoth': 'admin.mailimport.error.password',
  'Mailbox.PasswordRequired': 'admin.mailimport.error.passwordRequired',
  'Mailbox.NotFound': 'admin.mailimport.error.notFound',
  'Mailbox.Busy': 'admin.mailimport.error.busy',
  'Conflict.Concurrency': 'error.Conflict.Concurrency',
};

export const problemText = (t: Translate, failure: ApiFailure) => {
  const key = errorKeys[failure.code ?? ''];
  return key ? t(key) : failText(t, failure);
};

export const isStale = (failure: ApiFailure) => failure.code === 'Conflict.Concurrency';

const checkKeys: Readonly<Record<string, string>> = {
  Ok: 'admin.mailimport.check.Ok',
  Unreachable: 'admin.mailimport.check.Unreachable',
  CertificateNotTrusted: 'admin.mailimport.check.CertificateNotTrusted',
  AuthenticationFailed: 'admin.mailimport.check.AuthenticationFailed',
  FolderNotFound: 'admin.mailimport.check.FolderNotFound',
  Timeout: 'admin.mailimport.check.Timeout',
  NoPassword: 'admin.mailimport.check.NoPassword',
  SecretUnreadable: 'admin.mailimport.check.SecretUnreadable',
  Failed: 'admin.mailimport.check.Failed',
};

export const checkText = (t: Translate, code: string, messages: number | null) =>
  checkKeys[code] ? t(checkKeys[code], { n: messages ?? 0 }) : code;

const statusKeys: Readonly<Record<string, string>> = {
  Retrying: 'admin.mailimport.status.Retrying',
  Published: 'admin.mailimport.status.Published',
  Draft: 'admin.mailimport.status.Draft',
  UnknownSender: 'admin.mailimport.status.UnknownSender',
  SenderNotVerified: 'admin.mailimport.status.SenderNotVerified',
  Rejected: 'admin.mailimport.status.Rejected',
  Ignored: 'admin.mailimport.status.Ignored',
  Failed: 'admin.mailimport.status.Failed',
};

export const statusText = (t: Translate, status: string) => (statusKeys[status] ? t(statusKeys[status]) : status);

// The last run of a mailbox: "Ok" or the code of what went wrong (the same codes as the check).
export const runText = (t: Translate, result: string | null) => (result === null ? '' : result === 'Ok' ? t('admin.mailimport.runOk') : checkText(t, result, null));
