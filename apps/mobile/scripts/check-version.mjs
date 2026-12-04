// The version check of the app: package.json holds the one version (X.Y.Z, minor and patch below 100, because versionCode = major*10000 + minor*100 + patch),
// and android/app/build.gradle derives versionName and versionCode from it. Fails when the version is malformed, when build.gradle has a literal
// versionName/versionCode in any form, or when the real assignments (read from package.json, computed from major/minor/patch) are missing. Comments in build.gradle are ignored. Usage: node scripts/check-version.mjs [package.json] [build.gradle]
import { readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(join(fileURLToPath(import.meta.url), '..', '..'));
const packagePath = process.argv[2] ?? join(root, 'package.json');
const gradlePath = process.argv[3] ?? join(root, 'android', 'app', 'build.gradle');
const errors = [];

const { version } = JSON.parse(readFileSync(packagePath, 'utf8'));
const parts = typeof version === 'string' ? /^(\d+)\.(\d+)\.(\d+)$/.exec(version) : null;
if (!parts) {
  errors.push(`package.json: version must be X.Y.Z (digits only), found ${JSON.stringify(version)}`);
} else if (Number(parts[2]) >= 100 || Number(parts[3]) >= 100) {
  errors.push(`package.json: version ${version} has a minor or patch number of 100 or more (versionCode = major*10000 + minor*100 + patch)`);
}

// Comments are removed first (string-aware), so text inside a comment can neither satisfy a rule nor hide a literal.
function stripComments(text) {
  let out = '';
  for (let i = 0; i < text.length; ) {
    const c = text[i];
    if (c === '"' || c === "'") {
      let j = i + 1;
      while (j < text.length && text[j] !== c && text[j] !== '\n') j += text[j] === '\\' ? 2 : 1;
      out += text.slice(i, j + 1);
      i = j + 1;
    } else if (text.startsWith('//', i)) {
      while (i < text.length && text[i] !== '\n') i++;
    } else if (text.startsWith('/*', i)) {
      const end = text.indexOf('*/', i + 2);
      const stop = end < 0 ? text.length : end + 2;
      out += text.slice(i, stop).replace(/[^\n]/g, ' ');
      i = stop;
    } else {
      out += c;
      i++;
    }
  }
  return out;
}

const gradle = stripComments(readFileSync(gradlePath, 'utf8'));

// 1. No literal versionName/versionCode in any form: `versionCode 4`, `versionCode = 4`, `versionCode(4)`, `versionName "x"`, `versionName = 'x'`.
gradle.split('\n').forEach((line, index) => {
  if (/\bversion(Name|Code)\b\s*(=|\()?\s*["'\d]/.test(line)) {
    errors.push(`build.gradle line ${index + 1}: a literal ${line.trim()}; versionName and versionCode come from package.json`);
  }
});

// 2. The real assignments: versionName is a variable read from package.json "version"; versionCode is a variable computed from major/minor/patch.
const identifier = String.raw`([A-Za-z_]\w*)`;
const nameVar = new RegExp(String.raw`\bversionName\s*(?:=|\()?\s*${identifier}\s*\)?\s*$`, 'm').exec(gradle)?.[1];
const codeVar = new RegExp(String.raw`\bversionCode\s*(?:=|\()?\s*${identifier}\s*\)?\s*$`, 'm').exec(gradle)?.[1];
const reads = /\bfile\(\s*["'][^"']*package\.json["']\s*\)/.test(gradle) && /\bJsonSlurper\b/.test(gradle);
if (!nameVar) {
  errors.push('build.gradle: versionName must be assigned a variable (versionName <variable>)');
} else if (!reads || !new RegExp(String.raw`\b${nameVar}\s*=\s*new\s+JsonSlurper\(\)\s*\.parse\(\s*\w+\s*\)\s*\.version\b`).test(gradle)) {
  errors.push(`build.gradle: versionName variable '${nameVar}' is not assigned from the "version" of package.json (new JsonSlurper().parse(file('.../package.json')).version)`);
}
if (!codeVar) {
  errors.push('build.gradle: versionCode must be assigned a variable (versionCode <variable>)');
} else {
  const longVar = new RegExp(String.raw`\b${codeVar}\s*=\s*${identifier}\s*$`, 'm').exec(gradle)?.[1];
  const formula = longVar
    ? new RegExp(String.raw`\b${longVar}\s*=\s*(\w+)\s*\*\s*10000\s*\+\s*(\w+)\s*\*\s*100\s*\+\s*(\w+)\s*$`, 'm').exec(gradle)
    : null;
  if (!formula) {
    errors.push(`build.gradle: versionCode variable '${codeVar}' is not computed as major*10000 + minor*100 + patch`);
  }
}

if (errors.length > 0) {
  console.error(`App version check failed:\n  ${errors.join('\n  ')}`);
  process.exit(1);
}
console.log(`App version check passed (${version}).`);
