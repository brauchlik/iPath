<script setup lang="ts" generic="Row extends { id: string }">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import Column from 'primevue/column';
import DataTable, { type DataTableSortEvent } from 'primevue/datatable';
import type { GridRequest } from '../api/admin';
import TableBusy from '../components/TableBusy.vue';
import { chipCountsRefresher } from './chipCounts';
import Icon from '../components/Icon.vue';
import { appendUnique, createLoadSequence, hasMoreRows } from './endlessRows';
import { followRow, rowAction } from '../content/rowClick';

// The one grid of every admin list (Users, Groups, Communities, Questionnaires): PrimeVue's DataTable in lazy mode, unstyled and
// dressed with our tokens (admin.css). Only this file knows PrimeVue, so the library can be swapped. The list state (page, page
// size, sort, search, chip, extra filter) lives in the address, so a reload and a link keep it.
export interface GridColumn {
  key: string;
  label: string;
  sortable?: boolean;
  // Classes for the header and the cells of the column (the membership grid centres its role columns).
  cls?: string;
  // MOBILE-UI3: not shown under 600 px (header and cells). The grid's primary column carries the key facts of the row in a second line (`.pline`).
  hidePhone?: boolean;
}

export interface GridChip {
  key: string;
  label: string;
}

// Hits per chip key for the search and the extra filter of the request (not the chip itself, so every chip says what it would show).
export type ChipCounts = Record<string, number>;

const props = withDefaults(
  defineProps<{
    title: string;
    columns: GridColumn[];
    testid: string;
    rowLink?: ((row: Row) => string | null) | null;
    rowClass?: ((row: Row) => string | undefined) | null;
    // Gets the page for the state; a failure shows the error note.
    load: (request: GridRequest) => Promise<{ ok: true; items: Row[]; total: number } | { ok: false }>;
    chips?: GridChip[];
    loadCounts?: ((request: GridRequest) => Promise<ChipCounts | null>) | null;
    searchable?: boolean;
    searchPlaceholder?: string;
    defaultSort?: string;
    pageSizes?: number[];
    // false: the state stays in memory (a grid in a dialog must not touch the page's own address).
    address?: boolean;
    // Prefix of the address keys, when a page can have two grids at once.
    queryPrefix?: string;
    heading?: 'h1' | 'h2';
    // MOBILE-UI3: on a phone the grid scrolls on (the next page is appended as the end comes into view) instead of paging. false: the pager stays.
    endless?: boolean;
  }>(),
  { rowLink: null, rowClass: null, chips: () => [], loadCounts: null, searchable: true, searchPlaceholder: '', defaultSort: '', pageSizes: () => [25, 50, 100], address: true, queryPrefix: '', heading: 'h1', endless: true },
);
const emit = defineEmits<{ loaded: [] }>();
const { t } = useI18n();
const route = useRoute();
const router = useRouter();

const rows = ref<Row[]>([]) as import('vue').Ref<Row[]>;
const total = ref(0);
const counts = ref<ChipCounts>({});
const status = ref<'loading' | 'ready' | 'error'>('loading');
const addressKeys = ['p', 'ps', 'sort', 'desc', 'q', 'f', 'x'].map((key) => `${props.queryPrefix}${key}`);
const queryOf = (name: string) => {
  const value = props.address ? route.query[`${props.queryPrefix}${name}`] : undefined;
  return typeof value === 'string' ? value : '';
};
const state = ref<GridRequest>({
  page: Number(queryOf('p')) || 1,
  pageSize: Number(queryOf('ps')) || props.pageSizes[0] || 25,
  sort: queryOf('sort') || props.defaultSort,
  desc: queryOf('desc') === '1',
  search: queryOf('q'),
  filter: queryOf('f') || props.chips[0]?.key || '',
  extra: queryOf('x'),
});
const searchText = ref(state.value.search);
const pages = computed(() => Math.max(1, Math.ceil(total.value / state.value.pageSize)));
const from = computed(() => (total.value === 0 ? 0 : (state.value.page - 1) * state.value.pageSize + 1));
const to = computed(() => Math.min(total.value, state.value.page * state.value.pageSize));
// 1 … 4 5 6 … 20, as in the mockup.
const pageButtons = computed(() => {
  const last = pages.value;
  const current = state.value.page;
  const set = new Set([1, last, current - 1, current, current + 1].filter((n) => n >= 1 && n <= last));
  const sorted = [...set].sort((a, b) => a - b);
  const out: (number | null)[] = [];
  sorted.forEach((n, i) => {
    if (i > 0 && n - sorted[i - 1]! > 1) out.push(null);
    out.push(n);
  });
  return out;
});

const refreshCounts = chipCountsRefresher((request) => props.loadCounts?.(request) ?? Promise.resolve(null), (result) => { counts.value = result; });

// MOBILE-UI3: under 600 px (and when the grid asks for it) the list scrolls on. `state.page` is then the last page that was loaded.
const phoneQuery = '(max-width: 600px)';
const phone = ref(false);
const endlessOn = computed(() => phone.value && props.endless);
const loadingMore = ref(false);
const moreFailed = ref(false);
const sentinel = ref<HTMLElement | null>(null);
const sequence = createLoadSequence();
let observer: IntersectionObserver | null = null;
let phoneList: MediaQueryList | null = null;
const canLoadMore = computed(() => endlessOn.value && status.value === 'ready' && !loadingMore.value && !moreFailed.value && hasMoreRows(rows.value.length, total.value));

async function reload(force = true) {
  const mine = sequence.start();
  status.value = 'loading';
  loadingMore.value = false;
  moreFailed.value = false;
  if (endlessOn.value && state.value.page !== 1) state.value = { ...state.value, page: 1 };
  if (props.loadCounts) void refreshCounts(state.value, force);
  const result = await props.load({ ...state.value });
  if (!sequence.isCurrent(mine)) return;
  if (!result.ok) {
    status.value = 'error';
    return;
  }

  rows.value = result.items;
  total.value = result.total;
  status.value = 'ready';
  emit('loaded');
  await nextTick();
  observeSentinel();
}

// The next page, appended. A repeated call while one is on its way does nothing; an answer for a list that has changed meanwhile is dropped.
async function loadMore() {
  if (!canLoadMore.value) return;
  const mine = sequence.start();
  const page = state.value.page + 1;
  loadingMore.value = true;
  const result = await props.load({ ...state.value, page });
  if (!sequence.isCurrent(mine)) return;
  loadingMore.value = false;
  if (!result.ok) {
    moreFailed.value = true;
    return;
  }

  rows.value = appendUnique(rows.value, result.items);
  total.value = result.total;
  state.value = { ...state.value, page };
  emit('loaded');
  await nextTick();
  observeSentinel();
}

// Looking again after each answer: when the new rows did not push the end out of view, the observer would not fire a second time by itself.
function observeSentinel() {
  observer?.disconnect();
  observer = null;
  if (!endlessOn.value || !sentinel.value || typeof IntersectionObserver === 'undefined') return;
  observer = new IntersectionObserver((entries) => {
    if (entries.some((e) => e.isIntersecting)) void loadMore();
  }, { rootMargin: '200px' });
  observer.observe(sentinel.value);
}

function retry() {
  if (rows.value.length > 0 && moreFailed.value) {
    moreFailed.value = false;
    void loadMore();
  } else {
    void reload(false);
  }
}

function onPhoneChange(event: MediaQueryListEvent) {
  phone.value = event.matches;
  // From a phone to a desktop width (or back): the list starts again at its top, in the other form.
  state.value = { ...state.value, page: 1 };
  void reload(false);
}

function writeAddress() {
  if (!props.address) return;
  const s = state.value;
  const query: Record<string, string> = {};
  if (s.page > 1 && !endlessOn.value) query.p = String(s.page);
  if (s.pageSize !== (props.pageSizes[0] ?? 25)) query.ps = String(s.pageSize);
  if (s.sort && s.sort !== props.defaultSort) query.sort = s.sort;
  if (s.desc) query.desc = '1';
  if (s.search) query.q = s.search;
  if (s.filter && s.filter !== props.chips[0]?.key) query.f = s.filter;
  if (s.extra) query.x = s.extra;
  const prefixed = Object.fromEntries(Object.entries(query).map(([key, value]) => [`${props.queryPrefix}${key}`, value]));
  const others = Object.fromEntries(Object.entries(route.query).filter(([key]) => !addressKeys.includes(key)));
  void router.replace({ query: { ...others, ...prefixed } });
}

function change(patch: Partial<GridRequest>, keepPage = false) {
  state.value = { ...state.value, ...patch, page: keepPage ? (patch.page ?? state.value.page) : (patch.page ?? 1) };
  writeAddress();
  void reload(false);
}

// MOBILE-UI3, UIMOB1: the whole row is the target when it has a link (the link in the first cell stays the real anchor: keyboard, middle click, a screen
// reader). A click on anything interactive inside the row (a link, a button, a checkbox) keeps its own meaning; ctrl, meta, shift and a middle click open a new tab (rowClick.ts).
function onRowClick(event: { originalEvent: Event; data: unknown }) {
  const to = props.rowLink?.(event.data as Row);
  if (!to) return;
  const click = event.originalEvent as MouseEvent;
  followRow(router, to, rowAction(click, (click.currentTarget as Element | null) ?? null, window.getSelection()?.toString() ?? ''));
}

// A middle click on a row opens its target in a new tab (the DataTable has no event for it): found from the row element.
function onRowAux(event: MouseEvent) {
  const row = (event.target as Element | null)?.closest('tr.rowlink');
  const link = row?.querySelector('a.dt-first');
  if (!row || !link || rowAction(event, row) !== 'tab') return;
  window.open((link as HTMLAnchorElement).href, '_blank', 'noopener');
}

const classOf = (row: Row) => [props.rowClass?.(row), props.rowLink?.(row) ? 'rowlink' : undefined];

function onSort(event: DataTableSortEvent) {
  const field = typeof event.sortField === 'string' ? event.sortField : '';
  change({ sort: field, desc: event.sortOrder === -1 });
}

defineExpose({
  setExtra: (extra: string) => change({ extra }),
  // REVIEW2 (R10): the list as it must be to show one entry: the search set to `search`, the chip back to the first one, no extra filter, page 1.
  showOnly: (search: string) => {
    searchText.value = search;
    change({ search, filter: props.chips[0]?.key ?? '', extra: '' });
  },
  firstPage: () => change({}),
  reload: () => reload(),
  state,
});

watch(searchText, (value) => {
  if (value.trim() === state.value.search) return;
  const handle = setTimeout(() => {
    if (value === searchText.value) change({ search: value.trim() });
  }, 250);
  return () => clearTimeout(handle);
});

onMounted(() => {
  if (typeof window.matchMedia === 'function') {
    phoneList = window.matchMedia(phoneQuery);
    phone.value = phoneList.matches;
    phoneList.addEventListener('change', onPhoneChange);
  }

  void reload();
});
onBeforeUnmount(() => {
  sequence.cancelAll();
  observer?.disconnect();
  phoneList?.removeEventListener('change', onPhoneChange);
});
</script>

<template>
  <div class="agrid gcard busy-host" :aria-busy="status === 'loading'" :data-testid="`${testid}-grid`">
    <div class="tbar">
      <component :is="heading" tabindex="-1" :data-testid="`${testid}-title`">{{ title }}</component>
      <span v-if="status === 'ready' || (status === 'loading' && rows.length > 0)" class="cnt" :data-testid="`${testid}-count`">{{ total }}</span>
      <span class="grow" />
      <slot name="filters" />
      <label v-if="searchable" class="gsearch">
        <Icon name="search" size="20" />
        <input v-model="searchText" type="search" :aria-label="t('admin.search')" :placeholder="searchPlaceholder || t('admin.search')" :data-testid="`${testid}-search`">
      </label>
      <slot name="actions" />
    </div>
    <slot name="before-chips" />
    <div v-if="chips.length" class="gchips" :data-testid="`${testid}-chips`">
      <button
        v-for="chip in chips" :key="chip.key" type="button" class="gchip" :class="{ on: state.filter === chip.key }"
        :aria-pressed="state.filter === chip.key" :data-testid="`chip-${chip.key}`" @click="change({ filter: chip.key })"
      >
        {{ chip.label }}<b v-if="counts[chip.key] !== undefined" :data-testid="`chipcount-${chip.key}`">{{ counts[chip.key] }}</b>
      </button>
    </div>
    <slot name="above" />
    <template v-if="status === 'error'">
      <p class="note bad" role="alert">{{ t('common.error.generic') }}</p>
      <p class="gretry"><button type="button" class="abtn" :data-testid="`${testid}-retry`" @click="retry">{{ t('shell.retry') }}</button></p>
    </template>
    <p v-else-if="status === 'ready' && rows.length === 0" class="sub empty" :data-testid="`${testid}-empty`">{{ t('admin.empty') }} <slot name="empty" /></p>
    <TableBusy :loading="status === 'loading'" :skeleton="rows.length === 0" :cells="columns.length" :testid="`${testid}-busy`" />
    <DataTable
      v-show="status !== 'error' && rows.length > 0"
      :value="rows" lazy data-key="id" :sort-field="state.sort || undefined" :sort-order="state.desc ? -1 : 1"
      unstyled :pt="{
        root: { class: 'dt', 'data-testid': `${testid}-table` },
        table: { class: 'dt-table' },
        headerRow: { class: 'dt-hr' },
        bodyRow: { class: 'dt-row' },
      }"
      :row-class="(row: unknown) => classOf(row as Row)"
      @sort="onSort" @row-click="onRowClick" @auxclick="onRowAux"
    >
      <Column
        v-for="(c, i) in columns" :key="c.key" :field="c.key" :header="c.label" :sortable="c.sortable"
        :pt="{
          headerCell: ({ context }: { context: { sorted?: boolean } }) => ({ class: ['dt-th', c.cls, { on: context?.sorted, sortable: c.sortable, 'hide-phone': c.hidePhone }] }),
          columnHeaderContent: { class: 'dt-hc' },
          bodyCell: { class: ['dt-td', c.cls, { 'hide-phone': c.hidePhone }] },
        }"
      >
        <template v-if="$slots[`header-${c.key}`]" #header>
          <slot :name="`header-${c.key}`" />
        </template>
        <template #sorticon="{ sorted, sortOrder }">
          <span class="dt-sort"><Icon v-if="sorted" :name="sortOrder === 1 ? 'arrow_drop_up' : 'arrow_drop_down'" size="18" /></span>
        </template>
        <template #body="{ data }">
          <RouterLink v-if="i === 0 && rowLink?.(data as Row)" class="link dt-first" :to="rowLink(data as Row)!">
            <slot :name="`cell-${c.key}`" :row="data as Row">{{ (data as Record<string, unknown>)[c.key] }}</slot>
          </RouterLink>
          <slot v-else :name="`cell-${c.key}`" :row="data as Row">{{ (data as Record<string, unknown>)[c.key] }}</slot>
        </template>
      </Column>
    </DataTable>
    <div v-if="endlessOn && status !== 'error' && total > 0" ref="sentinel" class="gmore" :data-testid="`${testid}-more`">
      <template v-if="moreFailed">
        <p class="note bad" role="alert">{{ t('common.error.generic') }}</p>
        <button type="button" class="abtn" :data-testid="`${testid}-retry`" @click="retry">{{ t('shell.retry') }}</button>
      </template>
      <span v-else-if="loadingMore" class="range">{{ t('common.loading') }}</span>
      <span class="range" :data-testid="`${testid}-shown`">{{ rows.length }} {{ t('admin.of') }} {{ total }}</span>
    </div>
    <div v-else-if="status !== 'error' && total > 0" class="gpager" :data-testid="`${testid}-pager`">
      <select :value="state.pageSize" :aria-label="t('admin.perPage')" @change="change({ pageSize: Number(($event.target as HTMLSelectElement).value) })">
        <option v-for="size in pageSizes" :key="size" :value="size">{{ t('admin.perPageOption', { n: size }) }}</option>
      </select>
      <span class="range">{{ from }}–{{ to }} {{ t('admin.of') }} {{ total }}</span>
      <button type="button" :disabled="state.page <= 1" :aria-label="t('admin.previous')" @click="change({ page: state.page - 1 }, true)"><Icon name="chevron_left" size="20" /></button>
      <template v-for="(n, i) in pageButtons" :key="i">
        <span v-if="n === null" class="gap">…</span>
        <button v-else type="button" :class="{ on: n === state.page }" :aria-current="n === state.page ? 'page' : undefined" @click="change({ page: n }, true)">{{ n }}</button>
      </template>
      <button type="button" :disabled="state.page >= pages" :aria-label="t('admin.next')" @click="change({ page: state.page + 1 }, true)"><Icon name="chevron_right" size="20" /></button>
    </div>
    <slot name="footer" />
  </div>
</template>
