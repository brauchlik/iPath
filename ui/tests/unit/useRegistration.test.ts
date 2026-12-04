import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { ApiResult } from '../../src/api/http';
import type { RegistrationPage } from '../../src/api/types';

const { getRegistration } = vi.hoisted(() => ({ getRegistration: vi.fn<() => Promise<ApiResult<RegistrationPage>>>() }));
vi.mock('../../src/api/account', () => ({ getRegistration }));

const openPage: RegistrationPage = { open: true, id: null, slug: null, name: null, generalTerms: null, communityTerms: null };
const refused: ApiResult<RegistrationPage> = { ok: false, status: 429, code: null, errors: {} };

async function freshUseRegistration() {
  vi.resetModules();
  return (await import('../../src/account/useRegistration')).useRegistration;
}

describe('useRegistration', () => {
  beforeEach(() => getRegistration.mockReset());

  it('retryIfFailed_FirstLoadFailed_LoadsAgain', async () => {
    getRegistration.mockResolvedValueOnce(refused).mockResolvedValueOnce({ ok: true, status: 200, data: openPage });
    const useRegistration = await freshUseRegistration();
    const registration = useRegistration();
    await registration.ready();
    expect(registration.failed.value).toBe(true);

    await registration.retryIfFailed();

    expect(registration.failed.value).toBe(false);
    expect(registration.page.value).toEqual(openPage);
    expect(getRegistration).toHaveBeenCalledTimes(2);
  });

  it('retryIfFailed_FirstLoadWorked_DoesNotAskAgain', async () => {
    getRegistration.mockResolvedValue({ ok: true, status: 200, data: openPage });
    const useRegistration = await freshUseRegistration();
    const registration = useRegistration();
    await registration.ready();

    await registration.retryIfFailed();

    expect(getRegistration).toHaveBeenCalledTimes(1);
  });
});
