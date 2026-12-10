<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import { scopeHint, scopeLabel, stateLabel } from '../account/apiScopeText';
import { listOwnApiTokens, revokeOwnApiToken, type OwnApiTokenRow } from '../api/apiTokens';
import { formatShortDate, formatShortDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import ConfirmDialog from './ConfirmDialog.vue';

// ACCT1: "My API tokens": the tokens that act as the signed-in person, to recognise and revoke. Never the secret (the server does not have it, only a prefix).
// Making a token is the administrators' call (it has a step-up of its own), so this block only says whom to ask.
const { t, locale } = useI18n();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const tokens = ref<OwnApiTokenRow[]>([]);
const revoking = ref<OwnApiTokenRow | null>(null);
const errorKey = ref('');

async function load() {
  const result = await listOwnApiTokens();
  if (!result.ok) {
    status.value = 'error';
    return;
  }

  tokens.value = result.data;
  status.value = 'ready';
}

async function revoke() {
  const row = revoking.value;
  revoking.value = null;
  if (!row) return;
  errorKey.value = '';
  const result = await revokeOwnApiToken(row.id);
  if (!result.ok) {
    errorKey.value = errorMessageKey(result);
    // A token that is gone already (another tab, an administrator) is just gone from the list.
    if (result.status !== 404) return;
  }

  await load();
}

// A token an administrator made for this person: say that the administrator's script stops (and that the administrator is told).
const revokeText = (row: OwnApiTokenRow) =>
  row.createdBy ? t('security.tokens.revokeMadeByAdmin', { name: row.name, admin: row.createdBy }) : t('admin.apiTokens.revokeMessage', { name: row.name });
const when = (iso: string | null, empty: string) => (iso ? formatShortDate(iso, locale.value as Locale) : empty);
const used = (iso: string | null) => (iso ? formatShortDateTime(iso, locale.value as Locale) : t('admin.apiTokens.never'));
const scopeTitle = (list: readonly string[]) => list.map((s) => `${scopeLabel(s, t)}: ${scopeHint(s, t)}`).join('\n');

onMounted(load);
</script>

<template>
  <section class="grp" data-testid="security-tokens">
    <h2>{{ t('security.tokens.title') }}</h2>
    <div class="body">
      <p class="sub">{{ t('security.tokens.intro') }}</p>
      <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <p v-else-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
      <template v-else>
        <p v-if="errorKey" class="err" role="alert" data-testid="security-tokens-error">{{ t(errorKey) }}</p>
        <p v-if="tokens.length === 0" class="sub" data-testid="security-tokens-empty">{{ t('security.tokens.none') }}</p>
        <ul v-else class="tl">
          <li v-for="row in tokens" :key="row.id" :class="{ dim: row.state !== 'Active' }" data-testid="own-token-row">
            <div class="main">
              <b>{{ row.name }}</b>
              <code class="mono" data-testid="own-token-prefix">{{ row.displayPrefix }}…</code>
              <span class="st">{{ stateLabel(row.state, t) }}</span>
            </div>
            <div class="meta">
              <span v-if="row.createdBy" data-testid="own-token-created-by">{{ t('security.tokens.createdBy', { name: row.createdBy }) }}</span>
              <span :title="scopeTitle(row.scopes)">{{ row.scopes.map((s) => scopeLabel(s, t)).join(', ') }}</span>
              <span>{{ t('admin.apiTokens.col.expires') }}: {{ when(row.expiresOn, t('admin.apiTokens.noExpiry')) }}</span>
              <span>{{ t('admin.apiTokens.col.lastUsed') }}: {{ used(row.lastUsedOn) }}</span>
            </div>
            <button type="button" class="sbtn dng sm" data-testid="own-token-revoke" @click="revoking = row">{{ t('admin.apiTokens.revoke') }}</button>
          </li>
        </ul>
        <p class="hint" data-testid="security-tokens-hint">{{ t('security.tokens.create') }}</p>
      </template>
    </div>
    <ConfirmDialog
      v-if="revoking" :title="t('admin.apiTokens.revokeTitle')" :message="revokeText(revoking)"
      :confirm-label="t('admin.apiTokens.revoke')" @confirm="revoke" @cancel="revoking = null"
    />
  </section>
</template>

<style scoped>
.body { padding: 10px 14px 14px; }
.hint { font-size: 12.5px; color: var(--text-3); margin: 8px 0 0; }
.tl { list-style: none; margin: 0; padding: 0; }
.tl li { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 4px 12px; align-items: center; padding: 8px 0; border-top: 1px solid var(--line); }
.tl li:first-child { border-top: 0; }
.tl li.dim { opacity: .7; }
.main { display: flex; flex-wrap: wrap; gap: 4px 10px; align-items: baseline; min-width: 0; }
.main b { overflow-wrap: anywhere; }
.meta { grid-column: 1; display: flex; flex-wrap: wrap; gap: 2px 14px; font-size: 12.5px; color: var(--text-3); }
.tl li > button { grid-column: 2; grid-row: 1 / span 2; }
.st { font-size: 12px; color: var(--text-3); }
</style>
