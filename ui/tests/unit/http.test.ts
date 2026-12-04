import { afterEach, describe, expect, it, vi } from 'vitest';
import { onTermsRequired, request } from '../../src/api/http';

function respond(status: number, body?: unknown, contentType = 'application/json') {
  const init: ResponseInit = { status, headers: body === undefined ? {} : { 'Content-Type': contentType } };
  const text = body === undefined ? null : typeof body === 'string' ? body : JSON.stringify(body);
  return vi.fn().mockResolvedValue(new Response(text, init));
}

afterEach(() => {
  vi.unstubAllGlobals();
  onTermsRequired(null);
});

describe('request', () => {
  it('request_Success_ReturnsOkWithData', async () => {
    vi.stubGlobal('fetch', respond(200, { open: true }));

    const result = await request<{ open: boolean }>('GET', '/api/registration');

    expect(result).toEqual({ ok: true, status: 200, data: { open: true } });
  });

  it('request_NoContent_ReturnsOkWithoutData', async () => {
    vi.stubGlobal('fetch', respond(204));

    const result = await request('POST', '/api/account/logout');

    expect(result).toEqual({ ok: true, status: 204, data: undefined });
  });

  it('request_Body_SameOriginJsonWithCredentials', async () => {
    const fetch = respond(202);
    vi.stubGlobal('fetch', fetch);

    await request('POST', '/api/account/confirm-email/resend', { email: 'anna@example.com' });

    expect(fetch).toHaveBeenCalledWith('/api/account/confirm-email/resend', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { Accept: 'application/json, application/problem+json', 'Content-Type': 'application/json' },
      body: '{"email":"anna@example.com"}',
    });
  });

  it('request_ProblemDetailsWithCode_ReturnsStatusAndCodeButNotTheText', async () => {
    vi.stubGlobal('fetch', respond(401, {
      type: 'https://tools.ietf.org/html/rfc9110#section-15.5.2', title: 'Unauthorized', status: 401,
      detail: 'Email or password is wrong.', code: 'Account.InvalidCredentials',
    }, 'application/problem+json'));

    const result = await request('POST', '/api/account/login', {});

    expect(result).toEqual({ ok: false, status: 401, code: 'Account.InvalidCredentials', errors: {} });
  });

  it('request_ValidationProblem_ReturnsFieldErrors', async () => {
    vi.stubGlobal('fetch', respond(400, {
      title: 'One or more validation errors occurred.', status: 400, code: 'Account.WeakPassword',
      errors: { Password: ['Passwords must have at least one digit (\'0\'-\'9\').', 'Passwords must be at least 10 characters.'] },
    }, 'application/problem+json'));

    const result = await request('POST', '/api/account/register', {});

    expect(result).toEqual({
      ok: false,
      status: 400,
      code: 'Account.WeakPassword',
      errors: { Password: ['Passwords must have at least one digit (\'0\'-\'9\').', 'Passwords must be at least 10 characters.'] },
    });
  });

  it('request_ProblemWithOwnMembers_ReturnsThemAsExtensions', async () => {
    vi.stubGlobal('fetch', respond(403, {
      title: 'Forbidden', status: 403, code: 'Account.PasswordChangeRequired', traceId: 't',
      userId: 'u-1', proof: 'p-1', passwordRules: [{ rule: 'length', min: 10 }],
    }, 'application/problem+json'));

    const result = await request('POST', '/api/account/login', {});

    expect(result).toEqual({
      ok: false, status: 403, code: 'Account.PasswordChangeRequired', errors: {},
      extensions: { userId: 'u-1', proof: 'p-1', passwordRules: [{ rule: 'length', min: 10 }] },
    });
  });

  it('request_TermsRequired_TellsTheListener', async () => {
    const listener = vi.fn();
    onTermsRequired(listener);
    vi.stubGlobal('fetch', respond(403, { status: 403, code: 'Account.TermsRequired' }, 'application/problem+json'));

    await request('GET', '/api/groups/');

    expect(listener).toHaveBeenCalledOnce();
  });

  it('request_OtherForbidden_ListenerNotTold', async () => {
    const listener = vi.fn();
    onTermsRequired(listener);
    vi.stubGlobal('fetch', respond(403, { status: 403, code: 'Authorization.Forbidden' }, 'application/problem+json'));

    await request('GET', '/api/groups/');

    expect(listener).not.toHaveBeenCalled();
  });

  it('request_PlainUnauthorized_ReturnsNoCode', async () => {
    vi.stubGlobal('fetch', respond(401, { title: 'Unauthorized', status: 401 }, 'application/problem+json'));

    const result = await request('GET', '/api/account/me');

    expect(result).toEqual({ ok: false, status: 401, code: null, errors: {} });
  });

  it('request_TooManyRequests_Returns429WithoutCode', async () => {
    vi.stubGlobal('fetch', respond(429, { title: 'Too Many Requests', status: 429 }, 'application/problem+json'));

    const result = await request('POST', '/api/account/login', {});

    expect(result).toEqual({ ok: false, status: 429, code: null, errors: {} });
  });

  it('request_NetworkError_ReturnsStatusZero', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));

    const result = await request('GET', '/api/account/me');

    expect(result).toEqual({ ok: false, status: 0, code: null, errors: {} });
  });

  it('request_HtmlErrorPage_ReturnsStatusWithoutCode', async () => {
    vi.stubGlobal('fetch', respond(502, '<html>Bad gateway</html>', 'text/html'));

    const result = await request('GET', '/api/account/me');

    expect(result).toEqual({ ok: false, status: 502, code: null, errors: {} });
  });

  it.each(['https://evil.example.com/api/account/login', '/account/login', '//evil.example.com/api/x'])(
    'request_NotAnApiPath_Throws (%s)',
    async (path) => {
      vi.stubGlobal('fetch', respond(204));

      await expect(request('POST', path)).rejects.toThrow('API paths start with /api/');
    },
  );
});
