<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { GridRequest } from '../api/admin';
import { deleteFeedback, exportFeedback, searchFeedback, type FeedbackRow } from '../api/feedback';
import AdminListPage from '../admin/AdminListPage.vue';
import { failText } from '../admin/failText';
import type { GridHandle } from '../admin/gridHandle';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import { ipathUserKey } from '../content/personCard';
import { isAnyAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';
import { useNewFeedback } from '../feedback/useNewFeedback';
import { formatShortDateTime, formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import Icon from '../components/Icon.vue';

// Administration › Feedback (mockup 21): when, from and the full text, newest first; export as a zip (all not yet exported, or the
// ticked rows), delete the ticked rows after asking. No statuses, no detail view, no reply. The text is shown as plain text.
const { t, locale } = useI18n();
const { me } = useSession();
const page = ref<GridHandle | null>(null);
const rows = ref<FeedbackRow[]>([]);
const selected = ref<Set<string>>(new Set());
const message = ref('');
const busy = ref(false);
const confirmDelete = ref(false);
const { count: newCount, refresh: refreshNewCount } = useNewFeedback();
const selectedCount = computed(() => selected.value.size);
const allSelected = computed(() => rows.value.length > 0 && rows.value.every((r) => selected.value.has(r.id)));
// /admin leads to the communities, which a developer who is no admin may not open: no link for them.
const crumbs = computed(() => [{ label: t('admin.title'), to: isAnyAdmin(me.value) ? '/admin' : undefined }, { label: t('feedback.nav') }]);
const columns = computed(() => [
  { key: 'select', label: '', cls: 'selcol' },
  { key: 'createdOn', label: t('feedback.col.when'), cls: 'primary' },
  { key: 'from', label: t('feedback.col.from'), hidePhone: true },
  { key: 'text', label: t('feedback.col.text'), hidePhone: true },
  { key: 'exportedOn', label: '', hidePhone: true },
]);

async function load(request: GridRequest) {
  const result = await searchFeedback(request);
  if (!result.ok) return { ok: false as const };
  rows.value = result.data.items;
  selected.value = new Set();
  return { ok: true as const, items: result.data.items, total: result.data.totalCount };
}

function toggle(id: string, on: boolean) {
  const next = new Set(selected.value);
  if (on) next.add(id);
  else next.delete(id);
  selected.value = next;
}

function toggleAll(on: boolean) {
  selected.value = on ? new Set(rows.value.map((r) => r.id)) : new Set();
}

function download(blob: Blob, fileName: string) {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  URL.revokeObjectURL(url);
}

async function runExport(ids: string[] | null) {
  busy.value = true;
  message.value = '';
  const result = await exportFeedback(ids);
  busy.value = false;
  if (!result.ok) {
    message.value = result.status === 404 ? t('feedback.nothingToExport') : t('common.error.generic');
    return;
  }

  download(result.blob, result.fileName);
  await Promise.all([page.value?.reload(), refreshNewCount()]);
}

async function remove() {
  confirmDelete.value = false;
  busy.value = true;
  message.value = '';
  const result = await deleteFeedback([...selected.value]);
  busy.value = false;
  if (!result.ok) {
    message.value = failText(t, result);
    return;
  }

  await Promise.all([page.value?.reload(), refreshNewCount()]);
}
</script>

<template>
  <AdminListPage
    ref="page" :title="t('feedback.nav')" :columns="columns" :load="load" :crumbs="crumbs" testid="admin-feedback"
    default-sort="" :search-placeholder="t('feedback.searchHint')"
  >
    <template #header-select>
      <input type="checkbox" :checked="allSelected" :aria-label="t('feedback.selectAll')" data-testid="feedback-pick-all" @change="toggleAll(($event.target as HTMLInputElement).checked)">
    </template>
    <template #cell-select="{ row }">
      <input type="checkbox" :checked="selected.has(row.id)" :aria-label="t('feedback.select')" data-testid="feedback-pick" @change="toggle(row.id, ($event.target as HTMLInputElement).checked)">
    </template>
    <template #cell-createdOn="{ row }">
      <span class="nw hide-phone">{{ formatShortDateTime(row.createdOn, locale as Locale) }}</span>
      <!-- On a phone this cell is the whole row: the message (three lines at most), then who, when and whether it was exported. -->
      <span class="pmsg">{{ row.text }}</span>
      <small class="pline">{{ row.from ?? t(ipathUserKey) }} · {{ formatShortDateTime(row.createdOn, locale as Locale) }}<template v-if="row.exportedOn"> · {{ t('feedback.exported', { date: formatShortDate(row.exportedOn, locale as Locale) }) }}</template></small>
    </template>
    <template #cell-from="{ row }"><span class="nw">{{ row.from ?? t(ipathUserKey) }}</span></template>
    <template #cell-text="{ row }"><span class="ftxt" data-testid="feedback-text-cell">{{ row.text }}</span></template>
    <template #cell-exportedOn="{ row }">
      <span v-if="row.exportedOn" class="exp" data-testid="feedback-exported">{{ t('feedback.exported', { date: formatShortDate(row.exportedOn, locale as Locale) }) }}</span>
    </template>
    <template #actions>
      <button type="button" class="abtn adm" :disabled="busy || newCount === 0" data-testid="feedback-export-all" @click="runExport(null)">
        <Icon name="download" size="18" /> {{ t('feedback.exportAll') }} · {{ newCount }}
      </button>
    </template>
    <template #above>
      <p class="sub">{{ t('feedback.subtitle') }}</p>
      <p v-if="message" class="adminmsg bad note" role="alert" data-testid="feedback-message">{{ message }}</p>
    </template>
    <template #footer>
      <div class="ffoot">
        <span class="left" data-testid="feedback-selinfo">{{ selectedCount ? t('feedback.selected', { n: selectedCount }) : t('feedback.selectHint') }}</span>
        <button type="button" class="abtn" :disabled="busy || selectedCount === 0" data-testid="feedback-export-selected" @click="runExport([...selected])">
          <Icon name="download" size="18" /> {{ t('feedback.exportSelected') }}
        </button>
        <button type="button" class="abtn danger" :disabled="busy || selectedCount === 0" data-testid="feedback-delete" @click="confirmDelete = true">
          {{ t('feedback.delete') }}
        </button>
      </div>
    </template>
    <ConfirmDialog
      v-if="confirmDelete" :title="t('feedback.deleteTitle')" :message="t('feedback.deleteMessage', { n: selectedCount })"
      :confirm-label="t('feedback.deleteConfirm')" @confirm="remove" @cancel="confirmDelete = false"
    />
  </AdminListPage>
</template>

<style scoped>
.nw { white-space: nowrap; }
.ftxt { white-space: pre-wrap; overflow-wrap: anywhere; }
.pmsg { display: none; }
@media (max-width: 600px) {
  .pmsg { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 3; overflow: hidden; white-space: pre-wrap; overflow-wrap: anywhere; }
}
.exp { color: var(--text-3); font-size: 12.5px; white-space: nowrap; }
.sub { margin: 0; padding: 8px 14px; color: var(--text-3); font-size: 12.5px; }
.ffoot { display: flex; justify-content: flex-end; align-items: center; gap: 8px; padding: 10px 14px; border-top: 1px solid var(--line); background: var(--surface-2); }
.ffoot .left { margin-right: auto; color: var(--text-3); font-size: 12.5px; }
.abtn.danger { color: var(--bad); }
:deep(.selcol) { width: 28px; }
</style>
