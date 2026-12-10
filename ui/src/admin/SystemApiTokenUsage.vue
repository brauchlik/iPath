<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getApiTokenLog, getApiTokenUsage, type ApiTokenLogPage, type ApiTokenUsage, type ApiTokenUsageRow, type UsagePeriod } from '../api/apiTokens';
import ModalDialog from '../components/ModalDialog.vue';
import { formatShortDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';

// TOKEN3: how the API tokens are used, for system admins (read only). A period switch (7, 30 or 90 days), the counts per token (reads, writes, refused)
// with a total row, and a click on a row opens that token's log, newest first, in pages. A token with no call in the period is marked "unused" so an
// admin sees what can be revoked; nothing is revoked by itself. The server decides every call.
const { t, locale } = useI18n();
const periods: readonly UsagePeriod[] = ['7d', '30d', '90d'];
const periodKeys: Readonly<Record<UsagePeriod, string>> = {
  '7d': 'admin.apiTokens.usage.period.7d',
  '30d': 'admin.apiTokens.usage.period.30d',
  '90d': 'admin.apiTokens.usage.period.90d',
};
const kindKeys: Readonly<Record<string, string>> = {
  Used: 'admin.apiTokens.log.kind.Used',
  Refused: 'admin.apiTokens.log.kind.Refused',
  Change: 'admin.apiTokens.log.kind.Change',
};
const stateKeys: Readonly<Record<string, string>> = {
  Active: 'admin.apiTokens.state.Active',
  Expired: 'admin.apiTokens.state.Expired',
  Revoked: 'admin.apiTokens.state.Revoked',
  Dormant: 'admin.apiTokens.state.Dormant',
};
const pageSize = 20;

const period = ref<UsagePeriod>('7d');
const status = ref<'loading' | 'ready' | 'error'>('loading');
const usage = ref<ApiTokenUsage | null>(null);

const opened = ref<ApiTokenUsageRow | null>(null);
const logStatus = ref<'loading' | 'ready' | 'error'>('loading');
const log = ref<ApiTokenLogPage | null>(null);
const pages = computed(() => Math.max(1, Math.ceil((log.value?.totalCount ?? 0) / pageSize)));

async function load() {
  const result = await getApiTokenUsage(period.value);
  if (result.ok) {
    usage.value = result.data;
    status.value = 'ready';
  } else {
    status.value = 'error';
  }
}

async function choose(next: UsagePeriod) {
  period.value = next;
  await load();
}

async function openLog(row: ApiTokenUsageRow) {
  opened.value = row;
  await loadLog(1);
}

async function loadLog(page: number) {
  if (!opened.value) return;
  logStatus.value = 'loading';
  const result = await getApiTokenLog(opened.value.id, page, pageSize);
  if (result.ok) {
    log.value = result.data;
    logStatus.value = 'ready';
  } else {
    logStatus.value = 'error';
  }
}

const lastUsed = (iso: string | null) => (iso ? formatShortDateTime(iso, locale.value as Locale) : t('admin.apiTokens.never'));
const stateText = (state: string) => (stateKeys[state] ? t(stateKeys[state]) : state);
const kindText = (kind: string) => (kindKeys[kind] ? t(kindKeys[kind]) : kind);

// What a log line says: the call (method and route pattern), the refusal reason, or what the change touched. Ids and route patterns only.
function what(row: ApiTokenLogPage['items'][number]): string {
  if (row.kind === 'Change') return `${t('admin.apiTokens.log.change', { action: row.action ?? '', type: row.objectType ?? '' })} ${row.objectId ?? ''}`.trim();
  if (row.kind === 'Refused') return row.reason ?? '';
  return `${row.method ?? ''} ${row.route ?? ''}`.trim();
}

onMounted(load);
</script>

<template>
  <div class="usage" data-testid="token-usage">
    <div class="shead">
      <h3>{{ t('admin.apiTokens.usage.title') }}</h3>
      <div class="periods" role="group" :aria-label="t('admin.apiTokens.usage.periodLabel')">
        <button v-for="p in periods" :key="p" type="button" class="sbtn sm" :class="{ pri: p === period }" :aria-pressed="p === period" :data-testid="`usage-period-${p}`" @click="choose(p)">{{ t(periodKeys[p]) }}</button>
      </div>
    </div>
    <p class="intro">{{ t('admin.apiTokens.usage.intro') }}</p>
    <p v-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <p v-else-if="!usage || usage.rows.length === 0" class="intro" data-testid="usage-empty">{{ t('admin.apiTokens.usage.empty') }}</p>
    <div v-else class="scrollx">
      <table class="admintable" data-testid="usage-table">
        <thead>
          <tr>
            <th scope="col">{{ t('admin.apiTokens.col.name') }}</th>
            <th scope="col">{{ t('admin.apiTokens.col.actsAs') }}</th>
            <th scope="col">{{ t('admin.apiTokens.col.createdBy') }}</th>
            <th scope="col">{{ t('admin.apiTokens.col.lastUsed') }}</th>
            <th scope="col" class="num">{{ t('admin.apiTokens.usage.col.reads') }}</th>
            <th scope="col" class="num">{{ t('admin.apiTokens.usage.col.writes') }}</th>
            <th scope="col" class="num">{{ t('admin.apiTokens.usage.col.refused') }}</th>
            <th scope="col">{{ t('admin.apiTokens.col.state') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in usage.rows" :key="row.id" class="click" :class="{ dim: row.state === 'Revoked' || row.state === 'Expired' }" :data-token="row.id" data-testid="usage-row" @click="openLog(row)">
            <td><button type="button" class="link" :aria-label="t('admin.apiTokens.usage.open', { name: row.name })" @click.stop="openLog(row)"><b>{{ row.name }}</b></button></td>
            <td class="nw">{{ row.actsAs.displayName ?? '–' }}</td>
            <td class="nw">{{ row.createdBy.displayName ?? '–' }}</td>
            <td class="nw">{{ lastUsed(row.lastUsedOn) }}</td>
            <td class="num" data-testid="usage-reads">{{ row.reads }}</td>
            <td class="num" data-testid="usage-writes">{{ row.writes }}</td>
            <td class="num" data-testid="usage-refused">{{ row.refused }}</td>
            <td class="nw">
              {{ stateText(row.state) }}
              <span v-if="row.unused" class="chip" :title="t('admin.apiTokens.usage.unusedHint')" data-testid="usage-unused">{{ t('admin.apiTokens.usage.unused') }}</span>
            </td>
          </tr>
        </tbody>
        <tfoot>
          <tr data-testid="usage-total">
            <th scope="row" colspan="4">{{ t('admin.apiTokens.usage.total') }}</th>
            <td class="num">{{ usage.total.reads }}</td>
            <td class="num">{{ usage.total.writes }}</td>
            <td class="num">{{ usage.total.refused }}</td>
            <td />
          </tr>
        </tfoot>
      </table>
    </div>

    <ModalDialog v-if="opened" wide :title="t('admin.apiTokens.log.title', { name: opened.name })" @close="opened = null; log = null">
      <div data-testid="token-log">
        <p class="hint">{{ t('admin.apiTokens.log.intro') }}</p>
        <p v-if="logStatus === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
        <p v-else-if="logStatus === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
        <p v-else-if="!log || log.items.length === 0" class="hint" data-testid="log-empty">{{ t('admin.apiTokens.log.empty') }}</p>
        <div v-else class="scrollx">
          <table class="admintable">
            <thead>
              <tr>
                <th scope="col">{{ t('admin.apiTokens.log.col.time') }}</th>
                <th scope="col">{{ t('admin.apiTokens.log.col.what') }}</th>
                <th scope="col">{{ t('admin.apiTokens.log.col.result') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="row in log.items" :key="row.id" data-testid="log-row">
                <td class="nw">{{ formatShortDateTime(row.occurredOn, locale as Locale) }}</td>
                <td class="mono">{{ what(row) }}</td>
                <td class="nw">{{ kindText(row.kind) }}<template v-if="row.status !== null"> · {{ row.status }}</template></td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
      <template #footer="{ close }">
        <template v-if="log && log.totalCount > pageSize">
          <button type="button" class="sbtn sm" :disabled="log.page <= 1" data-testid="log-newer" @click="loadLog(log.page - 1)">{{ t('admin.apiTokens.log.prev') }}</button>
          <span class="hint">{{ t('admin.apiTokens.log.page', { page: log.page, pages }) }}</span>
          <button type="button" class="sbtn sm" :disabled="log.page >= pages" data-testid="log-older" @click="loadLog(log.page + 1)">{{ t('admin.apiTokens.log.next') }}</button>
        </template>
        <button type="button" class="sbtn" @click="close()">{{ t('common.close') }}</button>
      </template>
    </ModalDialog>
  </div>
</template>

<style scoped>
.usage { border-top: 1px solid var(--line); margin-top: 8px; }
.shead { padding: 10px 14px; display: flex; align-items: center; gap: 14px; }
.shead h3 { margin: 0; margin-right: auto; font-size: 14px; font-weight: 600; }
.periods { display: flex; gap: 6px; }
.periods .sbtn { margin: 0; }
.intro { margin: 0; padding: 4px 14px 12px; font-size: 13px; color: var(--text-2); }
.hint { margin: 0 0 8px; color: var(--text-3); font-size: 12.5px; }
.scrollx { position: relative; overflow-x: auto; }
.nw { white-space: nowrap; }
.num { text-align: right; font-variant-numeric: tabular-nums; }
.mono { font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; word-break: break-all; }
.dim { color: var(--text-3); }
.click { cursor: pointer; }
.link { background: none; border: 0; padding: 0; font: inherit; color: inherit; cursor: pointer; text-align: left; }
.chip { display: inline-block; margin-left: 6px; padding: 1px 7px; border: 1px solid var(--line); border-radius: 10px; font-size: 12px; white-space: nowrap; }
tfoot th, tfoot td { font-weight: 600; border-top: 1px solid var(--line); }
</style>
