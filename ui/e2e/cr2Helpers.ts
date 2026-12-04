import type { Page } from '@playwright/test';
import { ownPublishedCase } from './d1Helpers';
import { dziZip, pyramidTiff } from './slides';

// A published case of the page's user with one synthetic picture (drawn in the browser, nothing committed), made through the API.
export async function caseWithPicture(page: Page, groupId: string, title: string, color: string): Promise<string> {
  const caseId = await ownPublishedCase(page, groupId, title);
  await addPicture(page, caseId, color, 'synthetic.png');
  return caseId;
}

export async function addPicture(page: Page, caseId: string, color: string, fileName: string): Promise<void> {
  const status = await page.evaluate(async ({ caseId, color, fileName }) => {
    const canvas = document.createElement('canvas');
    canvas.width = 640;
    canvas.height = 480;
    const g = canvas.getContext('2d')!;
    g.fillStyle = color;
    g.fillRect(0, 0, 640, 480);
    const blob = await new Promise<Blob>((resolve) => canvas.toBlob((b) => resolve(b!), 'image/png'));
    const form = new FormData();
    form.append('file', blob, fileName);
    return (await fetch(`/api/cases/${caseId}/images`, { method: 'POST', body: form })).status;
  }, { caseId, color, fileName });
  if (status !== 201) throw new Error(`upload answered ${status}`);
}

// The colour the room's viewer draws in the middle of its canvas, as [r, g, b]: tells the picture from the grey placeholder.
export const viewerCentre = (page: Page) =>
  page.evaluate(() => {
    const canvas = document.querySelector<HTMLCanvasElement>('[data-testid="room-viewer"] .osd canvas');
    if (!canvas || canvas.width === 0) return null;
    const probe = document.createElement('canvas');
    probe.width = canvas.width;
    probe.height = canvas.height;
    const g = probe.getContext('2d')!;
    g.drawImage(canvas, 0, 0);
    return [...g.getImageData(Math.floor(canvas.width / 2), Math.floor(canvas.height / 2), 1, 1).data.slice(0, 3)];
  });

// A published case with one generated slide (a pyramid TIFF or a .dzi.zip, see slides.ts).
export async function caseWithSlide(page: Page, groupId: string, title: string, kind: 'tiff' | 'dzi'): Promise<string> {
  const caseId = await ownPublishedCase(page, groupId, title);
  const buffer = kind === 'tiff' ? await pyramidTiff(page) : await dziZip(page);
  const status = await page.evaluate(async ({ caseId, base64, name, type }) => {
    const form = new FormData();
    form.append('file', new Blob([Uint8Array.from(atob(base64), (c) => c.charCodeAt(0))], { type }), name);
    return (await fetch(`/api/cases/${caseId}/images`, { method: 'POST', body: form })).status;
  }, { caseId, base64: buffer.toString('base64'), name: kind === 'tiff' ? 'slide.tif' : 'slide.dzi.zip', type: kind === 'tiff' ? 'image/tiff' : 'application/zip' });
  if (status !== 201) throw new Error(`upload answered ${status}`);
  return caseId;
}
