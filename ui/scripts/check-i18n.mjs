// The key check (concept 25 §3): fails when code uses a key that en.json lacks, lists keys missing in other languages
// (they fall back to English). Part of `npm run lint` and `npm run build`. Usage: node scripts/check-i18n.mjs [root]
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const keyGroups = ['common', 'account', 'news', 'shell', 'dev', 'error', 'content', 'security'];
const literalKey = new RegExp(`(['"\`])((?:${keyGroups.join('|')})\\.[A-Za-z0-9_.]+)\\1`, 'g');
// Whatever its group: a typo in the first part ('acount.…') must fail too, not slip past the group filter above.
const calledKey = /(?<![\w$])(?:\$t|te|t)\(\s*(['"])([^'"\n]+)\1/g;
const keypathKey = /\bkeypath="([^"]+)"/g;
const dynamicKey =/\b(?:t|te|\$t)\(\s*`[^`]*\$\{/g;
const placeholder = /\{(\w+)\}/g;

function sourceFiles(dir) {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) {
      return name === 'locales' ? [] : sourceFiles(path);
    }

    return /\.(ts|vue)$/.test(name) ? [path] : [];
  });
}

function readLocale(path, errors) {
  let json;
  try {
    json = JSON.parse(readFileSync(path, 'utf8'));
  } catch (e) {
    errors.push(`${path}: not valid JSON (${e.message})`);
    return {};
  }

  if (typeof json !== 'object' || json === null || Array.isArray(json)) {
    errors.push(`${path}: must be one flat JSON object`);
    return {};
  }

  const messages = {};
  for (const [key, value] of Object.entries(json)) {
    if (key.startsWith('_meta.')) {
      continue;
    }

    if (typeof value !== 'string') {
      errors.push(`${path}: "${key}" must be a string (the files are flat)`);
      continue;
    }

    messages[key] = value;
  }

  return messages;
}

function prefixCollisions(keys) {
  const sorted = [...keys].sort();
  const collisions = [];
  for (let i = 0; i < sorted.length - 1; i++) {
    if (sorted[i + 1].startsWith(`${sorted[i]}.`)) {
      collisions.push(`${sorted[i]} / ${sorted[i + 1]}`);
    }
  }

  return collisions;
}

const placeholders = (text) => [...text.matchAll(placeholder)].map((m) => m[1]).sort().join(',');

export function checkI18n(root) {
  const errors = [];
  const listed = [];
  const localeDir = join(root, 'src', 'locales');
  const languages = readdirSync(localeDir).filter((f) => f.endsWith('.json')).map((f) => f.slice(0, -5));
  const locales = Object.fromEntries(languages.map((l) => [l, readLocale(join(localeDir, `${l}.json`), errors)]));
  const en = locales.en ?? {};
  if (!locales.en) {
    errors.push('src/locales/en.json is missing; it is the source language');
  }

  for (const [language, messages] of Object.entries(locales)) {
    for (const collision of prefixCollisions(Object.keys(messages))) {
      errors.push(`${language}.json: a key is the prefix of another: ${collision}`);
    }
  }

  const used = new Map();
  for (const file of sourceFiles(join(root, 'src'))) {
    const text = readFileSync(file, 'utf8');
    const name = relative(root, file).replaceAll('\\', '/');
    for (const match of text.matchAll(literalKey)) {
      if (!used.has(match[2])) used.set(match[2], name);
    }
    for (const match of text.matchAll(calledKey)) {
      if (!used.has(match[2])) used.set(match[2], name);
    }
    for (const match of text.matchAll(keypathKey)) {
      if (!used.has(match[1])) used.set(match[1], name);
    }

    if (dynamicKey.test(text)) {
      errors.push(`${name}: builds a key at run time; write keys out literally so this check can see them`);
    }
    dynamicKey.lastIndex = 0;
  }

  for (const [key, file] of used) {
    if (!(key in en)) {
      errors.push(`missing in en.json: "${key}" (used in ${file})`);
    }
  }

  const unused = Object.keys(en).filter((key) => !used.has(key));
  const missing = {};
  for (const language of languages.filter((l) => l !== 'en')) {
    const messages = locales[language];
    missing[language] = Object.keys(en).filter((key) => !(key in messages));
    for (const key of missing[language]) {
      listed.push(`${language}.json lacks "${key}" (falls back to English)`);
    }

    for (const key of Object.keys(messages).filter((k) => !(k in en))) {
      listed.push(`${language}.json has "${key}", which en.json does not (ignored)`);
    }

    for (const key of Object.keys(messages).filter((k) => k in en && placeholders(messages[k]) !== placeholders(en[k]))) {
      listed.push(`${language}.json "${key}" has other placeholders than en.json`);
    }
  }

  for (const key of unused) {
    listed.push(`en.json "${key}" is not used in the code`);
  }

  return { errors, listed, missing, unused, usedCount: used.size };
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const root = resolve(process.argv[2] ?? join(fileURLToPath(import.meta.url), '..', '..'));
  const result = checkI18n(root);
  for (const line of result.listed) console.log(`i18n: ${line}`);
  for (const line of result.errors) console.error(`i18n error: ${line}`);
  console.log(`i18n: ${result.usedCount} keys used, ${result.errors.length} errors, ${result.listed.length} listed`);
  process.exitCode = result.errors.length > 0 ? 1 : 0;
}
