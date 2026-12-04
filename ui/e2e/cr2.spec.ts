import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, ownPublishedCase, sampleCases } from './d1Helpers';
import { caseWithPicture, caseWithSlide, viewerCentre } from './cr2Helpers';

// CR2 smoke: the case room as a slide show, at desktop and phone width. One toolbar line, the viewer fills the rest, the members list,
// invite and close with their confirmations, the owner's switch, a second user who follows, a guest with only the allowed actions, the
// presented picture (not the placeholder) and a case that really has none. Synthetic members and pictures only.
// Screenshots only with IPATH_SCREENS_DIR (a folder outside the repo).
const screens = process.env.IPATH_SCREENS_DIR;
test.setTimeout(4 * 60_000);

const sizes = [
  { name: 'desktop', width: 1280, height: 800, phone: false },
  { name: 'phone', width: 390, height: 844, phone: true },
  { name: 'landscape', width: 844, height: 390, phone: true },
] as const;

const pink = [197, 143, 176];
const blue = [143, 176, 197];

const post = (page: Page, path: string, body?: unknown) =>
  page.evaluate(async ({ p, b }) => {
    const response = await fetch(p, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    return { status: response.status, body: response.headers.get('Content-Type')?.includes('json') ? await response.json() : null };
  }, { p: path, b: body });

const fragmentOf = (link: string) => new URL(link).pathname + new URL(link).hash;

async function expectColour(page: Page, expected: number[]) {
  await expect.poll(async () => {
    const found = await viewerCentre(page);
    return found !== null && found.every((v, i) => Math.abs(v - expected[i]!) <= 6);
  }, { timeout: 20_000, message: 'the viewer draws the presented picture' }).toBe(true);
}

async function expectSlideShowLayout(page: Page, phone: boolean) {
  const m = await page.evaluate(() => {
    const rect = (e: Element) => e.getBoundingClientRect().toJSON() as { top: number; bottom: number; left: number; right: number; width: number; height: number };
    const bar = document.querySelector('[data-testid="room-toolbar"]')!;
    const view = document.querySelector('[data-testid="room-viewer"]');
    const root = document.documentElement;
    return {
      bar: rect(bar),
      buttons: [...bar.querySelectorAll('button')].map(rect).filter((r) => r.width > 0),
      view: view ? rect(view) : null,
      scrollWidth: root.scrollWidth, scrollHeight: root.scrollHeight, width: innerWidth, height: innerHeight,
      frame: document.querySelectorAll('nav, aside, footer, [data-testid="app-sidebar"]').length,
    };
  });
  expect(m.scrollWidth).toBeLessThanOrEqual(m.width);
  expect(m.scrollHeight).toBeLessThanOrEqual(m.height);
  expect(m.frame).toBe(0);
  expect(m.bar.height).toBeLessThan(64);
  expect(new Set(m.buttons.map((b) => Math.round(b.top))).size).toBe(1);
  for (const b of m.buttons) {
    expect(b.top).toBeGreaterThanOrEqual(m.bar.top);
    expect(b.bottom).toBeLessThanOrEqual(m.bar.bottom + 0.5);
    expect(b.left).toBeGreaterThanOrEqual(0);
    expect(b.right).toBeLessThanOrEqual(m.width);
    if (phone) {
      expect(b.width).toBeGreaterThanOrEqual(43.5);
      expect(b.height).toBeGreaterThanOrEqual(43.5);
    }
  }

  if (m.view) {
    expect(Math.abs(m.view.top - m.bar.bottom)).toBeLessThan(1.5);
    expect(Math.abs(m.view.bottom - m.height)).toBeLessThan(1.5);
    expect(Math.abs(m.view.width - m.width)).toBeLessThan(1.5);
  }
}

const noActions = async (page: Page, ids: string[]) => {
  for (const id of ids) await expect(page.getByTestId(id)).toHaveCount(0);
};

for (const size of sizes) {
  test(`case room slide show at ${size.name} (${size.width}x${size.height})`, async ({ browser }) => {
    const shot = async (page: Page, name: string) => {
      if (!screens) return;
      mkdirSync(screens, { recursive: true });
      await page.screenshot({ path: join(screens, `cr2-${name}-${size.width}.png`), animations: 'disabled' });
    };
    const fit = async (page: Page) => {
      await page.setViewportSize({ width: size.width, height: size.height });
    };

    // The owner is a member of its own: the seeded admin is also the owner of the rooms of cr1.spec running at the same time.
    const root = await adminPage(browser);
    const { groupId } = await sampleCases(root);
    const admin = (await newMember(browser, root, `cr2o${size.name.slice(0, 2)}`)).page;
    await fit(admin);
    const stamp = Date.now();
    const titleA = `Room pink ${size.name} ${stamp}`;
    const titleB = `Room blue ${size.name} ${stamp}`;
    const titleNone = `Room none ${size.name} ${stamp}`;
    const caseA = await caseWithPicture(admin, groupId, titleA, '#c58fb0');
    await caseWithPicture(admin, groupId, titleB, '#8fb0c5');
    await ownPublishedCase(admin, groupId, titleNone);

    const started = await post(admin, '/api/rooms', { caseId: caseA });
    expect(started.status).toBe(201);
    const roomId = (started.body as { roomId: string }).roomId;
    await admin.goto(`/rooms/${roomId}`);

    // The owner: one toolbar line, the picture fills the screen under it (not the placeholder).
    await expect(admin.getByRole('heading', { level: 1 })).toHaveText(titleA);
    await expectColour(admin, pink);
    await expectSlideShowLayout(admin, size.phone);
    await expect(admin.getByTestId('room-share-note')).toBeVisible();
    // On the phone the info icon gives way to the note at the foot of the members sheet.
    for (const id of ['room-members', 'room-invite', 'room-close', 'room-leave', 'room-cases', ...(size.phone ? [] : ['room-info'])]) {
      const button = admin.getByTestId(id);
      await expect(button).toBeVisible();
      await expect(button).toHaveAttribute('aria-label', /.+/);
      await expect(button).toHaveAttribute('title', /.+/);
    }
    await shot(admin, 'owner');

    // Members: a count that opens the list; Escape closes it and gives the focus back.
    await expect(admin.getByTestId('room-count')).toHaveText('1');
    await admin.getByTestId('room-members').click();
    await expect(admin.getByTestId('room-participants').locator('li')).toHaveCount(1);
    await expect(admin.getByTestId('room-presenter')).toBeVisible();
    if (size.phone) {
      const sheet = await admin.locator('.roompop').boundingBox();
      expect(sheet!.x).toBeLessThan(1);
      expect(sheet!.x + sheet!.width).toBeGreaterThan(size.width - 1);
      expect(Math.abs(sheet!.y + sheet!.height - size.height)).toBeLessThan(1.5);
    }
    await shot(admin, 'owner-members');
    await admin.keyboard.press('Escape');
    await expect(admin.getByTestId('room-participants')).toHaveCount(0);
    await expect(admin.getByTestId('room-members')).toBeFocused();

    // The share note is a one-time line: dismissed, it stays away after a reload, and the info icon still carries it.
    await admin.getByTestId('room-note-dismiss').click();
    await expect(admin.getByTestId('room-share-note')).toHaveCount(0);
    await admin.reload();
    await expect(admin.getByRole('heading', { level: 1 })).toHaveText(titleA);
    await expect(admin.getByTestId('room-share-note')).toHaveCount(0);
    await admin.getByTestId(size.phone ? 'room-members' : 'room-info').click();
    await expect(admin.getByRole('dialog')).toContainText('share by its owner');
    await admin.keyboard.press('Escape');

    // Invite: the note says how long the link lives.
    await admin.getByTestId('room-invite').click();
    await expect(admin.getByTestId('room-invite-note')).toContainText('closes after');

    // A second user joins by the link and follows; the toolbar offers no switch, invite or close.
    const member = await newMember(browser, root, `cr2${size.name.slice(0, 2)}`);
    await fit(member.page);
    const memberLink = ((await post(admin, `/api/rooms/${roomId}/invite`)).body as { link: string }).link;
    await member.page.goto(fragmentOf(memberLink));
    await expect(member.page.getByRole('heading', { level: 1 })).toHaveText(titleA);
    await expectColour(member.page, pink);
    await expectSlideShowLayout(member.page, size.phone);
    await expect(admin.getByTestId('room-count')).toHaveText('2');
    await noActions(member.page, ['room-switcher', 'room-cases', 'room-invite', 'room-close']);
    await expect(member.page.getByTestId('room-take')).toBeVisible();

    // The owner's switch: the case list opens as a popover (a bottom sheet on the phone); both follow.
    await admin.getByTestId('room-cases').click();
    await expect(admin.getByTestId('room-case-option').filter({ hasText: titleB })).toBeVisible();
    await shot(admin, 'owner-cases');
    await admin.getByTestId('room-case-option').filter({ hasText: titleB }).click();
    await expect(admin.getByRole('heading', { level: 1 })).toHaveText(titleB);
    await expectColour(admin, blue);
    await expect(member.page.getByRole('heading', { level: 1 })).toHaveText(titleB);
    await expectColour(member.page, blue);

    if (!size.phone) {
      // Previous / next in the toolbar (the newest case is first in the list, so Next goes to an older one).
      await admin.getByTestId('room-next').click();
      await expect(admin.getByRole('heading', { level: 1 })).not.toHaveText(titleB);
      await admin.getByTestId('room-cases').click();
      await admin.getByTestId('room-case-option').filter({ hasText: titleB }).click();
      await expect(admin.getByRole('heading', { level: 1 })).toHaveText(titleB);
    }

    // A case that really has no image: the note stays, no picture is drawn.
    await admin.getByTestId('room-cases').click();
    await admin.getByTestId('room-case-option').filter({ hasText: titleNone }).click();
    await expect(admin.getByTestId('room-no-image')).toBeVisible();
    await expect(member.page.getByTestId('room-no-image')).toBeVisible();
    await expect(admin.locator('[data-testid="room-viewer"] canvas')).toHaveCount(0);
    await shot(admin, 'owner-no-image');
    await admin.getByTestId('room-cases').click();
    await admin.getByTestId('room-case-option').filter({ hasText: titleA }).click();
    await expect(admin.getByRole('heading', { level: 1 })).toHaveText(titleA);
    await expectColour(admin, pink);

    // The guest: the same room, only the actions that apply, nothing to navigate to.
    const guestContext = await browser.newContext({ locale: 'en-GB' });
    const guest = await guestContext.newPage();
    await fit(guest);
    const guestLink = ((await post(admin, `/api/rooms/${roomId}/invite`)).body as { link: string }).link;
    await guest.goto(fragmentOf(guestLink));
    await expect(guest.getByRole('heading', { level: 1 })).toHaveText(titleA);
    await expectColour(guest, pink);
    await expectSlideShowLayout(guest, size.phone);
    await noActions(guest, ['room-switcher', 'room-cases', 'room-invite', 'room-close']);
    await expect(guest.getByTestId('room-take')).toBeVisible();
    await expect(guest.getByTestId('room-leave')).toBeVisible();
    await expect(guest.getByTestId('room-count')).toHaveText('3');
    await expect(guest.locator('a[href]')).toHaveCount(0);
    await shot(guest, 'guest');

    // The owner's leave warning (word for word from CR1) can be cancelled with Escape; Close asks first, Stay keeps the room.
    await admin.getByTestId('room-leave').click();
    await expect(admin.getByTestId('room-leave-warning')).toContainText('Leaving ends your control of this room; it closes after 30 minutes without you.');
    await shot(admin, 'owner-leave-warning');
    await admin.keyboard.press('Escape');
    await expect(admin.getByTestId('room-leave-warning')).toHaveCount(0);
    await admin.getByTestId('room-close').click();
    await expect(admin.getByTestId('room-close-warning')).toContainText('invitation links');
    await expect(admin.getByTestId('room-close-warning').getByRole('button', { name: 'Stay' })).toBeFocused();
    await admin.getByTestId('room-close-warning').getByRole('button', { name: 'Stay' }).click();
    await expect(admin.getByTestId('room-close-warning')).toHaveCount(0);
    await expect(admin.getByTestId('room-close')).toBeFocused();
    await expect(guest.getByTestId('room-closed')).toHaveCount(0);
    await admin.getByTestId('room-close').click();
    await admin.getByTestId('room-close-confirm').click();
    await expect(guest.getByTestId('room-closed')).toBeVisible();
    await expect(member.page.getByTestId('room-closed')).toBeVisible();
    await shot(guest, 'guest-closed');
  });
}

// A pyramid TIFF and a .dzi.zip slide are served through the room's own routes (the descriptor's tile address is rewritten to them):
// the viewer draws a picture, and no answer is the server's placeholder.
test('case room shows a pyramid TIFF and a DZI slide, not the placeholder', async ({ browser }) => {
  const root = await adminPage(browser);
  const { groupId } = await sampleCases(root);
  const admin = (await newMember(browser, root, 'cr2slide')).page;
  await admin.setViewportSize({ width: 1280, height: 800 });
  for (const kind of ['tiff', 'dzi'] as const) {
    const caseId = await caseWithSlide(admin, groupId, `Room ${kind} ${Date.now()}`, kind);
    const started = await post(admin, '/api/rooms', { caseId });
    expect(started.status).toBe(201);
    const placeholders: string[] = [];
    admin.on('response', (r) => { if (r.url().includes('/media/') && r.headers()['x-ipath-placeholder']) placeholders.push(r.url()); });
    await admin.goto(`/rooms/${(started.body as { roomId: string }).roomId}`);
    await expect.poll(async () => {
      const c = await viewerCentre(admin);
      return c !== null && Math.max(...c) - Math.min(...c) > 60;
    }, { timeout: 20_000, message: `the ${kind} slide is drawn` }).toBe(true);
    expect(placeholders).toEqual([]);
    await post(admin, `/api/rooms/${(started.body as { roomId: string }).roomId}/close`);
  }
});
