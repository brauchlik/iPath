import { afterEach, describe, expect, it, vi } from 'vitest';
import { ensureTwoFactor, finishStepUp, gateTwoFactor, stepUpState } from '../../src/account/stepUp';
import { request } from '../../src/api/http';

// ADMIN2FA2: the 2FA check made when a sensitive admin form opens (three states), and the late path (the typed body is sent again after a code).
const status = (enabled: boolean, verified: boolean) => ({ enabled, enabledOn: null, recoveryCodesLeft: 0, setupPending: false, verified, verifiedUntil: null });
const json = (code: number, body: unknown) => new Response(JSON.stringify(body), { status: code, headers: { 'Content-Type': 'application/json' } });
const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

afterEach(() => {
  vi.unstubAllGlobals();
  if (stepUpState.open) finishStepUp(false);
});

describe('gateTwoFactor', () => {
  it('gateTwoFactor_NotSetUp_AnswersSetupWithoutADialog', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json(200, status(false, false))));

    expect(await gateTwoFactor()).toBe('setup');
    expect(stepUpState.open).toBe(false);
  });

  it('gateTwoFactor_SetUpButNotVerified_OpensTheCodeDialogFirstAndOpensAfterSuccess', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json(200, status(true, false))));

    const gate = gateTwoFactor();
    await tick();
    expect(stepUpState).toMatchObject({ open: true, kind: 'verify' });
    finishStepUp(true);

    expect(await gate).toBe('open');
  });

  it('gateTwoFactor_SetUpButNotVerified_CancelKeepsTheFormClosed', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json(200, status(true, false))));

    const gate = gateTwoFactor();
    await tick();
    finishStepUp(false);

    expect(await gate).toBe('verify');
  });

  it('gateTwoFactor_Verified_OpensWithoutADialog', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json(200, status(true, true))));

    expect(await gateTwoFactor()).toBe('open');
    expect(stepUpState.open).toBe(false);
  });

  it('gateTwoFactor_StatusCallFails_LeavesItToTheServer', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json(500, {})));

    expect(await gateTwoFactor()).toBe('open');
  });
});

describe('ensureTwoFactor', () => {
  it('ensureTwoFactor_NotSetUp_ShowsTheSetupNoticeAndDoesNotOpen', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(json(200, status(false, false))));

    const open = ensureTwoFactor();
    await tick();
    expect(stepUpState).toMatchObject({ open: true, kind: 'setup' });
    finishStepUp(false);

    expect(await open).toBe(false);
  });
});

describe('late path', () => {
  it('request_StepUpRequiredOnSave_SendsTheSameBodyAgainAfterTheCode', async () => {
    const fetch = vi.fn()
      .mockResolvedValueOnce(json(403, { code: 'Admin.TwoFactorStepUpRequired' }))
      .mockResolvedValueOnce(json(200, { saved: true }));
    vi.stubGlobal('fetch', fetch);
    const body = { id: 'archive', secret: 'pasted-key-value' };

    const saving = request('PUT', '/api/admin/storage/profiles/archive', body);
    await tick();
    expect(stepUpState).toMatchObject({ open: true, kind: 'verify' });
    finishStepUp(true);
    const result = await saving;

    expect(result.ok).toBe(true);
    expect(fetch).toHaveBeenCalledTimes(2);
    expect(fetch.mock.calls[1]?.[1]).toMatchObject({ body: JSON.stringify(body) });
  });
});
