<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ApiResult } from '../api/http';
import type { TaskPage, TaskRow } from '../api/types';
import { caseDisplayTitle } from '../content/caseSummary';
import { loadOutcome } from '../content/loadOutcome';
import { pageRange } from '../content/paging';
import { autoStatusKeys, stateKeys, typeKeys } from '../content/taskText';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { shownUserName, ipathUserKey } from '../content/personCard';
import Icon from './Icon.vue';
import TableBusy from './TableBusy.vue';

// TASK1c: the rows of My tasks and of the group's task desk, one list: a case (the row opens it), the people and the state, the deadline, and what the
// page puts in the actions slot. The desktop pages (pager); the phone (under 560 px) shows the same rows in two lines and scrolls on, loading the next
// page when the end comes into view. `load` is the page's own call; changing `reloadKey` (a tab, a view) starts again at page 1.
const props = defineProps<{
  load: (page: number, pageSize: number) => Promise<ApiResult<TaskPage>>;
  reloadKey: string;
  // The group desk shows the group's "auto status" and the assignee; My tasks shows the group and the assigner's note.
  desk?: boolean;
  emptyText: string;
}>();
const emit = defineEmits<{ loaded: [page: TaskPage]; unauthorized: [] }>();
defineSlots<{ actions?(props: { row: TaskRow; reload: () => void }): unknown }>();

const pageSize = 25;
const { t, locale } = useI18n();
const status = ref<'loading' | 'ready' | 'error' | 'forbidden'>('loading');
const errorKey = ref('');
const reloading = ref(false);
const rows = ref<TaskRow[]>([]);
const page = ref(1);
const total = ref(0);
const phone = ref(false);
const loadingMore = ref(false);
const sentinel = ref<HTMLElement | null>(null);
let sequence = 0;
let observer: IntersectionObserver | null = null;
let phoneQuery: MediaQueryList | null = null;

const range = computed(() => pageRange(page.value, pageSize, total.value));
const more = computed(() => rows.value.length < total.value);
const date = (iso: string) => formatShortDate(iso, locale.value as Locale);
const name = (person: { userName: string | null } | null) => (person ? shownUserName(person.userName) ?? t(ipathUserKey) : '');

// A row of the "unassigned" view has no task; otherwise the state is the task's. The desk adds the automatic assignment's short text.
function stateOf(row: TaskRow): string {
  if (row.task) return t(stateKeys[row.task.state]);
  return t(autoStatusKeys[row.autoStatus]);
}

function lineOf(row: TaskRow): string {
  const parts: string[] = [];
  if (row.task) parts.push(t(typeKeys[row.task.type]));
  // The desk's "waiting for the person's answer" already says what the state says.
  if (!(props.desk && row.autoStatus === 'Waiting')) parts.push(stateOf(row));
  if (row.task && props.desk) parts.push(name(row.task.assignee));
  if (row.task && row.task.attempt > 1) parts.push(t('shell.tasks.attempt', { n: row.task.attempt }));
  if (!row.task && row.attempts > 0) parts.push(t('shell.tasks.attempts', { n: row.attempts }));
  return parts.join(' · ');
}

// What the desk's row says beyond the state: the automatic assignment waiting, used up or without a candidate (open and unassigned views).
const autoText = (row: TaskRow) => (props.desk && row.task && row.autoStatus !== 'None' ? t(autoStatusKeys[row.autoStatus]) : '');

async function fetchPage(target: number) {
  return props.load(target, pageSize);
}

async function reload(keep = false) {
  const mine = ++sequence;
  reloading.value = true;
  if (!keep) {
    page.value = 1;
  }

  const result = await fetchPage(phone.value ? 1 : page.value);
  if (mine !== sequence) return;
  reloading.value = false;
  if (!result.ok) {
    if (result.status === 401) {
      emit('unauthorized');
      return;
    }

    const outcome = loadOutcome(result);
    status.value = result.status === 403 ? 'forbidden' : 'error';
    errorKey.value = outcome.kind === 'error' ? outcome.messageKey : 'common.error.generic';
    return;
  }

  rows.value = result.data.items;
  total.value = result.data.totalCount;
  if (phone.value) page.value = 1;
  status.value = 'ready';
  emit('loaded', result.data);
  await nextTick();
  observe();
}

async function loadMore() {
  if (!phone.value || !more.value || loadingMore.value || status.value !== 'ready') return;
  const mine = sequence;
  loadingMore.value = true;
  const result = await fetchPage(page.value + 1);
  loadingMore.value = false;
  if (mine !== sequence || !result.ok) return;
  page.value += 1;
  total.value = result.data.totalCount;
  const known = new Set(rows.value.map((r) => `${r.case.caseId}/${r.task?.id ?? ''}`));
  rows.value = [...rows.value, ...result.data.items.filter((r) => !known.has(`${r.case.caseId}/${r.task?.id ?? ''}`))];
  await nextTick();
  observe();
}

function observe() {
  observer?.disconnect();
  if (phone.value && sentinel.value && typeof IntersectionObserver !== 'undefined') {
    observer = new IntersectionObserver((entries) => {
      if (entries.some((e) => e.isIntersecting)) void loadMore();
    }, { rootMargin: '200px' });
    observer.observe(sentinel.value);
  }
}

function go(target: number) {
  page.value = target;
  void reload(true);
}

function onPhoneChange(event: MediaQueryListEvent) {
  phone.value = event.matches;
  void reload();
}

watch(() => props.reloadKey, () => {
  status.value = 'loading';
  rows.value = [];
  void reload();
});
onMounted(() => {
  phoneQuery = window.matchMedia('(max-width: 560px)');
  phone.value = phoneQuery.matches;
  phoneQuery.addEventListener('change', onPhoneChange);
  void reload();
});
onBeforeUnmount(() => {
  sequence++;
  observer?.disconnect();
  phoneQuery?.removeEventListener('change', onPhoneChange);
});

defineExpose({ reload: () => reload(true) });
</script>

<template>
  <p v-if="status === 'loading'" class="sub" aria-busy="true" data-testid="task-list-loading">{{ t('common.loading') }}</p>
  <template v-else-if="status === 'error' || status === 'forbidden'">
    <div class="note bad" role="alert" data-testid="task-list-error">{{ t(status === 'forbidden' ? 'shell.tasks.forbidden' : errorKey) }}</div>
    <button v-if="status === 'error'" type="button" class="sbtn" @click="reload()">{{ t('shell.retry') }}</button>
  </template>
  <p v-else-if="total === 0" class="empty" data-testid="task-empty">{{ emptyText }}</p>
  <div v-else class="tlist busy-host" :aria-busy="reloading">
    <TableBusy :loading="reloading" testid="task-busy" />
    <ul class="trows" data-testid="task-list">
      <li v-for="row in rows" :key="`${row.case.caseId}/${row.task?.id ?? ''}`" class="trow" :data-case="row.case.caseId" data-testid="task-row">
        <div class="tmain">
          <RouterLink v-if="row.case.title !== null || row.case.groupName !== null" class="ttitle" :to="`/cases/${row.case.caseId}`">
            {{ caseDisplayTitle({ title: row.case.title }, t) }}
          </RouterLink>
          <span v-else class="ttitle gone">{{ t('shell.tasks.caseGone') }}</span>
          <span class="tsub">
            <template v-if="row.case.groupName">{{ row.case.groupName }}</template>
            <template v-if="row.case.owner"> · {{ t('shell.caseList.from') }} {{ name(row.case.owner) }}</template>
            <template v-if="row.case.bodySiteCode"> · {{ row.case.bodySiteCode }}</template>
          </span>
          <span v-if="row.task?.note" class="tnote" data-testid="task-note">{{ row.task.note }}</span>
          <span v-if="row.task?.reason" class="tnote" data-testid="task-reason">{{ t('shell.tasks.reasonShown', { reason: row.task.reason }) }}</span>
        </div>
        <div class="tstate">
          <span class="tline" data-testid="task-state">{{ lineOf(row) }}</span>
          <span v-if="autoText(row)" class="auto" data-testid="task-auto">{{ autoText(row) }}</span>
          <span v-if="row.task?.deadline" class="tdue">{{ t('shell.tasks.due', { date: date(row.task.deadline) }) }}</span>
          <span v-else-if="row.task?.closedOn" class="tdue">{{ date(row.task.closedOn) }}</span>
        </div>
        <div v-if="$slots.actions" class="tacts"><slot name="actions" :row="row" :reload="() => reload(true)" /></div>
      </li>
    </ul>
    <nav v-if="!phone && range.pages > 1" class="pager" :aria-label="t('shell.caseList.pages')">
      <span class="info">{{ t('shell.caseList.range', { from: range.from, to: range.to, total }) }}</span>
      <div class="pages">
        <button v-if="page > 1" type="button" class="sbtn" @click="go(page - 1)"><Icon name="chevron_left" size="18" /> {{ t('shell.caseList.previous') }}</button>
        <span class="pos">{{ t('shell.caseList.pageOf', { page, pages: range.pages }) }}</span>
        <button v-if="page < range.pages" type="button" class="sbtn" @click="go(page + 1)">{{ t('shell.caseList.next') }} <Icon name="chevron_right" size="18" /></button>
      </div>
    </nav>
    <div v-if="phone" ref="sentinel" class="more-load" data-testid="more-load">
      <span v-if="more">{{ t('shell.caseList.loadingMore') }}</span>
    </div>
  </div>
</template>
