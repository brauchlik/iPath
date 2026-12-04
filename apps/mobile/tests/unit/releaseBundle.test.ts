import { mkdtempSync, readdirSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { build } from 'vite';
import { afterAll, describe, expect, it } from 'vitest';

// MOB7B review S3: what the test builds have must not be in the production bundle. This builds the real app (the real vite config, a throw-away output folder) in the production
// mode and in the debug-APK mode and reads the files: the debug words and modules are absent from the first and present in the second (so the check can see them at all).
// It fails for a static import of the diagnostics module and for the debug flag being on in production, which a pin on the source text does not catch.
const root = fileURLToPath(new URL('../..', import.meta.url));
const out = mkdtempSync(join(tmpdir(), 'ipath-bundle-'));

// Words that only the test builds carry: the reason texts, the settings line, the module's names, the lock and wipe fields of the older debug settings.
const debugOnly = ['address refused', 'not a picture', 'Last picture error', 'installPictureDiagnostics', 'lastPictureError', 'describeAttempts', 'debug-lock', 'debug-wipe'];

async function bundle(mode: string): Promise<{ text: string; files: string[] }> {
  const outDir = join(out, mode);
  await build({ root, mode, logLevel: 'silent', build: { outDir, emptyOutDir: true, reportCompressedSize: false } });
  const files = readdirSync(outDir, { recursive: true, encoding: 'utf8' }).filter((name) => /\.(js|css|html)$/.test(name));
  return { files, text: files.map((name) => readFileSync(join(outDir, name), 'utf8')).join('\n') };
}

afterAll(() => rmSync(out, { recursive: true, force: true }));

describe('the production bundle', () => {
  it('production_HasNoDebugWordsAndNoDiagnosticsChunk', async () => {
    const { text, files } = await bundle('production');
    expect(debugOnly.filter((word) => text.includes(word))).toEqual([]);
    expect(files.filter((name) => /pictureDiagnostics|DebugSettings/.test(name))).toEqual([]);
  }, 120_000);

  it('debugApk_HasThem_SoTheCheckAboveCanSeeThem', async () => {
    const { text } = await bundle('debugapk');
    expect(debugOnly.filter((word) => !text.includes(word))).toEqual([]);
  }, 120_000);
});
