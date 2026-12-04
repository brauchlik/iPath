import { existsSync, readFileSync } from 'node:fs';
import { crc32 } from 'node:zlib';
import type { Page } from '@playwright/test';

// Generated slides for the V1a tests, nothing downloaded and nothing committed. The browser draws the picture and encodes the
// JPEG tiles (canvas); this file only packs them: a .dzi.zip (stored entries) and a classic little-endian pyramid TIFF with
// JPEG tiles. The picture is a local Windows lock-screen photo when there is one (public nature photos, never committed),
// else a generated pattern.
const lockScreenPhoto = String.raw`C:\Windows\Web\Screen\img100.jpg`;

export const photoPath = lockScreenPhoto;
export const hasPhoto = existsSync(lockScreenPhoto);

// Runs in the page: tiles of one picture at several sizes. Returns base64 JPEGs.
async function tilesInPage(page: Page, plan: { width: number; height: number; photo: string | null; jobs: { size: [number, number]; box: [number, number, number, number]; out: [number, number] }[] }) {
  return page.evaluate(async ({ width, height, photo, jobs }) => {
    const master = document.createElement('canvas');
    master.width = width;
    master.height = height;
    const g = master.getContext('2d')!;
    if (photo) {
      const image = new Image();
      image.src = `data:image/jpeg;base64,${photo}`;
      await image.decode();
      g.drawImage(image, 0, 0, width, height);
    } else {
      const gradient = g.createLinearGradient(0, 0, width, height);
      gradient.addColorStop(0, '#f6e3ec');
      gradient.addColorStop(1, '#c58fb0');
      g.fillStyle = gradient;
      g.fillRect(0, 0, width, height);
      let seed = 4242;
      const random = () => (seed = (seed * 9301 + 49297) % 233280) / 233280;
      for (let i = 0; i < 400; i++) {
        g.fillStyle = `rgba(${70 + random() * 50},${40 + random() * 30},${120 + random() * 60},.7)`;
        g.beginPath();
        g.ellipse(random() * width, random() * height, 6 + random() * 30, 4 + random() * 20, random() * 3, 0, 7);
        g.fill();
      }
      // The viewer specs read the colour at the centre (contrast above 60): without the local photo the pattern must not be pale there.
      g.fillStyle = 'rgba(90,40,150,.9)';
      g.beginPath();
      g.ellipse(width / 2, height / 2, 60, 40, 0.5, 0, 7);
      g.fill();
    }

    const results: string[] = [];
    for (const job of jobs) {
      const tile = document.createElement('canvas');
      tile.width = job.out[0];
      tile.height = job.out[1];
      tile.getContext('2d')!.drawImage(master, job.box[0], job.box[1], job.box[2], job.box[3], 0, 0, job.out[0], job.out[1]);
      results.push(tile.toDataURL('image/jpeg', 0.85).split(',')[1]!);
    }

    return results;
  }, plan);
}

function photoBase64(): string | null {
  return hasPhoto ? readFileSync(lockScreenPhoto).toString('base64') : null;
}

function storedZip(entries: { name: string; data: Buffer }[]): Buffer {
  const parts: Buffer[] = [];
  const central: Buffer[] = [];
  let offset = 0;
  for (const { name, data } of entries) {
    const nameBytes = Buffer.from(name);
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0);
    local.writeUInt16LE(20, 4);
    local.writeUInt16LE(0x0800, 6);
    local.writeUInt32LE(crc32(data), 14);
    local.writeUInt32LE(data.length, 18);
    local.writeUInt32LE(data.length, 22);
    local.writeUInt16LE(nameBytes.length, 26);
    parts.push(local, nameBytes, data);
    const entry = Buffer.alloc(46);
    entry.writeUInt32LE(0x02014b50, 0);
    entry.writeUInt16LE(20, 4);
    entry.writeUInt16LE(20, 6);
    entry.writeUInt16LE(0x0800, 8);
    entry.writeUInt32LE(crc32(data), 16);
    entry.writeUInt32LE(data.length, 20);
    entry.writeUInt32LE(data.length, 24);
    entry.writeUInt16LE(nameBytes.length, 28);
    entry.writeUInt32LE(offset, 42);
    central.push(entry, nameBytes);
    offset += 30 + nameBytes.length + data.length;
  }

  const directory = Buffer.concat(central);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0);
  end.writeUInt16LE(entries.length, 8);
  end.writeUInt16LE(entries.length, 10);
  end.writeUInt32LE(directory.length, 12);
  end.writeUInt32LE(offset, 16);
  return Buffer.concat([...parts, directory, end]);
}

// A .dzi.zip as vips dzsave writes it: slide.dzi and slide_files/{level}/{column}_{row}.jpeg, 254 pixels plus one of overlap,
// and, as scanner exports do, a metadata file directly in slide_files/ (R1).
export async function dziZip(page: Page, width = 1500, height = 1000): Promise<Buffer> {
  const tileSize = 254;
  const overlap = 1;
  const top = Math.ceil(Math.log2(Math.max(width, height)));
  const jobs: { size: [number, number]; box: [number, number, number, number]; out: [number, number] }[] = [];
  const names: string[] = [];
  for (let level = 0; level <= top; level++) {
    const lw = Math.max(1, Math.ceil(width / 2 ** (top - level)));
    const lh = Math.max(1, Math.ceil(height / 2 ** (top - level)));
    const columns = Math.ceil(lw / tileSize);
    const rows = Math.ceil(lh / tileSize);
    for (let column = 0; column < columns; column++) {
      for (let row = 0; row < rows; row++) {
        const x = Math.max(0, column * tileSize - (column > 0 ? overlap : 0));
        const y = Math.max(0, row * tileSize - (row > 0 ? overlap : 0));
        const w = Math.min(lw, (column + 1) * tileSize + overlap) - x;
        const h = Math.min(lh, (row + 1) * tileSize + overlap) - y;
        const sx = width / lw;
        const sy = height / lh;
        jobs.push({ size: [lw, lh], box: [x * sx, y * sy, w * sx, h * sy], out: [w, h] });
        names.push(`slide_files/${level}/${column}_${row}.jpeg`);
      }
    }
  }

  const tiles = await tilesInPage(page, { width, height, photo: photoBase64(), jobs });
  const descriptor = `<?xml version="1.0" encoding="UTF-8"?><Image xmlns="http://schemas.microsoft.com/deepzoom/2008" Format="jpeg" Overlap="${overlap}" TileSize="${tileSize}"><Size Height="${height}" Width="${width}"/></Image>`;
  return storedZip([{ name: 'slide.dzi', data: Buffer.from(descriptor) }, { name: 'slide_files/metadata.xml', data: Buffer.from('<metadata/>') }, ...names.map((name, i) => ({ name, data: Buffer.from(tiles[i]!, 'base64') }))]);
}

// A tiled pyramid TIFF (three levels, 256 pixel JPEG tiles, YCbCr like Aperio files), as the browser reads it by ranges.
export async function pyramidTiff(page: Page, width = 1024, height = 768): Promise<Buffer> {
  const tile = 256;
  const levels = [1, 2, 4].map((f) => [Math.ceil(width / f), Math.ceil(height / f)] as const);
  const jobs: { size: [number, number]; box: [number, number, number, number]; out: [number, number] }[] = [];
  for (const [lw, lh] of levels) {
    for (let row = 0; row < Math.ceil(lh / tile); row++) {
      for (let column = 0; column < Math.ceil(lw / tile); column++) {
        const scale = width / lw;
        jobs.push({ size: [lw, lh], box: [column * tile * scale, row * tile * scale, tile * scale, tile * scale], out: [tile, tile] });
      }
    }
  }

  const jpegs = (await tilesInPage(page, { width, height, photo: photoBase64(), jobs })).map((b) => Buffer.from(b, 'base64'));
  const body: Buffer[] = [Buffer.alloc(8)];
  let position = 8;
  const put = (buffer: Buffer) => {
    const at = position;
    body.push(buffer);
    position += buffer.length;
    if (position % 2 === 1) {
      body.push(Buffer.alloc(1));
      position++;
    }

    return at;
  };

  const pages: { lw: number; lh: number; offsets: number[]; counts: number[] }[] = [];
  let next = 0;
  for (const [lw, lh] of levels) {
    const count = Math.ceil(lw / tile) * Math.ceil(lh / tile);
    const mine = jpegs.slice(next, next + count);
    next += count;
    pages.push({ lw, lh, offsets: mine.map(put), counts: mine.map((j) => j.length) });
  }

  const ifdAt: number[] = [];
  const ifds = pages.map((p, index) => {
    const offsets = Buffer.alloc(p.offsets.length * 4);
    p.offsets.forEach((o, i) => offsets.writeUInt32LE(o, i * 4));
    const counts = Buffer.alloc(p.counts.length * 4);
    p.counts.forEach((c, i) => counts.writeUInt32LE(c, i * 4));
    const bits = Buffer.from([8, 0, 8, 0, 8, 0]);
    const offsetsAt = put(offsets);
    const countsAt = put(counts);
    const bitsAt = put(bits);
    const description = Buffer.from(index === 0 ? `Aperio Image Library v11.2.1 ${p.lw}x${p.lh} (256x256) JPEG/YCC Q=85|AppMag = 20\0` : '\0');
    const descriptionAt = put(description);
    const entries: [number, number, number, number][] = [
      [256, 4, 1, p.lw], [257, 4, 1, p.lh], [258, 3, 3, bitsAt], [259, 3, 1, 7], [262, 3, 1, 6], [270, 2, description.length, descriptionAt],
      [277, 3, 1, 3], [284, 3, 1, 1], [322, 4, 1, tile], [323, 4, 1, tile], [324, 4, p.offsets.length, p.offsets.length === 1 ? p.offsets[0]! : offsetsAt],
      [325, 4, p.counts.length, p.counts.length === 1 ? p.counts[0]! : countsAt], [530, 3, 2, 2 | (2 << 16)],
    ];
    const ifd = Buffer.alloc(2 + entries.length * 12 + 4);
    ifd.writeUInt16LE(entries.length, 0);
    entries.forEach(([tag, type, count, value], i) => {
      const at = 2 + i * 12;
      ifd.writeUInt16LE(tag, at);
      ifd.writeUInt16LE(type, at + 2);
      ifd.writeUInt32LE(count, at + 4);
      ifd.writeUInt32LE(value, at + 8);
    });
    return ifd;
  });
  ifds.forEach((ifd) => ifdAt.push(put(ifd)));
  ifds.forEach((ifd, i) => ifd.writeUInt32LE(ifdAt[i + 1] ?? 0, ifd.length - 4));
  const header = Buffer.alloc(8);
  header.write('II', 0, 'ascii');
  header.writeUInt16LE(42, 2);
  header.writeUInt32LE(ifdAt[0]!, 4);
  const all = Buffer.concat([header, ...body.slice(1)]);
  ifds.forEach((ifd, i) => ifd.copy(all, ifdAt[i]!));
  return all;
}
