import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { seededAdmin, visibleLanguageSelect } from './helpers';

const locales = join(import.meta.dirname, '..', 'src', 'locales');
const read = (lang: string) => JSON.parse(readFileSync(join(locales, `${lang}.json`), 'utf8')) as Record<string, string>;
const en = read('en');

// English texts that must not be on a page shown in `lang`: every en.json value the other file translates differently
// (placeholders cut out), unless the same words also occur in that language's own texts.
function englishOnly(lang: string): string[] {
  const other = read(lang);
  const otherValues = Object.values(other).join('\n');
  return Object.entries(en)
    .filter(([key, value]) => other[key] !== undefined && other[key] !== value)
    .flatMap(([, value]) => value.split(/\{[^}]*\}/))
    .map((part) => part.trim())
    .filter((part) => part.length >= 4 && !otherValues.includes(part));
}

async function pageTexts(page: Page): Promise<string> {
  return page.evaluate(() => {
    const labels = [...document.querySelectorAll('[aria-label]')].map((el) => el.getAttribute('aria-label'));
    return [document.title, document.body.innerText, ...labels].join('\n');
  });
}

async function expectNoEnglish(page: Page, lang: string, where: string) {
  const text = await pageTexts(page);
  const leftovers = englishOnly(lang).filter((english) => text.includes(english));
  expect(leftovers, `English text on ${where} in ${lang}`).toEqual([]);
}

async function choose(page: Page, lang: string) {
  await visibleLanguageSelect(page).selectOption(lang);
  await expect(page.locator('html')).toHaveAttribute('lang', lang);
}

test.describe('first visit', () => {
  test.use({ locale: 'de-DE' });

  test('the browser language is used when it is one of the three', async ({ page }) => {
    await page.goto('/');

    await expect(page.locator('html')).toHaveAttribute('lang', 'de');
    await expect(page.getByRole('heading', { name: 'Anmelden' })).toBeVisible();
  });
});

test.describe('first visit, another language', () => {
  test.use({ locale: 'it-IT' });

  test('anything else starts in English', async ({ page }) => {
    await page.goto('/');

    await expect(page.locator('html')).toHaveAttribute('lang', 'en');
    await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();
  });
});

test.describe('switching', () => {
  test.use({ locale: 'en-GB' });

  test('the choice changes the texts and <html lang>, and survives a reload', async ({ page }) => {
    await page.goto('/login');
    await choose(page, 'fr');
    await expect(page.getByRole('heading', { name: 'Se connecter' })).toBeVisible();
    await expect(page).toHaveTitle('Se connecter · iPath');

    await page.reload();

    await expect(page.locator('html')).toHaveAttribute('lang', 'fr');
    await expect(page.getByRole('heading', { name: 'Se connecter' })).toBeVisible();
    expect(await page.evaluate(() => localStorage.getItem('ipath.locale'))).toBe('fr');
  });

  test('the page works when localStorage throws', async ({ page }) => {
    await page.addInitScript(() => {
      Object.defineProperty(window, 'localStorage', {
        configurable: true,
        get() {
          throw new DOMException('Storage is blocked.', 'SecurityError');
        },
      });
    });
    const errors: string[] = [];
    page.on('pageerror', (e) => errors.push(e.message));

    await page.goto('/login');
    await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();
    await choose(page, 'de');
    await expect(page.getByRole('heading', { name: 'Anmelden' })).toBeVisible();
    await page.getByRole('main').getByRole('link', { name: 'Konto erstellen' }).click();
    await expect(page.getByRole('heading', { name: 'Konto erstellen' })).toBeVisible();

    await page.reload();

    await expect(page.locator('html')).toHaveAttribute('lang', 'en');
    expect(errors).toEqual([]);
  });
});

for (const lang of ['de', 'fr']) {
  test.describe(`every text in ${lang}`, () => {
    test.use({ locale: 'en-GB', viewport: { width: 1280, height: 900 } });

    test(`signed-out pages, with their messages, have no English left (${lang})`, async ({ page }) => {
      await page.goto('/');
      await choose(page, lang);
      await expectNoEnglish(page, lang, '/');

      await page.setViewportSize({ width: 390, height: 844 });
      await expectNoEnglish(page, lang, '/ (phone)');
      await page.setViewportSize({ width: 1280, height: 900 });

      await page.goto('/login');
      await page.locator('button[type="submit"]').click();
      await expectNoEnglish(page, lang, '/login (empty submit)');
      await page.locator('#si-email').fill('nobody@example.com');
      await page.locator('#si-password').fill('Wrong-password-1');
      await page.locator('button[type="submit"]').click();
      await expect(page.getByTestId('notice')).toBeVisible();
      await expectNoEnglish(page, lang, '/login (wrong password)');

      await page.goto('/account/register');
      // Closed, so the server's terms text (English placeholder in development) is not read as a UI text.
      await page.getByTestId('general-terms').locator('summary').click();
      await page.locator('button[type="submit"]').click();
      await expect(page.locator('#rg-terms-error')).toBeVisible();
      await expectNoEnglish(page, lang, '/account/register (empty submit)');

      await page.goto('/account/check-mail');
      await page.locator('button[type="submit"]').click();
      await expectNoEnglish(page, lang, '/account/check-mail');

      await page.goto('/account/confirm-email');
      await expect(page.locator('h1')).toBeVisible();
      await expectNoEnglish(page, lang, '/account/confirm-email');

      await page.goto('/no-such-page');
      await expectNoEnglish(page, lang, 'not found');
    });

    test(`the signed-in page and its menu have no English left (${lang})`, async ({ page }) => {
      const admin = seededAdmin();
      await page.goto('/login');
      await choose(page, lang);
      await page.locator('#si-email').fill(admin.email);
      await page.locator('#si-password').fill(admin.password);
      await page.locator('button[type="submit"]').click();
      await expect(page.locator('.appbar')).toBeVisible();
      await page.locator('.avatar').click();

      await expectNoEnglish(page, lang, 'signed-in /');
      await page.getByTestId('util-tab').locator('select').selectOption('en');
      await expect(page.locator('html')).toHaveAttribute('lang', 'en');
      await expect(page.getByTestId('util-signout')).toBeVisible();
    });
  });
}
