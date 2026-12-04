// The key check for the app's own strings (mobile.*): every key used in src exists in en.json, de.json and fr.json have the same keys and
// placeholders. The shared components' strings (shell.*, common.*) are checked by ui/scripts/check-i18n.mjs. Usage: node scripts/check-i18n.mjs
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(join(fileURLToPath(import.meta.url), '..', '..'));
const used = /['"`](mobile\.[A-Za-z0-9_.]+)['"`]/g;
const placeholder = /\{(\w+)\}/g;

const sources = (dir) => readdirSync(dir).flatMap((name) => {
  const path = join(dir, name);
  if (statSync(path).isDirectory()) return name === 'locales' ? [] : sources(path);
  return /\.(ts|vue)$/.test(name) ? [path] : [];
});

const read = (language) => JSON.parse(readFileSync(join(root, 'src', 'locales', `${language}.json`), 'utf8'));
const locales = { en: read('en'), de: read('de'), fr: read('fr') };
const placeholders = (text) => [...text.matchAll(placeholder)].map((m) => m[1]).sort().join(',');
const errors = [];

const keys = new Set();
for (const file of sources(join(root, 'src'))) {
  for (const match of readFileSync(file, 'utf8').matchAll(used)) keys.add(match[1]);
}

for (const key of keys) {
  if (!(key in locales.en)) errors.push(`missing in en.json: ${key}`);
}

for (const key of Object.keys(locales.en)) {
  if (!keys.has(key)) errors.push(`en.json has an unused key: ${key}`);
  for (const language of ['de', 'fr']) {
    if (!(key in locales[language])) errors.push(`${language}.json lacks ${key}`);
    else if (placeholders(locales[language][key]) !== placeholders(locales.en[key])) errors.push(`${language}.json ${key} has other placeholders than en.json`);
  }
}

for (const language of ['de', 'fr']) {
  for (const key of Object.keys(locales[language])) {
    if (!(key in locales.en)) errors.push(`${language}.json has ${key}, which en.json does not`);
  }
}

for (const line of errors) console.error(`i18n error: ${line}`);
console.log(`i18n (app): ${keys.size} keys used, ${errors.length} errors`);
process.exitCode = errors.length > 0 ? 1 : 0;
