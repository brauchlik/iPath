import { expect, test, type Page } from '@playwright/test';
import { adminPage, newMember, sampleCases } from './d1Helpers';
import { addPicture, caseWithPicture, caseWithSlide, viewerCentre } from './cr2Helpers';

// POINTER2, the room smoke test for the shared pointer arrow (as in iPath.NET): the presenter's toolbar toggle sets a yellow arrow at the
// centre of the view for everyone, anchored to the slide (same image point on other window sizes, kept across a zoom), the presenter drags
// it (mouse and touch) and followers see it move, a follower cannot drag, toggle off or Escape hides it, a late joiner sees it, a new
// presenter (a guest too) can drag it, another image or case hides it. Synthetic members and pictures only.
// Written for the arrow but UNRUN when committed (the maintainer: implement and merge, tests at the next full run).
test.setTimeout(4 * 60_000);
test.use({ viewport: { width: 1280, height: 800 } });

const post = (page: Page, path: string, body?: unknown) =>
  page.evaluate(async ({ p, b }) => {
    const response = await fetch(p, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: b === undefined ? undefined : JSON.stringify(b) });
    return { status: response.status, body: response.headers.get('Content-Type')?.includes('json') ? await response.json() : null };
  }, { p: path, b: body });

const status = (page: Page, path: string) => page.evaluate(async (p) => (await fetch(p)).status, path);

const fragmentOf = (link: string) => new URL(link).pathname + new URL(link).hash;
const arrows = (page: Page) => page.locator('[data-testid="room-viewer"] [data-testid="room-pointer"]');
const toggle = (page: Page) => page.getByTestId('room-pointer-toggle');

async function viewerBox(page: Page) {
  const box = await page.locator('[data-testid="room-viewer"] .osd canvas').first().boundingBox();
  if (!box) throw new Error('no viewer');
  return box;
}

const tip = async (page: Page) => {
  const box = await arrows(page).first().boundingBox();
  return box === null ? null : { x: box.x, y: box.y };
};

async function tipFraction(page: Page) {
  const at = await tip(page);
  const view = await viewerBox(page);
  return at === null ? null : { x: (at.x - view.x) / view.width, y: (at.y - view.y) / view.height };
}

const gap = (a: { x: number; y: number } | null, b: { x: number; y: number }) => (a === null ? 9 : Math.abs(a.x - b.x) + Math.abs(a.y - b.y));

async function expectArrowNear(page: Page, at: { x: number; y: number }, tolerance: number) {
  await expect.poll(async () => {
    const now = await tip(page).catch(() => null);
    return now === null ? null : Math.max(Math.abs(now.x - at.x), Math.abs(now.y - at.y));
  }, { timeout: 15_000, message: 'the arrow tip is where it was set' }).toBeLessThanOrEqual(tolerance);
  await expect(arrows(page)).toHaveCount(1);
}

async function expectFractionNear(page: Page, at: { x: number; y: number }, tolerance: number) {
  await expect.poll(async () => gap(await tipFraction(page).catch(() => null), at), { timeout: 15_000 }).toBeLessThan(tolerance);
}

const expectNoArrow = (page: Page) => expect(arrows(page)).toHaveCount(0, { timeout: 15_000 });

async function dragArrow(page: Page, dx: number, dy: number) {
  const start = await tip(page);
  if (!start) throw new Error('no arrow');
  const from = { x: start.x + 6, y: start.y + 6 };
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  await page.mouse.move(from.x + dx / 2, from.y + dy / 2, { steps: 5 });
  await page.mouse.move(from.x + dx, from.y + dy, { steps: 5 });
  await page.mouse.up();
  return { x: start.x + dx, y: start.y + dy };
}

async function touchDrag(page: Page, dx: number, dy: number) {
  const start = await tip(page);
  if (!start) throw new Error('no arrow');
  const session = await page.context().newCDPSession(page);
  const point = (x: number, y: number) => [{ x, y, id: 1 }];
  const from = { x: start.x + 6, y: start.y + 6 };
  await session.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: point(from.x, from.y) });
  for (let i = 1; i <= 8; i++) await session.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: point(from.x + (dx * i) / 8, from.y + (dy * i) / 8) });
  await session.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
  return { x: start.x + dx, y: start.y + dy };
}

async function expectHand(page: Page, holds: boolean) {
  const hand = page.getByTestId('room-take');
  await expect(hand).toBeVisible();
  await expect(hand).toHaveAttribute('title', holds ? 'You hold the pointer' : 'Take over');
  if (holds) await expect(hand).toHaveClass(/\bon\b/);
  else await expect(hand).not.toHaveClass(/\bon\b/);
}

async function drawn(page: Page, kind: 'picture' | 'slide') {
  await expect.poll(async () => {
    const c = await viewerCentre(page);
    return c !== null && (kind === 'picture' ? true : Math.max(...c) - Math.min(...c) > 60) && c.some((v) => v !== 0);
  }, { timeout: 20_000, message: 'the viewer draws the image' }).toBe(true);
}

for (const kind of ['picture', 'slide'] as const) {
  test(`case room pointer arrow: set, drag, follow, hide, late joiner, take-over (${kind})`, async ({ browser, browserName }) => {
    const root = await adminPage(browser);
    const { groupId } = await sampleCases(root);
    const a = (await newMember(browser, root, `p2a${kind.slice(0, 2)}`)).page;
    const b = (await newMember(browser, root, `p2b${kind.slice(0, 2)}`)).page;
    const caseId = kind === 'picture' ? await caseWithPicture(a, groupId, `Pointer ${kind} ${Date.now()}`, '#c58fb0') : await caseWithSlide(a, groupId, `Pointer ${kind} ${Date.now()}`, 'tiff');
    if (kind === 'picture') await addPicture(a, caseId, '#8fb0c5', 'second.png');
    const otherCase = await caseWithPicture(a, groupId, `Pointer other ${kind} ${Date.now()}`, '#8fb0c5');

    const started = await post(a, '/api/rooms', { caseId });
    expect(started.status).toBe(201);
    const roomId = (started.body as { roomId: string }).roomId;
    await a.goto(`/rooms/${roomId}`);
    await drawn(a, kind);

    const link = async () => fragmentOf(((await post(a, `/api/rooms/${roomId}/invite`)).body as { link: string }).link);
    await b.setViewportSize({ width: 900, height: 700 });
    await b.goto(await link());
    await drawn(b, kind);
    const guestContext = await browser.newContext({ locale: 'en-GB', viewport: { width: 1280, height: 800 } });
    const guest = await guestContext.newPage();
    await guest.goto(await link());
    await drawn(guest, kind);
    await expect(a.getByTestId('room-count')).toHaveText('3');

    // The hand icon is in every toolbar; the pointer toggle only in the presenter's.
    await expectHand(a, true);
    await expectHand(b, false);
    await expectHand(guest, false);
    await expect(toggle(a)).toBeVisible();
    await expect(toggle(b)).toHaveCount(0);
    await expect(toggle(guest)).toHaveCount(0);

    // Off by default: no arrow anywhere. A follower's mouse over the image sets nothing.
    for (const page of [a, b, guest]) await expectNoArrow(page);
    const view = await viewerBox(b);
    await b.mouse.move(view.x + view.width / 2, view.y + view.height / 2, { steps: 4 });
    for (const page of [a, b, guest]) await expectNoArrow(page);

    // Toggle on: the arrow at the centre of the presenter's view, for everyone, on the same image point.
    await toggle(a).click();
    await expect(toggle(a)).toHaveClass(/\bon\b/);
    for (const page of [a, b, guest]) await expect(arrows(page)).toHaveCount(1, { timeout: 15_000 });
    const set = (await tipFraction(a))!;
    expect(set.x).toBeGreaterThan(0.3);
    expect(set.x).toBeLessThan(0.7);
    for (const page of [b, guest]) expect(gap(await tipFraction(page), set)).toBeLessThan(0.16);

    // It keeps its spot on the slide when the presenter zooms (it moves on screen with the slide) and returns on fit.
    // Zooming keeps the view's centre fixed and the arrow starts at the centre, so drag it off the centre first (and let B follow).
    await dragArrow(a, -140, 90);
    await b.waitForTimeout(1500);
    const before = (await tip(b))!;
    await a.getByTestId('zoom-in').click();
    await expect.poll(async () => gap(await tip(b), before), { timeout: 15_000 }).toBeGreaterThan(0);
    await a.getByTestId('zoom-fit').click();
    await expect.poll(async () => gap(await tip(b), before), { timeout: 15_000 }).toBeLessThan(10);

    // The presenter drags it: live on the followers, and it stays where it is dropped.
    const dropped = await dragArrow(a, -140, 90);
    await expectArrowNear(a, dropped, 6);
    const droppedFraction = (await tipFraction(a))!;
    for (const page of [b, guest]) await expectFractionNear(page, droppedFraction, 0.1);
    await a.waitForTimeout(1500);
    await expectArrowNear(a, dropped, 6);

    // A follower cannot drag it.
    const mark = (await tip(b))!;
    await b.mouse.move(mark.x + 6, mark.y + 6);
    await b.mouse.down();
    await b.mouse.move(mark.x + 120, mark.y + 80, { steps: 6 });
    await b.mouse.up();
    await b.waitForTimeout(1000);
    expect(gap(await tipFraction(a), droppedFraction)).toBeLessThan(0.02);

    // A touch drag by the presenter moves it as well (touch events through the protocol, so in Chromium only: Firefox has no CDP session).
    if (browserName === 'chromium') {
      const touched = await touchDrag(a, 60, -50);
      await expectArrowNear(a, touched, 10);
    }

    // Toggle off hides it for everyone; on again; Escape hides it too.
    await toggle(a).click();
    for (const page of [a, b, guest]) await expectNoArrow(page);
    await toggle(a).click();
    for (const page of [a, b, guest]) await expect(arrows(page)).toHaveCount(1, { timeout: 15_000 });
    await a.keyboard.press('Escape');
    for (const page of [a, b, guest]) await expectNoArrow(page);
    await expect(toggle(a)).not.toHaveClass(/\bon\b/);

    // A late joiner sees an arrow that is already set.
    await toggle(a).click();
    for (const page of [a, b, guest]) await expect(arrows(page)).toHaveCount(1, { timeout: 15_000 });
    const lateContext = await browser.newContext({ locale: 'en-GB', viewport: { width: 1100, height: 750 } });
    const late = await lateContext.newPage();
    await late.goto(await link());
    await drawn(late, kind);
    await expect(arrows(late)).toHaveCount(1, { timeout: 15_000 });

    // B takes the pointer: the arrow stays where it is, B sees the toggle on and can drag it; A can no longer.
    const stay = (await tipFraction(a))!;
    await b.getByTestId('room-take').click();
    await expectHand(b, true);
    await expectHand(a, false);
    await expect(toggle(b)).toHaveClass(/\bon\b/);
    await expect(toggle(a)).toHaveCount(0);
    expect(gap(await tipFraction(b), stay)).toBeLessThan(0.16);
    const moved = await dragArrow(b, 70, 40);
    await expectArrowNear(b, moved, 6);
    await expectFractionNear(a, (await tipFraction(b))!, 0.1);

    // The guest takes the pointer and can drag too; B takes it back and hands it to the guest.
    await guest.getByTestId('room-take').click();
    await expectHand(guest, true);
    await expect(toggle(guest)).toHaveClass(/\bon\b/);
    const guestMoved = await dragArrow(guest, -50, 30);
    await expectArrowNear(guest, guestMoved, 6);
    await b.getByTestId('room-take').click();
    await expectHand(b, true);
    await b.getByTestId('room-members').click();
    await b.getByRole('button', { name: 'Hand over to Guest 1' }).click();
    await expectHand(guest, true);
    await expectHand(b, false);

    // The guest holds only the room's own rights.
    const refused = [401, 403, 404];
    expect(refused).toContain(await status(guest, `/api/cases/${caseId}`));
    expect(refused).toContain(await status(guest, `/api/cases/${otherCase}`));
    expect(refused).toContain((await post(guest, `/api/rooms/${roomId}/case`, { caseId: otherCase })).status);
    expect(refused).toContain((await post(guest, `/api/rooms/${roomId}/invite`)).status);
    expect(refused).toContain((await post(guest, `/api/rooms/${roomId}/close`)).status);
    await expect(guest.locator('a[href]')).toHaveCount(0);

    // Another image hides it (the presenter picks the second from the strip; a one-slide case has none).
    if (kind === 'picture') {
      await guest.locator('.roomstrip button').nth(1).click();
      for (const page of [a, b, guest, late]) await expectNoArrow(page);
      await guest.locator('.roomstrip button').nth(0).click();
      await toggle(guest).click();
      for (const page of [a, b, guest, late]) await expect(arrows(page)).toHaveCount(1, { timeout: 15_000 });
    }

    // Switching the case hides it (the owner switches while an arrow is set).
    await a.getByTestId('room-take').click();
    await expectHand(a, true);
    // The arrow is still set here (a one-slide case has no strip to hide it with, and a click on the toggle would hide it, not set it).
    await expect(arrows(b)).toHaveCount(1, { timeout: 15_000 });
    expect((await post(a, `/api/rooms/${roomId}/case`, { caseId: otherCase })).status).toBe(204);
    for (const page of [a, b, guest, late]) await expectNoArrow(page);

    await post(a, `/api/rooms/${roomId}/close`);
  });
}
