import { expect, test, type Browser, type Page } from '@playwright/test';
import { adminPage } from './d1Helpers';

// ABOUT1 (credits as six boxes since ABOUT2/ABOUT3, logos where allowed since ABOUT3): /about shows the admin page "about" (when there is one) above the fixed "Open-source software" section; without the page a short default
// text. Signed in (app frame) and signed out (public layout). The licence texts are a plain text file of the web root. Synthetic texts only.
test.describe.configure({ mode: 'serial' });
test.use({ locale: 'en-GB' });

const send = (admin: Page, method: string, path: string, body?: unknown) =>
  admin.evaluate(
    async ({ m, p, b }) => {
      const response = await fetch(p, { method: m, headers: { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
      return response.status;
    },
    { m: method, p: path, b: body },
  );

async function anonymousPage(browser: Browser): Promise<Page> {
  return (await browser.newContext({ locale: 'en-GB' })).newPage();
}

async function expectCredits(page: Page) {
  const section = page.getByTestId('oss-section');
  await expect(section.getByRole('heading', { level: 2, name: 'Open-source software' })).toBeVisible();

  // ABOUT2/ABOUT3: six boxes, each one a link to the project that opens in a new tab.
  const boxes = section.getByTestId('oss-entry');
  await expect(boxes).toHaveCount(6);
  for (const box of await boxes.all()) {
    await expect(box).toHaveAttribute('href', /^https:\/\//);
    await expect(box).toHaveAttribute('target', '_blank');
    await expect(box).toHaveAttribute('rel', 'noopener noreferrer');
  }
  await expect(section.getByRole('link', { name: /^Vue \(opens in a new tab\)/ })).toHaveAttribute('href', 'https://vuejs.org/');
  await expect(section.getByRole('link', { name: /^Wolverine/ })).toBeVisible();
  await expect(section.getByRole('link', { name: /^PostgreSQL/ })).toContainText('PostgreSQL licence');
  await expect(section.getByRole('link', { name: /^Wolverine/ })).toContainText('MIT');
  await expectMarks(page);
}

// ABOUT3: each box shows the project's logo where one is allowed (.NET, PostgreSQL, Wolverine, Vue, OpenSeadragon) and its icon otherwise; every logo image has loaded; the marks are squares of one size.
async function expectMarks(page: Page) {
  const boxes = page.getByTestId('oss-section').getByTestId('oss-entry');
  const withLogo = new Set(['.NET / ASP.NET Core', 'PostgreSQL', 'Wolverine', 'Vue', 'OpenSeadragon']);
  for (const box of await boxes.all()) {
    const name = ((await box.locator('.oss-name').textContent()) ?? '').replace(/\s*\(opens in a new tab\)\s*$/, '').trim();
    const mark = box.getByTestId('oss-mark');
    await expect(mark.locator('img, svg')).toHaveCount(1);
    if (withLogo.has(name)) {
      const image = mark.locator('img.oss-logo');
      await expect(image, `${name} shows its logo`).toHaveCount(1);
      await expect(image).toHaveAttribute('alt', '');
      expect(await image.evaluate((el: HTMLImageElement) => el.complete && el.naturalWidth > 0), `${name} logo loaded`).toBe(true);
      // Never enlarged beyond the file's own size, and always inside the 72 px tile.
      const shown = await image.evaluate((el: HTMLImageElement) => ({ w: el.getBoundingClientRect().width, h: el.getBoundingClientRect().height, nw: el.naturalWidth, nh: el.naturalHeight }));
      expect(shown.w, `${name} logo is inside the tile`).toBeLessThanOrEqual(72);
      expect(shown.h, `${name} logo is inside the tile`).toBeLessThanOrEqual(72);
      if (name === 'OpenSeadragon') {
        expect(shown.w, 'OpenSeadragon logo is not enlarged').toBeLessThanOrEqual(shown.nw);
        expect(shown.h, 'OpenSeadragon logo is not enlarged').toBeLessThanOrEqual(shown.nh);
      }
      expect(await image.evaluate((el: HTMLImageElement) => el.currentSrc.startsWith(location.origin) || el.currentSrc.startsWith('data:')), `${name} logo is bundled`).toBe(true);
    } else {
      await expect(mark.locator('svg.oss-icon'), `${name} keeps its icon`).toHaveCount(1);
    }
    const size = await mark.boundingBox();
    expect([Math.round(size!.width), Math.round(size!.height)], `${name} mark is a square of 72 px`).toEqual([72, 72]);
  }
  await expect(page.getByTestId('oss-section').locator('img.oss-logo')).toHaveCount(withLogo.size);
  // Boxes of one row are equally high.
  const rows = new Map<number, Set<number>>();
  for (const box of await boxes.all()) {
    const b = (await box.boundingBox())!;
    const key = Math.round(b.y);
    rows.set(key, (rows.get(key) ?? new Set()).add(Math.round(b.height)));
  }
  for (const [y, heights] of rows) expect(heights.size, `row at y=${y} has boxes of different heights: ${[...heights].join(', ')}`).toBe(1);
}

test.describe('About page', () => {
  let admin: Page;

  test.beforeAll(async ({ browser }) => {
    admin = await adminPage(browser);
    await send(admin, 'DELETE', '/api/admin/pages/about'); // 404 when there is none: both are fine
  });

  test.afterAll(async () => {
    await send(admin, 'DELETE', '/api/admin/pages/about');
    await admin.context().close();
  });

  test('without an admin page: a default text and the credits, signed out and signed in', async ({ browser }) => {
    const visitor = await anonymousPage(browser);
    await visitor.goto('/about');
    await expect(visitor.getByRole('heading', { level: 1, name: 'About iPath' })).toBeVisible();
    await expect(visitor.getByTestId('info-default')).toContainText('platform for discussing pathology cases');
    await expect(visitor.getByTestId('content-title')).toHaveCount(0);
    await expectCredits(visitor);
    await expect(visitor.getByTestId('sidebar')).toHaveCount(0); // the public layout

    await admin.goto('/about');
    await expect(admin.getByTestId('info-default')).toBeVisible();
    await expectCredits(admin);
    await expect(admin.getByTestId('sidebar')).toBeVisible(); // the app frame
    await visitor.context().close();
  });

  test('with an admin page: its text above the credits, through the one sanitiser; the link in the frame leads there', async ({ browser }) => {
    expect(
      await send(admin, 'POST', '/api/admin/pages', {
        name: 'about',
        title: 'About this installation',
        body: 'Run by the **example pathology group**.\n\n<b id="raw-html">not bold</b> and [a link](https://example.org/team).',
      }),
    ).toBeLessThan(300);

    const visitor = await anonymousPage(browser);
    for (const page of [visitor, admin]) {
      await page.goto(page === admin ? '/' : '/about');
      if (page === admin) await page.getByTestId('util-about').click();
      await expect(page).toHaveURL(/\/about$/);
      await expect(page.getByTestId('content-title')).toHaveText('About this installation');
      const body = page.getByTestId('content-body');
      await expect(body.locator('strong')).toHaveText('example pathology group');
      await expect(body.locator('#raw-html')).toHaveCount(0); // raw HTML stays text
      await expect(body.getByRole('link', { name: 'a link' })).toHaveAttribute('href', 'https://example.org/team');
      await expect(page.getByTestId('info-default')).toHaveCount(0);
      await expectCredits(page);

      const bodyBox = await body.boundingBox();
      const creditsBox = await page.getByTestId('oss-section').boundingBox();
      expect(bodyBox!.y + bodyBox!.height).toBeLessThanOrEqual(creditsBox!.y);
    }

    // The admin cannot edit the credits away: the page is gone, they stay.
    expect(await send(admin, 'DELETE', '/api/admin/pages/about')).toBeLessThan(300);
    await visitor.reload();
    await expect(visitor.getByTestId('info-default')).toBeVisible();
    await expectCredits(visitor);
    await visitor.context().close();
  });

  test('the link to the full notices returns them as plain text', async ({ browser }) => {
    const visitor = await anonymousPage(browser);
    await visitor.goto('/about');
    const link = visitor.getByTestId('oss-notices');
    await expect(link).toContainText('full notices');
    await expect(visitor.getByTestId('oss-section')).toContainText('Everything else we use, with the licence texts, is listed in the full notices');
    await expect(link).toHaveAttribute('target', '_blank');
    await expect(link).toHaveAttribute('rel', 'noopener noreferrer');
    const href = await link.getAttribute('href');
    expect(href).toBe('/third-party-notices.txt');
    const response = await visitor.request.get(href!);
    expect(response.status()).toBe(200);
    expect(response.headers()['content-type']).toMatch(/^text\/plain/);
    const text = await response.text();
    expect(text).toContain('# Third-party notices');
    expect(text).toContain('OpenSeadragon');
    await visitor.context().close();
  });
});

test('on a phone the boxes are one column and nothing overflows sideways', async ({ browser }) => {
  const context = await browser.newContext({ locale: 'en-GB', viewport: { width: 390, height: 800 } });
  const visitor = await context.newPage();
  await visitor.goto('/about');
  const boxes = visitor.getByTestId('oss-entry');
  await expect(boxes).toHaveCount(6);
  const xs = new Set<number>();
  for (const box of await boxes.all()) xs.add(Math.round((await box.boundingBox())!.x));
  expect(xs.size).toBe(1);
  const widths = await visitor.evaluate(() => ({ scroll: document.documentElement.scrollWidth, client: document.documentElement.clientWidth }));
  expect(widths.scroll).toBeLessThanOrEqual(widths.client);
  await expectMarks(visitor);
  await context.close();
});

test('in the dark theme the logos sit on a light tile and stay visible', async ({ browser }) => {
  const context = await browser.newContext({ locale: 'en-GB', colorScheme: 'dark' });
  const visitor = await context.newPage();
  await visitor.goto('/about');
  await expectMarks(visitor);
  for (const mark of await visitor.locator('.oss-mark-logo').all()) {
    const background = await mark.evaluate((el) => getComputedStyle(el).backgroundColor);
    expect(background).toBe('rgb(255, 255, 255)');
  }
  await context.close();
});

test('Help has no credits and its default text (its contact line is covered by the S1 flow)', async ({ browser }) => {
  const visitor = await anonymousPage(browser);
  await visitor.goto('/help');
  await expect(visitor.getByRole('heading', { level: 1, name: 'Help and news' })).toBeVisible();
  await expect(visitor.getByTestId('oss-section')).toHaveCount(0);
  await expect(visitor.getByTestId('info-default')).toBeVisible();
  await visitor.context().close();
});
