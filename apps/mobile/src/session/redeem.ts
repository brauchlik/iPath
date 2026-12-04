// The one call the app makes before it has a token: POST /api/devices/pair. The token comes back in the body, once; it goes to secure
// storage and into memory, never into a URL, a log or an error text.
export interface PairedDevice {
  deviceId: string;
  token: string;
  displayName: string | null;
}

export type RedeemFailure = 'invalid' | 'limit' | 'rateLimited' | 'unreachable' | 'unavailable' | 'invalidAnswer';

export type RedeemResult = { ok: true; paired: PairedDevice } | { ok: false; failure: RedeemFailure };

export async function redeemCode(
  server: string,
  code: string,
  deviceName: string,
  fetcher: typeof fetch = (input, init) => fetch(input, init),
): Promise<RedeemResult> {
  let response: Response;
  try {
    response = await fetcher(`${server}/api/devices/pair`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'application/json, application/problem+json' },
      credentials: 'omit',
      redirect: 'error',
      body: JSON.stringify({ code, deviceName }),
    });
  } catch {
    return { ok: false, failure: 'unreachable' };
  }

  if (response.ok) {
    const body = (await response.json().catch(() => null)) as Partial<PairedDevice> | null;
    if (body && typeof body.token === 'string' && body.token !== '' && typeof body.deviceId === 'string') {
      return { ok: true, paired: { deviceId: body.deviceId, token: body.token, displayName: typeof body.displayName === 'string' ? body.displayName : null } };
    }

    return { ok: false, failure: 'invalidAnswer' };
  }

  if (response.status === 400) return { ok: false, failure: 'invalid' };
  if (response.status === 409) return { ok: false, failure: 'limit' };
  if (response.status === 429) return { ok: false, failure: 'rateLimited' };
  return { ok: false, failure: 'unavailable' };
}
