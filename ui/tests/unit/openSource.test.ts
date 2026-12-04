import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { openSourceEntries } from '../../src/content/openSource';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';

// ABOUT2 (six boxes since ABOUT3): the "Open-source software" boxes of the About page are a short list of the most important projects, not every dependency (that is
// THIRD-PARTY-NOTICES.md). The test checks that each box is complete and that a package a box names exists in a manifest.

const repo = (path: string) => readFileSync(fileURLToPath(new URL(`../../../${path}`, import.meta.url)), 'utf8');

const npmDependencies = (path: string) => Object.keys((JSON.parse(repo(path)) as { dependencies: Record<string, string> }).dependencies);
const nugetPackages = [...repo('Directory.Packages.props').matchAll(/<PackageVersion\s+Include="([^"]+)"/g)].map((m) => m[1] as string);
const manifests = new Set([...npmDependencies('ui/package.json'), ...npmDependencies('apps/mobile/package.json'), ...nugetPackages]);

describe('the open-source boxes of the About page', () => {
  it('gives every box a name, a licence, an https link, an icon and a sentence in en, de and fr', () => {
    expect(openSourceEntries.length).toBeGreaterThan(0);
    for (const entry of openSourceEntries) {
      expect(entry.name.trim(), 'name').not.toBe('');
      expect(entry.licence.trim(), `${entry.name} licence`).not.toBe('');
      expect(entry.url, `${entry.name} link`).toMatch(/^https:\/\/[^\s]+$/);
      expect(entry.icon, `${entry.name} icon`).toBeTruthy();
      for (const [lang, texts] of Object.entries({ en, de, fr }) as [string, Record<string, string>][]) {
        expect(texts[entry.use], `${entry.name} sentence ${entry.use} in ${lang}`).toBeTruthy();
      }
    }
  });

  it('names only packages that a manifest has (ui, mobile app, Directory.Packages.props)', () => {
    const gone = openSourceEntries.flatMap((e) => e.packages).filter((name) => !manifests.has(name));
    expect(gone, `in the list, but in no manifest: ${gone.join(', ')}`).toEqual([]);
  });

  it('has the six boxes: .NET, PostgreSQL, Wolverine, Vue, OpenSeadragon, LHC-Forms (Magick.NET / ImageMagick is deliberately not a box)', () => {
    const names = openSourceEntries.map((e) => e.name);
    expect(names).toEqual(['.NET / ASP.NET Core', 'PostgreSQL', 'Wolverine', 'Vue', 'OpenSeadragon', 'LHC-Forms']);
    expect(openSourceEntries.flatMap((e) => e.packages)).toContain('WolverineFx');
    expect(names.some((n) => n.includes('Magick'))).toBe(false);
  });

  it('has no project twice and no package twice', () => {
    const names = openSourceEntries.map((e) => e.name);
    expect(names.filter((name, i) => names.indexOf(name) !== i)).toEqual([]);
    const packages = openSourceEntries.flatMap((e) => e.packages);
    expect(packages.filter((name, i) => packages.indexOf(name) !== i)).toEqual([]);
  });
});

// ABOUT3: a logo is in a box only where the project allows it (THIRD-PARTY-NOTICES.md, "Project logos"); the files are bundled, small and passive.
describe('the project logos of the boxes', () => {
  const logoPath = (file: string) => fileURLToPath(new URL(`../../src/assets/oss/${file}`, import.meta.url));
  const withLogo = openSourceEntries.filter((e) => e.logo);
  const notices = repo('THIRD-PARTY-NOTICES.md');
  const logoSection = notices.slice(notices.indexOf('## Project logos')).split(/\n## /)[0] ?? '';

  it('has at least one logo, and every logo file exists, is small (SVG below 40 KB, PNG below 150 KB) and is not used twice', () => {
    expect(withLogo.map((e) => e.name).sort()).toEqual(['.NET / ASP.NET Core', 'OpenSeadragon', 'PostgreSQL', 'Vue', 'Wolverine']);
    for (const entry of withLogo) {
      expect(existsSync(logoPath(entry.logo as string)), `${entry.name}: ${entry.logo} is missing`).toBe(true);
      // The Wolverine logo is a 500x500 PNG of 129 KB, kept byte for byte as the project publishes it; every SVG is far below 40 KB.
      const limit = (entry.logo as string).endsWith('.svg') ? 40 * 1024 : 150 * 1024;
      expect(statSync(logoPath(entry.logo as string)).size, `${entry.logo} size`).toBeLessThan(limit);
      expect(entry.logo, `${entry.name} logo type`).toMatch(/\.(svg|png)$/);
    }
    const files = withLogo.map((e) => e.logo);
    expect(files.filter((f, i) => files.indexOf(f) !== i)).toEqual([]);
  });

  it('keeps the PNG files real PNGs', () => {
    for (const entry of withLogo.filter((e) => e.logo?.endsWith('.png'))) {
      expect([...readFileSync(logoPath(entry.logo as string)).subarray(0, 8)], `${entry.logo} signature`).toEqual([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
    }
  });

  it('keeps the SVG files passive: no script, no event handler, no foreignObject, no link to http(s)', () => {
    for (const entry of withLogo.filter((e) => e.logo?.endsWith('.svg'))) {
      const svg = readFileSync(logoPath(entry.logo as string), 'utf8');
      expect(svg, entry.logo).toMatch(/^\s*(<\?xml[^>]*\?>\s*)?<svg[\s>]/);
      expect(svg, `${entry.logo} script`).not.toMatch(/<script/i);
      expect(svg, `${entry.logo} event handler`).not.toMatch(/\son[a-z]+\s*=/i);
      expect(svg, `${entry.logo} foreignObject`).not.toMatch(/<foreignObject/i);
      expect(svg, `${entry.logo} href`).not.toMatch(/href\s*=\s*["']?\s*https?:/i);
      expect(svg, `${entry.logo} external reference`).not.toMatch(/url\(\s*["']?https?:/i);
      expect(svg, `${entry.logo} import`).not.toMatch(/@import/i);
      expect(svg, `${entry.logo} DOCTYPE or entity (external DTD)`).not.toMatch(/<!(DOCTYPE|ENTITY)/i);
    }
  });

  it('names every project that has a logo in the "Project logos" section of the notices, with a source link and the trademark line', () => {
    expect(logoSection, 'section "Project logos"').toContain('## Project logos');
    for (const entry of withLogo) {
      const block = logoSection.split(/\n### /).find((b) => b.startsWith(`${entry.name} (`)) ?? '';
      expect(block, `${entry.name} has no part in "Project logos"`).not.toBe('');
      expect(block, `${entry.name} file`).toContain(`ui/src/assets/oss/${entry.logo}`);
      expect(block, `${entry.name} source`).toMatch(/Source: https:\/\/\S+/);
      expect(block, `${entry.name} terms`).toMatch(/Terms: /);
      expect(block, `${entry.name} trademark line`).toContain('Trademark of its owner, shown to identify the project; no endorsement.');
    }
  });

  it('keeps no logo file that no box uses', () => {
    const used = new Set(withLogo.map((e) => e.logo));
    const dir = fileURLToPath(new URL('../../src/assets/oss/', import.meta.url));
    const unused = readdirSync(dir).filter((f) => !used.has(f));
    expect(unused, `logo files that no box uses: ${unused.join(', ')}`).toEqual([]);
  });
});

describe('the About and Help pages', () => {
  // The text of an admin page reaches the screen through MarkdownView only (the one renderer with the one sanitiser, ct1Markdown.test.ts).
  it('add no v-html of their own', () => {
    for (const file of ['src/pages/InfoPage.vue', 'src/components/InfoBody.vue', 'src/components/OpenSourceSection.vue', 'src/components/OpenSourceIcon.vue', 'src/components/ContentBody.vue']) {
      const text = readFileSync(fileURLToPath(new URL(`../../${file}`, import.meta.url)), 'utf8');
      expect(text, file).not.toContain('v-html');
    }
  });
});
