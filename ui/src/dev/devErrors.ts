import type { ApiFailure } from '../api/http';
import { errorMessageKey } from '../account/errorMessages';

// The refusals the developer tools can get, in our words. Listed literally so the key check sees every key.
const devErrorKeys: Readonly<Record<string, string>> = {
  'Account.LastAdmin': 'dev.error.Account.LastAdmin',
  'Account.NotFound': 'dev.error.Account.NotFound',
  'Account.UnknownRole': 'dev.error.Account.UnknownRole',
  'ErrorLog.NotFound': 'dev.errors.gone',
  'Application.NotFound': 'dev.error.Application.NotFound',
  'Application.ApplicantBanned': 'dev.error.Application.ApplicantBanned',
  'Application.ApplicantDisabled': 'dev.error.Application.ApplicantDisabled',
  'Application.ApplicantUnconfirmed': 'dev.error.Application.ApplicantUnconfirmed',
  'Application.ApplicantCannotAct': 'dev.error.Application.ApplicantCannotAct',
  'Community.NotFound': 'dev.error.Community.NotFound',
  'Group.NameRequired': 'dev.error.Group.NameRequired',
  'Group.NameLength': 'dev.error.Group.NameLength',
  'Group.NameTaken': 'dev.error.Group.NameTaken',
  'Group.NotFound': 'dev.error.Group.NotFound',
  'Group.MembersInherited': 'dev.error.Group.MembersInherited',
  'Group.UserBanned': 'dev.error.Group.UserBanned',
  'Group.UserDisabled': 'dev.error.Group.UserDisabled',
  'Group.UserUnconfirmed': 'dev.error.Group.UserUnconfirmed',
  'Group.UserCannotAct': 'dev.error.Group.UserCannotAct',
  'LegacyImport.NotConfigured': 'dev.error.LegacyImport.NotConfigured',
  'LegacyImport.GroupNotFound': 'dev.error.LegacyImport.GroupNotFound',
  'LegacyImport.HomeCommunityNotDecided': 'dev.error.LegacyImport.HomeCommunityNotDecided',
  'LegacyImport.AlreadyRunning': 'dev.error.LegacyImport.AlreadyRunning',
  'LegacyImport.CommandLineRunUnfinished': 'dev.error.LegacyImport.CommandLineRunUnfinished',
  'LegacyImport.RunNotFound': 'dev.error.LegacyImport.RunNotFound',
};

const forbiddenKeys = {
  admin: 'dev.refused.admin',
  developer: 'dev.refused.developer',
  developerAndAdmin: 'dev.refused.developerAndAdmin',
} as const;

// needs: the role a plain 403 is about in this section. Never the server's own text.
export function devErrorKey(failure: Pick<ApiFailure, 'status' | 'code'>, needs: keyof typeof forbiddenKeys): string {
  if (failure.code !== null && devErrorKeys[failure.code]) {
    return devErrorKeys[failure.code] as string;
  }

  if (failure.status === 401) {
    return 'dev.refused.signedOut';
  }

  if (failure.status === 403 && (failure.code === null || failure.code === 'Authorization.Forbidden')) {
    return forbiddenKeys[needs];
  }

  return errorMessageKey(failure);
}
