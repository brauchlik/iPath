import type { ApiFailure } from '../api/http';
import type { StorageCheckResult } from '../api/storage';
import { failText } from './failText';

type Translate = (key: string, named?: Record<string, unknown>) => string;
type Exists = (key: string, locale?: string) => boolean;

// Texts of the storage page. Types and their fields are rendered from the server's list, so a later type needs only new keys in the
// language files (admin.storage.type.<Type>, admin.storage.field.<Type>.<field>, admin.storage.fieldHint.<Type>.<field>); for a type or a
// field without a text the raw name is shown. Those keys are built here on purpose; every other key is written out.
// A text of the language files for a built key, or the fallback when there is none.
const lookup = (t: Translate, te: Exists, key: string, fallback: string) => (te(key, 'en') ? t(key) : fallback);
const join = (...parts: string[]) => parts.join('.');

export const typeText = (t: Translate, te: Exists, type: string) => lookup(t, te, join('admin.storage.type', type), type);

export const fieldText = (t: Translate, te: Exists, type: string, field: string) => lookup(t, te, join('admin.storage.field', type, field), field);

export const fieldHintText = (t: Translate, te: Exists, type: string, field: string) => lookup(t, te, join('admin.storage.fieldHint', type, field), '');

export const secretLabelText = (t: Translate, te: Exists, type: string) => lookup(t, te, join('admin.storage.secretLabel', type), t('admin.storage.secretLabelDefault'));

export const secretHintText = (t: Translate, te: Exists, type: string) => lookup(t, te, join('admin.storage.secretHint', type), '');

const statusKeys: Readonly<Record<string, string>> = {
  ready: 'admin.storage.statusReady',
  SecretUnreadable: 'admin.storage.statusSecretUnreadable',
  SecretMissing: 'admin.storage.statusSecretMissing',
  TypeUnknown: 'admin.storage.statusTypeUnknown',
};

export const statusText = (t: Translate, status: string) => (statusKeys[status] ? t(statusKeys[status]) : status);

const reasonKeys: Readonly<Record<string, string>> = {
  Ok: 'admin.storage.reason.Ok',
  WriteFailed: 'admin.storage.reason.WriteFailed',
  ReadMismatch: 'admin.storage.reason.ReadMismatch',
  KeyInvalid: 'admin.storage.reason.KeyInvalid',
  DelegationMissing: 'admin.storage.reason.DelegationMissing',
  FolderNotFound: 'admin.storage.reason.FolderNotFound',
  FolderNotWritable: 'admin.storage.reason.FolderNotWritable',
  Unavailable: 'admin.storage.reason.Unavailable',
  SecretUnreadable: 'admin.storage.reason.SecretUnreadable',
  TypeUnknown: 'admin.storage.reason.TypeUnknown',
  Failed: 'admin.storage.reason.Failed',
};

// The known reasons have a text of their own; any other reason shows the server's message (or the code).
export function checkText(t: Translate, result: StorageCheckResult): string {
  const key = reasonKeys[result.reason];
  const text = key ? t(key) : (result.message ?? result.reason);
  const base = result.ok ? t('admin.storage.checkPassed') : t('admin.storage.checkFailed', { reason: text });
  return base;
}

const errorKeys: Readonly<Record<string, string>> = {
  'Storage.IsDefault': 'admin.storage.errorIsDefault',
  'Storage.FromConfiguration': 'admin.storage.errorFromConfiguration',
  'Storage.NotFound': 'admin.storage.errorNotFound',
  'Conflict.Concurrency': 'error.Conflict.Concurrency',
};

export const isConflict = (failure: ApiFailure) => failure.code === 'Conflict.Concurrency';

export function problemText(t: Translate, failure: ApiFailure): string {
  if (failure.code === 'Storage.InUse') {
    const counts = failure.extensions ?? {};
    return t('admin.storage.errorInUse', { blobs: Number(counts.blobs ?? 0), communities: Number(counts.communities ?? 0) });
  }

  const key = errorKeys[failure.code ?? ''];
  return key ? t(key) : failText(t, failure);
}
