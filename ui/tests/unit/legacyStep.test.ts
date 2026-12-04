import { afterEach, describe, expect, it } from 'vitest';
import {
  currentLegacyStep, endLegacyStep, legacyStepFrom, startLegacyStep, takeSignInNotice,
} from '../../src/account/legacyStep';
import type { ApiFailure } from '../../src/api/http';

const failure = (extensions?: Record<string, unknown>): ApiFailure => ({
  ok: false, status: 403, code: 'Account.PasswordChangeRequired', errors: {}, extensions,
});

afterEach(() => {
  endLegacyStep();
  takeSignInNotice();
});

describe('legacyStepFrom', () => {
  it('legacyStepFrom_FullAnswer_StepWithTheTypedAccount', () => {
    const step = legacyStepFrom(
      failure({ userId: 'u-1', proof: 'p-1', passwordRules: [{ rule: 'length', min: 10 }] }),
      'old.name@old-host.example',
      true,
    );

    expect(step).toEqual({
      userId: 'u-1', proof: 'p-1', rules: [{ rule: 'length', min: 10 }], account: 'old.name@old-host.example', rememberMe: true,
      reason: 'LegacyPassword',
    });
  });

  it('legacyStepFrom_ResetByAnAdministrator_ReasonPasswordReset', () => {
    const step = legacyStepFrom(failure({ userId: 'u', proof: 'p', passwordRules: [], reason: 'PasswordReset' }), 'name', false);

    expect(step?.reason).toBe('PasswordReset');
  });

  it.each([
    [undefined],
    [{ proof: 'p', passwordRules: [] }],
    [{ userId: 'u', passwordRules: [] }],
    [{ userId: 'u', proof: '', passwordRules: [] }],
    [{ userId: 'u', proof: 'p' }],
  ])('legacyStepFrom_Incomplete_%j_Null', (extensions) => {
    expect(legacyStepFrom(failure(extensions), 'a', false)).toBeNull();
  });
});

describe('the step in memory', () => {
  it('endLegacyStep_WithNotice_StepGoneNoticeShownOnce', () => {
    startLegacyStep({ userId: 'u', proof: 'p', rules: [], account: 'a', rememberMe: false, reason: 'LegacyPassword' });

    endLegacyStep('account.legacy.expired');

    expect(currentLegacyStep()).toBeNull();
    expect(takeSignInNotice()).toBe('account.legacy.expired');
    expect(takeSignInNotice()).toBeNull();
  });
});
