<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { ipathUserKey } from '../content/personCard';
import { formatShortDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { countMailLog, searchMailLog, type MailLogRow } from '../api/mail';
import type { GridRequest } from '../api/admin';
import AdminGrid, { type ChipCounts } from './AdminGrid.vue';
import type { GridHandle } from './gridHandle';

// Mockup 19, Sending > Log: what the mail queue already records (when, kind, to whom, what became of it), newest first. Never a mail's text:
// the details are the subject, or the safe reason of a failure. "Bounce received" and "Problem" rows of the mockup are not built: no bounce
// mailbox is read yet (E1 report).
const { t, locale } = useI18n();
const grid = ref<GridHandle | null>(null);
const period = ref('');
const periods = computed(() => [
  { key: '', label: t('admin.system.events.last30') },
  { key: 'today', label: t('admin.system.events.today') },
  { key: '7d', label: t('admin.system.events.last7') },
  { key: 'all', label: t('admin.system.events.all') },
]);
const chips = computed(() => [
  { key: 'all', label: t('admin.email.log.state.all') },
  { key: 'Queued', label: t('admin.email.log.state.Queued') },
  { key: 'Sent', label: t('admin.email.log.state.Sent') },
  { key: 'Failed', label: t('admin.email.log.state.Failed') },
]);
const columns = computed(() => [
  { key: 'createdOn', label: t('admin.email.log.time') },
  { key: 'type', label: t('admin.email.log.kind'), hidePhone: true },
  { key: 'recipient', label: t('admin.email.log.recipient'), hidePhone: true },
  { key: 'state', label: t('admin.email.log.status'), cls: 'phone-chip' },
  { key: 'details', label: t('admin.email.log.details'), hidePhone: true },
]);

async function load(request: GridRequest) {
  const result = await searchMailLog(request);
  if (!result.ok) return { ok: false as const };
  return { ok: true as const, items: result.data.items, total: result.data.totalCount };
}

async function loadCounts(request: GridRequest): Promise<ChipCounts | null> {
  const result = await countMailLog(request);
  return result.ok ? { all: result.data.all, Queued: result.data.queued, Sent: result.data.sent, Failed: result.data.failed } : null;
}

function pick(key: string) {
  period.value = key;
  grid.value?.setExtra(key);
}

const typeLabels = computed<Record<string, string>>(() => ({
  Account: t('admin.email.log.type.account'),
  'Admin alert': t('admin.email.log.type.adminAlert'),
  Notification: t('admin.email.log.type.notification'),
}));
const stateLabels = computed<Record<string, string>>(() => ({
  Queued: t('admin.email.log.state.Queued'),
  Sent: t('admin.email.log.state.Sent'),
  Failed: t('admin.email.log.state.Failed'),
}));
const typeLabel = (row: MailLogRow) => typeLabels.value[row.type] ?? row.type;
defineExpose({ reload: () => grid.value?.reload?.() });
</script>

<template>
  <AdminGrid
    ref="grid" :title="t('admin.email.log.title')" :columns="columns" testid="mail-log" :load="load" :chips="chips" :load-counts="loadCounts"
    :address="false" heading="h2" :search-placeholder="t('admin.email.log.search')"
  >
    <template #before-chips>
      <div class="gchips" role="group" :aria-label="t('admin.system.events.period')" data-testid="mail-log-periods">
        <button
          v-for="p in periods" :key="p.key" type="button" class="gchip" :class="{ on: period === p.key }" :aria-pressed="period === p.key"
          :data-testid="`mail-period-${p.key || '30d'}`" @click="pick(p.key)"
        >
          {{ p.label }}
        </button>
      </div>
    </template>
    <template #cell-createdOn="{ row }">
      <span class="nw hide-phone">{{ formatShortDateTime(row.createdOn, locale as Locale) }}</span>
      <!-- On a phone this cell is the whole row: the recipient, then the kind of mail and the time, then the reason of a failure. -->
      <span class="pfirst">{{ row.recipient }}</span>
      <small class="pline">{{ typeLabel(row) }} · {{ formatShortDateTime(row.createdOn, locale as Locale) }}</small>
      <small v-if="row.details" class="pline">{{ row.details }}</small>
    </template>
    <template #cell-type="{ row }">{{ typeLabel(row) }}</template>
    <template #cell-recipient="{ row }">
      {{ row.recipient }} <span v-if="row.userId" class="mono" :title="row.userId">{{ row.userName ?? t(ipathUserKey) }}</span>
    </template>
    <template #cell-state="{ row }"><span class="mstate" :class="row.state">{{ stateLabels[row.state] }}</span></template>
    <template #cell-details="{ row }">{{ row.details ?? '' }}</template>
    <template #footer>
      <p class="note2">{{ t('admin.email.log.note') }}</p>
    </template>
  </AdminGrid>
</template>

<style scoped>
.nw { white-space: nowrap; }
.mono { font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; color: var(--text-3); }
.mstate { font-weight: 600; font-size: 12.5px; white-space: nowrap; }
.mstate.Sent { color: var(--ok, var(--text-2)); }
.mstate.Failed { color: var(--bad); }
.mstate.Queued { color: var(--warn); }
.note2 { margin: 0; padding: 10px 14px; color: var(--text-3); font-size: 12.5px; }
</style>
