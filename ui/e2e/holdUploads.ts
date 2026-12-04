import type { Page } from '@playwright/test';

// Holds the file uploads of a page (POST /api/cases/{id}/images) at the server's door until release() is called, so a test that acts
// "while a file uploads" does not race an upload that ends before its first step (on a loaded machine and in a quiet one alike).
// After release() every later upload passes at once.
export async function holdUploads(page: Page): Promise<{ release: () => void }> {
  let release!: () => void;
  const held = new Promise<void>((resolve) => { release = resolve; });
  await page.route(/\/api\/cases\/[^/]+\/images(\?|$)/, async (route) => {
    if (route.request().method() === 'POST') await held;
    await route.continue();
  });
  return { release };
}
