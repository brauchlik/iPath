import { describe, expect, it } from 'vitest';
import { devErrorKey } from '../../src/dev/devErrors';
import en from '../../src/locales/en.json';

describe('devErrorKey', () => {
  it.each([
    [403, 'Authorization.Forbidden', 'admin', 'dev.refused.admin'],
    [403, null, 'developer', 'dev.refused.developer'],
    [401, null, 'admin', 'dev.refused.signedOut'],
    [409, 'Account.LastAdmin', 'admin', 'dev.error.Account.LastAdmin'],
    [409, 'Application.ApplicantBanned', 'admin', 'dev.error.Application.ApplicantBanned'],
    [403, 'Account.LockedByAdmin', 'admin', 'error.Account.LockedByAdmin'],
    [429, null, 'admin', 'common.error.tooManyRequests'],
    [0, null, 'developer', 'common.error.network'],
    [409, 'Something.Unknown', 'admin', 'common.error.generic'],
    [403, 'Authorization.Forbidden', 'developerAndAdmin', 'dev.refused.developerAndAdmin'],
    [409, 'LegacyImport.NotConfigured', 'developerAndAdmin', 'dev.error.LegacyImport.NotConfigured'],
    [409, 'LegacyImport.HomeCommunityNotDecided', 'developerAndAdmin', 'dev.error.LegacyImport.HomeCommunityNotDecided'],
    [409, 'LegacyImport.CommandLineRunUnfinished', 'developerAndAdmin', 'dev.error.LegacyImport.CommandLineRunUnfinished'],
    [409, 'Group.UserCannotAct', 'admin', 'dev.error.Group.UserCannotAct'],
  ] as const)('devErrorKey_%s_%s_Returns%s', (status, code, needs, key) => {
    expect(devErrorKey({ status, code }, needs)).toBe(key);
    expect(Object.keys(en)).toContain(key);
  });
});
