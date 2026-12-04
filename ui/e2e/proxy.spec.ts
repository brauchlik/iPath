import { expect, test } from '@playwright/test';
import { seededAdmin } from './helpers';
import { e2e } from './ports.mjs';

// B1's proxy experiment as a test: the browser talks to the Api only through Vite's /api proxy, with its own Origin.
test('proxy: login through Vite, /me 200, logout, /me 401', async ({ page }) => {
  const admin = seededAdmin();
  await page.goto('/');

  const statuses = await page.evaluate(async ({ email, password }) => {
    const post = (path: string, body?: unknown) =>
      fetch(path, {
        method: 'POST',
        credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
    const login = (await post('/api/account/login', { identifier: email, password, rememberMe: false })).status;
    const me = await fetch('/api/account/me');
    const meBody = me.ok ? ((await me.json()) as { account: { email: string } }) : null;
    const logout = (await post('/api/account/logout')).status;
    const meAfter = (await fetch('/api/account/me')).status;
    return { login, me: me.status, meEmail: meBody?.account.email, logout, meAfter, cookieVisible: document.cookie.includes('iPath') };
  }, admin);

  expect(statuses).toEqual({ login: 204, me: 200, meEmail: admin.email, logout: 204, meAfter: 401, cookieVisible: false });
});

test('proxy: the session cookie is HttpOnly, Secure, SameSite=Lax and host-only', async ({ page, context }) => {
  const admin = seededAdmin();
  await page.goto('/');
  await page.evaluate(async ({ email, password }) => {
    await fetch('/api/account/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ identifier: email, password, rememberMe: false }),
    });
  }, admin);

  const cookie = (await context.cookies()).find((c) => c.name.startsWith('__Host-'));
  expect(cookie).toMatchObject({ httpOnly: true, secure: true, sameSite: 'Lax', path: '/', domain: 'localhost' });
});

test('proxy: a foreign Origin is refused through the proxy', async ({ request }) => {
  const admin = seededAdmin();

  const response = await request.post(`${e2e.uiUrl}/api/account/login`, {
    headers: { Origin: `http://evil.localhost:${e2e.uiPort}` },
    data: { identifier: admin.email, password: admin.password, rememberMe: false },
  });

  expect(response.status()).toBe(403);
  expect((await response.json()).code).toBe('Request.CrossOrigin');
});
