import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import type { APIRequestContext, Page, Route } from '@playwright/test';
import { dziZip } from '../../../../ui/e2e/slides';

// @playwright/test is CommonJS and this folder is ES modules (Node runs the specs natively): named imports do not work, so it is required.
const { test, expect, request: apiRequest } = createRequire(import.meta.url)('@playwright/test') as typeof import('@playwright/test');

// MOB7B: the app against the REAL Api (not the stand-in of the other specs): the answers, the addresses and the pictures are what the server produces.
//
// The deployment is modelled as follows. The Api runs on a local port and builds every address it hands out from App:PublicBaseUrl, a made-up https host (run-api.mjs;
// IPATH_REAL_PUBLIC, with or without the trailing slash: `npm run e2e:real` and `npm run e2e:real:noslash`). The app is paired with THAT host, as on the phone, and
// the page's requests to it are routed to the Api (Playwright's page.route with route.fetch: the real server answers, headers, status and bytes untouched; only the
// address differs from where the Api listens, as it would behind the deployment's proxy). The live stream is not routed (it never ends; the app backs off).
// NOT modelled: the proxy itself, TLS, and CORS. While a page is routed, Playwright answers every CORS preflight itself (permissively), so the browser tests here cannot see the
// real Api's CORS policy; the last test of this file asks the Api over plain HTTP instead (preflight and GET as the WebView's origin) and records the real answers.
// The same values as e2e/real/ports.mjs (a plain node script that a spec cannot import with types).
const real = { apiUrl: `http://127.0.0.1:${process.env.IPATH_REAL_API_PORT ?? '5791'}` };
const publicBase = process.env.IPATH_REAL_PUBLIC ?? 'https://ipath-public.test/';
const publicOrigin = new URL(publicBase).origin;
const hasSlash = publicBase.endsWith('/');

interface Seen {
  method: string;
  path: string;
  status: number;
  authorization: boolean;
}

// `refuse`: paths the public host answers with this status instead of the Api (a proxy that says no).
async function routePublicHost(page: Page, seen: Seen[], bodies: Map<string, string>, refuse?: { match: RegExp; status: number }): Promise<void> {
  const handle = async (route: Route) => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.pathname.endsWith('/stream')) return route.abort();
    if (refuse?.match.test(url.pathname)) {
      seen.push({ method: request.method(), path: url.pathname, status: refuse.status, authorization: true });
      return route.fulfill({ status: refuse.status, headers: { 'access-control-allow-origin': '*' }, body: 'no' });
    }

    const response = await route.fetch({ url: `${real.apiUrl}${url.pathname}${url.search}` });
    seen.push({ method: request.method(), path: url.pathname, status: response.status(), authorization: (await request.allHeaders()).authorization?.startsWith('Bearer ') === true });
    if (/^\/api\/(cases\/[0-9a-f-]{36}|sync)$/.test(url.pathname)) bodies.set(`${request.method()} ${url.pathname}`, `${bodies.get(`${request.method()} ${url.pathname}`) ?? ''}\n${await response.text()}`);
    return route.fulfill({ response });
  };
  await page.route(`${publicOrigin}/**`, handle);
}

// The seeded admin's login comes from the file seed-dev reads (development settings, made-up values).
const seed = (JSON.parse(readFileSync(fileURLToPath(new URL('../../../../src/iPath.Api/appsettings.Development.json', import.meta.url)), 'utf8')) as { Seed: { Admin: { UserName: string; Password: string } } }).Seed.Admin;

// The admin of seed-dev, on the Api's own address with the public origin (the Api's origin check for state-changing calls).
async function signedInAdmin(): Promise<APIRequestContext> {
  const context = await apiRequest.newContext({ baseURL: real.apiUrl, extraHTTPHeaders: { Origin: publicOrigin } });
  const login = await context.post('/api/account/login', { data: { identifier: seed.UserName, password: seed.Password, rememberMe: false } });
  expect(login.status()).toBe(204);
  return context;
}

let admin: APIRequestContext;
let caseId: string;

test.beforeAll(async ({ browser }) => {
  admin = await signedInAdmin();
  const list = (await (await admin.get('/api/cases?take=50')).json()) as { items: { id: string; title: string }[] };
  caseId = list.items.find((c) => c.title.startsWith('Sample 1 '))!.id;
  // A slide next to the two generated pictures: a small .dzi.zip (tiles drawn and encoded by the browser).
  const page = await browser.newPage();
  const zip = await dziZip(page, 600, 400);
  await page.close();
  const uploaded = await admin.post(`/api/cases/${caseId}/images`, { multipart: { file: { name: 'slide.dzi.zip', mimeType: 'application/zip', buffer: zip } } });
  expect(uploaded.status()).toBe(201);
});

test.afterAll(async () => {
  await admin.dispose();
});

async function pairedApp(page: Page, typedServer: string): Promise<void> {
  const created = await admin.post('/api/devices/pairing-codes');
  expect(created.status()).toBe(200);
  const { code } = (await created.json()) as { code: string };
  await page.goto('/#/pair');
  await page.getByTestId('pair-server').fill(typedServer);
  await page.getByTestId('pair-code').fill(code);
  await page.getByTestId('pair-typed').click();
  await page.getByTestId('pair-confirm').click();
  await expect(page.getByTestId('pair-done')).toBeVisible();
  await page.getByTestId('pair-open').click();
  await expect(page.getByTestId('home-screen')).toBeVisible();
  await expect(page.getByTestId('updated-text')).toContainText('Updated');
}

async function removeDevices(): Promise<void> {
  const devices = (await (await admin.get('/api/devices')).json()) as { id: string }[];
  for (const device of devices) await admin.delete(`/api/devices/${device.id}`);
}

// A request still on its way when the test ends (the offline copy's picture prefetch) must not fail the test.
test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: 'ignoreErrors' });
  await removeDevices();
});

const typedForms: [string, string][] = [
  ['plain', publicOrigin],
  ['trailing slash', `${publicOrigin}/`],
  ['upper case and the default port', `${publicOrigin.replace('https://', 'HTTPS://').toUpperCase()}:443/`],
];

for (const [name, typed] of typedForms) {
  test(`realServer_Thumbnails_AreShown_AddressTyped_${name.replaceAll(' ', '_')}_PublicBase${hasSlash ? 'WithSlash' : 'WithoutSlash'}`, async ({ page }) => {
    const seen: Seen[] = [];
    const bodies = new Map<string, string>();
    await routePublicHost(page, seen, bodies);
    await pairedApp(page, typed);
    await page.evaluate((id) => { location.hash = `/cases/${id}`; }, caseId);
    await expect(page.getByTestId('case-title')).toContainText('Sample 1');

    // What the real server hands out: absolute, built from App:PublicBaseUrl (one slash between the host and "api").
    const small = [...[...bodies.values()].join('\n').matchAll(/"small":"([^"]+)"/g)].map((m) => m[1]!);
    expect(small.length).toBeGreaterThanOrEqual(3);
    for (const address of small) expect(address).toMatch(new RegExp(`^${publicOrigin.replaceAll('.', '\\.')}/api/images/[0-9a-f-]{36}/thumbnails/small$`));

    const tiles = page.locator('.gtiles a.th');
    await expect(tiles).toHaveCount(3);
    const pictures = page.locator('.gtiles a.th img');
    await expect(pictures).toHaveCount(3);
    await expect.poll(() => pictures.evaluateAll((all) => all.every((img) => (img as HTMLImageElement).naturalWidth > 0))).toBe(true);
    await expect(page.locator('.gtiles a.th [data-testid="image-unavailable"]')).toHaveCount(0);

    const thumbnailRequests = seen.filter((s) => /\/thumbnails\/small$/.test(s.path));
    expect(thumbnailRequests.length, 'a thumbnail request for every tile').toBeGreaterThanOrEqual(3);
    expect(thumbnailRequests.every((s) => s.status === 200 && s.authorization)).toBe(true);
    // Never a request to the public host that is not under /api/ and never a doubled slash.
    expect(seen.every((s) => s.path.startsWith('/api/') && !s.path.includes('//'))).toBe(true);
  });
}

// Every kind of file the seed makes (jpeg, png, tiff, bmp, a slide, a folder): each tile of each case shows a decoded picture.
test(`realServer_Thumbnails_AreShown_ForEveryKindOfSeededFile_PublicBase${hasSlash ? 'WithSlash' : 'WithoutSlash'}`, async ({ page }) => {
  const seen: Seen[] = [];
  await routePublicHost(page, seen, new Map());
  await pairedApp(page, publicOrigin);
  const list = (await (await admin.get('/api/cases?take=50')).json()) as { items: { id: string; title: string; imageCount: number }[] };
  for (const prefix of ['Sample 1 ', 'Sample 2 ', 'Sample 3 ']) {
    const id = list.items.find((c) => c.title.startsWith(prefix))!.id;
    await page.evaluate((target) => { location.hash = `/cases/${target}`; }, id);
    await expect(page.getByTestId('case-title')).toContainText(prefix.trim());
    const pictures = page.locator('.gtiles a.th img');
    await expect(pictures.first()).toBeVisible();
    await expect.poll(() => pictures.evaluateAll((all) => all.length > 0 && all.every((img) => (img as HTMLImageElement).naturalWidth > 0)), { message: prefix }).toBe(true);
    await expect(page.locator('.gtiles a.th [data-testid="image-unavailable"]')).toHaveCount(0);
  }

  expect(seen.filter((s) => /\/thumbnails\//.test(s.path)).every((s) => s.status === 200)).toBe(true);
});

// What the tile and the settings say when a thumbnail does not come (the app build of the e2e run has the test tools on, like the debug APK).
test('realServer_AThumbnailTheServerSideRefuses_IsNamedOnTheTile_AndInTheSettings', async ({ page }) => {
  const seen: Seen[] = [];
  // The copy's own prefetch would fetch the pictures before the tile asks: both are refused here, so the tile has to ask and fail.
  await routePublicHost(page, seen, new Map(), { match: /\/thumbnails\/small$/, status: 503 });
  await pairedApp(page, publicOrigin);
  await page.evaluate((id) => { location.hash = `/cases/${id}`; }, caseId);
  await expect(page.getByTestId('case-title')).toContainText('Sample 1');
  const reasons = page.locator('.gtiles a.th [data-testid="image-unavailable-reason"]');
  await expect(reasons).toHaveCount(3);
  await expect(reasons.first()).toHaveText('HTTP 503, 2 attempts', { timeout: 20_000 });
  await page.getByTestId('open-settings').click();
  await expect(page.getByTestId('debug-last-picture-error')).toHaveText('Last picture error: HTTP 503');
});

// MOB7B review S4. Playwright answers every CORS preflight of a routed request itself, so the browser tests above cannot see the real Api's CORS policy. This test asks the
// real Api over plain HTTP (Node, no browser), as the Capacitor WebView's origin (https://localhost), what the browser would be told.
test('realServer_Cors_PreflightAndGet_OfTheThumbnailPathAndTheImagePath_AsTheWebViewsOrigin', async () => {
  const webView = 'https://localhost';
  const list = (await (await admin.get(`/api/cases/${caseId}`)).json()) as { documents: { image: { id: string } | null }[] };
  const imageId = list.documents.find((d) => d.image)!.image!.id;
  const created = await admin.post('/api/devices/pairing-codes');
  const { code } = (await created.json()) as { code: string };
  const app = await apiRequest.newContext({ baseURL: real.apiUrl, extraHTTPHeaders: { Origin: webView } });
  const paired = await app.post('/api/devices/pair', { data: { code, deviceName: 'CORS check' } });
  expect(paired.status()).toBe(200);
  const { token } = (await paired.json()) as { token: string };
  const facts: Record<string, unknown> = {};

  for (const [name, path] of [['thumbnail', `/api/images/${imageId}/thumbnails/small`], ['image', `/api/images/${imageId}`]] as const) {
    const preflight = await app.fetch(path, { method: 'OPTIONS', headers: { Origin: webView, 'Access-Control-Request-Method': 'GET', 'Access-Control-Request-Headers': 'authorization' } });
    const h = preflight.headers();
    facts[`${name} preflight`] = { status: preflight.status(), origin: h['access-control-allow-origin'], headers: h['access-control-allow-headers'], methods: h['access-control-allow-methods'], maxAge: h['access-control-max-age'], vary: h.vary };
    expect([200, 204], `${name} preflight status`).toContain(preflight.status());
    expect(h['access-control-allow-origin']).toBe(webView);
    expect(h['access-control-allow-headers']?.toLowerCase()).toContain('authorization');
    expect(h['access-control-allow-methods']).toContain('GET');

    const get = await app.get(path, { headers: { Authorization: `Bearer ${token}`, Origin: webView } });
    facts[`${name} GET`] = { status: get.status(), origin: get.headers()['access-control-allow-origin'], type: get.headers()['content-type'], cache: get.headers()['cache-control'] };
    expect(get.status()).toBe(200);
    expect(get.headers()['access-control-allow-origin']).toBe(webView);
  }

  // An origin that is not the app's gets no allowance.
  const foreign = await app.fetch(`/api/images/${imageId}/thumbnails/small`, { method: 'OPTIONS', headers: { Origin: 'https://other.example.test', 'Access-Control-Request-Method': 'GET', 'Access-Control-Request-Headers': 'authorization' } });
  facts['foreign preflight'] = { status: foreign.status(), origin: foreign.headers()['access-control-allow-origin'] };
  expect(foreign.headers()['access-control-allow-origin']).toBeUndefined();
  test.info().annotations.push({ type: 'cors facts', description: JSON.stringify(facts) });
  console.log('CORS FACTS', JSON.stringify(facts, null, 1));
  await app.dispose();
});

// VIEW1-APP: one slide comment with its saved view against the real Api: the app captures the area and the 150 px picture, the real server validates and re-encodes the picture,
// the case answer carries it back, and the comment shows the stored crop. (The canvas capture on a real Android WebView is not covered by any test.)
test(`realServer_ASlideCommentWithItsView_IsStoredByTheApi_AndShownWithItsCrop_PublicBase${hasSlash ? 'WithSlash' : 'WithoutSlash'}`, async ({ page }) => {
  const seen: Seen[] = [];
  await routePublicHost(page, seen, new Map());
  await pairedApp(page, publicOrigin);
  const details = (await (await admin.get(`/api/cases/${caseId}`)).json()) as { documents: { kind: string; file: { id: string } | null }[] };
  const slideFile = details.documents.find((d) => d.kind === 'Wsi')!.file!.id;
  await page.evaluate(([id, file]) => { location.hash = `/cases/${id}/images/${file}`; }, [caseId, slideFile]);
  const stage = page.getByTestId('slide-viewer');
  await expect(stage).toHaveAttribute('data-opened', 'true');
  await page.getByTestId('zoom-in').click();
  await page.getByTestId('zoom-in').click();
  await page.waitForTimeout(1500);

  const drawer = page.getByTestId('image-comments');
  await drawer.locator('textarea').fill('Synthetic note on the saved area.');
  await expect(drawer.getByTestId('save-view')).toBeChecked();
  await drawer.getByTestId('comment-send').click();
  const mine = drawer.getByTestId('comment').filter({ hasText: 'Synthetic note on the saved area.' });
  await expect(mine).toBeVisible();

  const stored = (await (await admin.get(`/api/cases/${caseId}`)).json()) as { comments: { text: string; documentId: string | null; viewRegion: { x: number; y: number; width: number; height: number; thumbnail: string | null } | null }[] };
  const saved = stored.comments.find((c) => c.text === 'Synthetic note on the saved area.')!;
  expect(saved.documentId).toBe(slideFile);
  expect(saved.viewRegion, 'the real Api stored the view').not.toBeNull();
  expect(saved.viewRegion!.width).toBeLessThan(0.6);
  const jpeg = Buffer.from(saved.viewRegion!.thumbnail!, 'base64');
  expect([jpeg[0], jpeg[1]], 'the stored picture is a JPEG').toEqual([0xff, 0xd8]);
  await expect(mine.getByTestId('comment-thumbnail')).toHaveAttribute('data-mode', 'crop');
  expect(seen.filter((s) => s.method === 'POST' && /\/comments$/.test(s.path)).map((s) => s.status)).toEqual([201]);
});
