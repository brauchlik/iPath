import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { afterEach, describe, expect, it } from 'vitest';
import { checkI18n } from '../../scripts/check-i18n.mjs';

const uiRoot = resolve(import.meta.dirname, '..', '..');
const script = join(uiRoot, 'scripts', 'check-i18n.mjs');
const roots: string[] = [];

function fixture(files: Record<string, string>): string {
  const root = mkdtempSync(join(tmpdir(), 'ipath-i18n-'));
  roots.push(root);
  for (const [path, content] of Object.entries(files)) {
    const full = join(root, path);
    mkdirSync(resolve(full, '..'), { recursive: true });
    writeFileSync(full, content);
  }
  return root;
}

const page = `<script setup lang="ts">const { t } = useI18n();</script>
<template><h1>{{ t('account.login.title') }}</h1><p>{{ t('common.back') }}</p></template>`;
const en = JSON.stringify({ 'account.login.title': 'Sign in', 'common.back': 'Back' });

afterEach(() => {
  for (const root of roots.splice(0)) rmSync(root, { recursive: true, force: true });
});

describe('checkI18n', () => {
  it('checkI18n_TheRealProject_Passes', () => {
    const result = checkI18n(uiRoot);

    expect(result.errors).toEqual([]);
    expect(result.usedCount).toBeGreaterThan(50);
  });

  it('checkI18n_KeyMissingInEnglish_FailsAndTheScriptExitsWithOne', () => {
    const root = fixture({
      'src/pages/Login.vue': page.replace("t('common.back')", "t('common.forgotten')"),
      'src/locales/en.json': en,
    });

    expect(checkI18n(root).errors).toEqual(['missing in en.json: "common.forgotten" (used in src/pages/Login.vue)']);
    const run = spawnSync(process.execPath, [script, root], { encoding: 'utf8' });
    expect(run.status).toBe(1);
    expect(run.stderr).toContain('common.forgotten');
  });

  it.each([
    ["t('acount.login.title')", 'acount.login.title'],
    ["$t('acount.login.title')", 'acount.login.title'],
    ["te('Common.back')", 'Common.back'],
    ['<i18n-t keypath="acount.login.title" />', 'acount.login.title'],
  ])('checkI18n_MisspelledKeyGroup_%s_Fails', (call, key) => {
    const root = fixture({
      'src/pages/Login.vue': page.replace("t('account.login.title')", call),
      'src/locales/en.json': en,
    });

    expect(checkI18n(root).errors).toEqual([`missing in en.json: "${key}" (used in src/pages/Login.vue)`]);
  });

  it('checkI18n_KeysMissingInOtherLanguages_ListedButPasses', () => {
    const root = fixture({
      'src/pages/Login.vue': page,
      'src/locales/en.json': en,
      'src/locales/de.json': JSON.stringify({ '_meta.status': 'draft', 'account.login.title': 'Anmelden' }),
      'src/locales/fr.json': JSON.stringify({ '_meta.status': 'draft' }),
    });

    const result = checkI18n(root);

    expect(result.errors).toEqual([]);
    expect(result.missing).toEqual({ de: ['common.back'], fr: ['account.login.title', 'common.back'] });
    const run = spawnSync(process.execPath, [script, root], { encoding: 'utf8' });
    expect(run.status).toBe(0);
    expect(run.stdout).toContain('de.json lacks "common.back"');
  });

  it('checkI18n_KeyIsPrefixOfAnother_Fails', () => {
    const root = fixture({
      'src/pages/Login.vue': page,
      'src/locales/en.json': JSON.stringify({ 'account.login.title': 'Sign in', 'account.login': 'x', 'common.back': 'Back' }),
    });

    expect(checkI18n(root).errors).toEqual(['en.json: a key is the prefix of another: account.login / account.login.title']);
  });

  it('checkI18n_KeyBuiltAtRunTime_Fails', () => {
    const root = fixture({
      'src/pages/Login.vue': page.replace("t('common.back')", 't(`common.${name}`)'),
      'src/locales/en.json': en,
    });

    expect(checkI18n(root).errors).toEqual([
      'src/pages/Login.vue: builds a key at run time; write keys out literally so this check can see them',
    ]);
  });

  it('checkI18n_NestedValue_Fails', () => {
    const root = fixture({
      'src/pages/Login.vue': page,
      'src/locales/en.json': JSON.stringify({ 'account.login.title': 'Sign in', 'common.back': 'Back', common: { x: 'y' } }),
    });

    expect(checkI18n(root).errors.some((e) => e.includes('"common" must be a string'))).toBe(true);
  });
});
