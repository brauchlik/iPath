<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { ipathUserKey } from '../content/personCard';
import { formatShortDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { countEvents, searchEvents, type EventRow } from '../api/system';
import type { GridRequest } from '../api/admin';
import AdminGrid, { type ChipCounts } from './AdminGrid.vue';
import type { GridHandle } from './gridHandle';

// Mockup 18, Event log tab (system admins and developers): our internal audit log, read only, newest first, 25 per page: search, period
// and object-type chips with counts. What happened, to what, by whom: never the content. The case link of the mockup (a case's events and
// notifications) is not built: no such read exists.
const { t, te, locale } = useI18n();
const grid = ref<GridHandle | null>(null);
const period = ref('');
const periods = computed(() => [
  { key: '', label: t('admin.system.events.last30') },
  { key: 'today', label: t('admin.system.events.today') },
  { key: '7d', label: t('admin.system.events.last7') },
  { key: 'all', label: t('admin.system.events.all') },
]);
const chips = computed(() => [
  { key: 'all', label: t('admin.system.events.type.all') },
  { key: 'Case', label: t('admin.system.events.type.Case') },
  { key: 'User', label: t('admin.system.events.type.User') },
  { key: 'SignIn', label: t('admin.system.events.type.SignIn') },
  { key: 'Group', label: t('admin.system.events.type.Group') },
  { key: 'Community', label: t('admin.system.events.type.Community') },
  { key: 'Questionnaire', label: t('admin.system.events.type.Questionnaire') },
  { key: 'SystemSettings', label: t('admin.system.events.type.SystemSettings') },
]);
const objectLabels = computed<Record<string, string>>(() => ({
  Case: t('admin.system.events.of.Case'),
  User: t('admin.system.events.of.User'),
  SignIn: t('admin.system.events.of.SignIn'),
  Group: t('admin.system.events.of.Group'),
  Community: t('admin.system.events.of.Community'),
  Questionnaire: t('admin.system.events.of.Questionnaire'),
  SystemSettings: t('admin.system.events.of.SystemSettings'),
}));
const typeLabel = (type: string) => objectLabels.value[type] ?? type;
const columns = computed(() => [
  { key: 'occurredOn', label: t('admin.system.events.when') },
  { key: 'object', label: t('admin.system.events.object'), hidePhone: true },
  { key: 'action', label: t('admin.system.events.event'), hidePhone: true },
  { key: 'by', label: t('admin.system.events.by'), hidePhone: true },
]);

async function load(request: GridRequest) {
  const result = await searchEvents(request);
  if (!result.ok) return { ok: false as const };
  return { ok: true as const, items: result.data.items, total: result.data.totalCount };
}

async function loadCounts(request: GridRequest): Promise<ChipCounts | null> {
  const result = await countEvents(request);
  return result.ok ? { all: result.data.all, ...result.data.byObjectType } : null;
}

function pick(key: string) {
  period.value = key;
  grid.value?.setExtra(key);
}

// A sign-in row: how (or why not), the second factor, the network address when the setting recorded it, and the mark of the per-minute cap.
// Codes the build does not know are shown as they are.
function signInDetail(row: EventRow): string {
  const d = row.signIn;
  if (!d) return '';
  const known = (key: string, code: string) => (te(key) ? t(key) : code);
  const parts: string[] = [];
  if (d.method) parts.push(known(`admin.system.events.signin.method.${d.method}`, d.method));
  if (d.reason) parts.push(known(`admin.system.events.signin.reason.${d.reason}`, d.reason));
  if (d.twoFactor) parts.push(t('admin.system.events.signin.twoFactor'));
  if (d.address) parts.push(d.address);
  if (d.capped) parts.push(t('admin.system.events.signin.capped'));
  return parts.join(' · ');
}

const shortId = (row: EventRow) => (row.objectId.length > 12 ? `${row.objectId.slice(0, 8)}…` : row.objectId);
</script>

<template>
  <AdminGrid
    ref="grid" :title="t('admin.system.events.title')" :columns="columns" testid="system-events" :load="load" :chips="chips" :load-counts="loadCounts"
    :address="false" heading="h2" :search-placeholder="t('admin.system.events.search')"
  >
    <template #before-chips>
      <div class="gchips" role="group" :aria-label="t('admin.system.events.period')" data-testid="system-events-periods">
        <button
          v-for="p in periods" :key="p.key" type="button" class="gchip" :class="{ on: period === p.key }" :aria-pressed="period === p.key"
          :data-testid="`period-${p.key || '30d'}`" @click="pick(p.key)"
        >
          {{ p.label }}
        </button>
      </div>
    </template>
    <template #cell-occurredOn="{ row }">
      <span class="nw hide-phone">{{ formatShortDateTime(row.occurredOn, locale as Locale) }}</span>
      <!-- On a phone this cell is the whole row: the event, then the object, who and when. -->
      <span class="pfirst">{{ row.action }}<template v-if="row.signIn"> · {{ signInDetail(row) }}</template></span>
      <small class="pline">{{ typeLabel(row.objectType) }} {{ shortId(row) }} · {{ row.bySystem ? t('admin.system.events.system') : (row.by ?? t(ipathUserKey)) }} · {{ formatShortDateTime(row.occurredOn, locale as Locale) }}</small>
    </template>
    <template #cell-object="{ row }">{{ typeLabel(row.objectType) }} <span class="mono" :title="row.objectId">{{ shortId(row) }}</span></template>
    <template #cell-action="{ row }">{{ row.action }}<small v-if="row.signIn" class="mono sdetail" data-testid="signin-detail"> {{ signInDetail(row) }}</small></template>
    <template #cell-by="{ row }">{{ row.bySystem ? t('admin.system.events.system') : (row.by ?? t(ipathUserKey)) }}</template>
    <template #footer>
      <p class="note2">{{ t('admin.system.events.note') }}</p>
    </template>
  </AdminGrid>
</template>

<style scoped>
.nw { white-space: nowrap; }
.mono { font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; color: var(--text-3); }
.note2 { margin: 0; padding: 10px 14px; color: var(--text-3); font-size: 12.5px; }
</style>
