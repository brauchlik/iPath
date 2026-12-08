<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { getCases } from '../api/content';
import type { ApiResult } from '../api/http';
import type { CaseListItem, CasePage } from '../api/types';
import { activeChipCount, activeFilters, ariaSortOf, caseColumns, caseSorts, chipsFor, emptyListState, listApiQuery, listStateFromQuery, listStateToQuery, rememberListState, searchMinLength, sortAfterHeaderClick, type CaseSort, type ChipKey, type HeaderColumn, type ListKind, type ListState } from '../content/caseList';
import { rowColumns } from '../content/caseListColumns';
import { loadOutcome } from '../content/loadOutcome';
import { casePageSize, pageRange } from '../content/paging';
import { currentPostedSeq, postedCases } from '../content/liveUpdates';
import { useSession } from '../session/useSession';
import CaseListRow from './CaseListRow.vue';
import Icon from './Icon.vue';
import TableBusy from './TableBusy.vue';

// The one case list (R27): Group > cases, My cases, New cases and New comments. It owns the list state (the address), the
// server calls, search, the quick-filter chips (which ones depends on `kind`, see chipsFor), the sort (the select, and the
// header buttons of the columns), the pages on the desktop and the endless scroll on the phone, and the loading, empty and error
// states. Every row is CaseListRow (mockup 24); the columns follow the server's flags for the whole filtered list (rowColumns).
// `toolbar` adds controls after the chips; `empty` replaces the empty text.
// loader: where the pages come from (the app puts its data layer here); noDrafts: the app has no wizard to open a draft in.
const props = defineProps<{
  kind: ListKind;
  groupId?: string | null;
  highlight?: string | null;
  phoneLayout?: boolean;
  loader?: (groupId: string | null, query: URLSearchParams) => Promise<ApiResult<CasePage>>;
  noDrafts?: boolean;
}>();
const emit = defineEmits<{ loaded: [page: CasePage]; notFound: [] }>();
defineSlots<{
  toolbar?(props: { page: CasePage }): unknown;
  empty?(props: Record<string, never>): unknown;
}>();

const { t, locale } = useI18n();
const route = useRoute();
const router = useRouter();
const session = useSession();

const state = computed(() => listStateFromQuery(route.query, props.kind));
const chips = computed(() => chipsFor[props.kind].filter((chip) => !(props.noDrafts && chip === 'drafts')));
const status = ref<'loading' | 'ready' | 'error'>('loading');
// A load after the first answer keeps the rows and shows only the thin line (R45).
const reloading = ref(false);
const errorKey = ref('');
const cases = ref<CasePage | null>(null);
const items = ref<CaseListItem[]>([]);
const loadingMore = ref(false);
const listEl = ref<HTMLElement | null>(null);
const sentinel = ref<HTMLElement | null>(null);
const searchInput = ref(state.value.search);
// UIMOB1: on a phone the search field and the chips sit behind two icons (a slim row); an active filter shows as a badge on its icon and as a removable chip.
const searchShown = ref(false);
const panelOpen = ref(false);
const searchField = ref<HTMLInputElement | null>(null);
const phone = ref(false);
// LIVE1: the cases that arrived by a live event after this list was (re)loaded, of this list's scope (a group's list: that group; the
// New cases list: any), each once and only while not in the list. The list itself is never changed by an event: the line offers a reload.
const loadedAtSeq = ref(currentPostedSeq());
let sequence = 0;
let searchTimer: ReturnType<typeof setTimeout> | undefined;
let observer: IntersectionObserver | null = null;
let phoneQuery: MediaQueryList | null = null;

const newArrivals = computed(() => {
  if (props.kind !== 'group' && props.kind !== 'newCases') return 0;
  const known = new Set(items.value.map((item) => item.id));
  const arrived = new Set<string>();
  for (const posted of postedCases.value) {
    if (posted.seq > loadedAtSeq.value && (props.kind === 'newCases' || posted.groupId === props.groupId) && !known.has(posted.caseId)) arrived.add(posted.caseId);
  }

  return arrived.size;
});
const range = computed(() => (cases.value ? pageRange(cases.value.page, cases.value.pageSize, cases.value.totalCount) : null));
const filtered = computed(() => state.value.search.trim().length >= searchMinLength || state.value.mine || state.value.unread || state.value.drafts);
const active = computed(() => activeFilters(state.value, chips.value));
const chipCount = computed(() => activeChipCount(active.value));
const columns = computed(() => rowColumns(cases.value));
const showGroup = computed(() => props.kind !== 'group');
const gridClass = computed(() => (columns.value.detail ? 'four' : 'three'));
const sortKeys: Record<CaseSort, string> = {
  newest: 'shell.caseList.sort.newest',
  oldest: 'shell.caseList.sort.oldest',
  activity: 'shell.caseList.sort.activity',
  title: 'shell.caseList.sort.title',
  sender: 'shell.caseList.sort.sender',
  type: 'shell.caseList.sort.type',
  accession: 'shell.caseList.sort.accession',
  bodysite: 'shell.caseList.sort.bodysite',
  'sender-desc': 'shell.caseList.sort.sender',
  'type-desc': 'shell.caseList.sort.type',
  'accession-desc': 'shell.caseList.sort.accession',
  'bodysite-desc': 'shell.caseList.sort.bodysite',
};
const columnOf = (sort: CaseSort) => sort.replace(/-desc$/, '');
const columnAvailable = (column: string) =>
  column === 'sender' || (column === 'type' && columns.value.type) || (column === 'accession' && columns.value.accession) || (column === 'bodysite' && columns.value.bodySite);
// The select offers every sort the list can use (a column the whole list lacks sorts nothing), and always the current one.
const sortChoices = computed(() => caseSorts.filter((sort) => sort === state.value.sort || !(caseColumns as readonly string[]).includes(columnOf(sort)) || columnAvailable(columnOf(sort))));
const sortLabel = (sort: CaseSort) => t(sortKeys[sort]) + (sort.endsWith('-desc') ? ' ↓' : (caseColumns as readonly string[]).includes(sort) ? ' ↑' : '');
const sortBy = (column: HeaderColumn) => setState({ sort: sortAfterHeaderClick(state.value.sort, column) });
const arrow = (column: HeaderColumn) => ({ ascending: 'arrow_drop_up', descending: 'arrow_drop_down', none: null } as const)[ariaSortOf(state.value.sort, column)];
const chipLabels: Record<ChipKey, string> = {
  mine: 'shell.caseList.mine',
  unread: 'shell.caseList.unreadOnly',
  drafts: 'shell.caseList.drafts',
};
const chipTestIds: Record<ChipKey, string> = { mine: 'chip-mine', unread: 'chip-unread', drafts: 'chip-drafts' };

// The list state is the address: typing replaces it (Back should not step through letters), a chip, the sort or a page is a step.
function setState(change: Partial<ListState>, replace = false) {
  const next = { ...state.value, page: 1, ...change };
  const target = { path: route.path, query: listStateToQuery(next) };
  void (replace ? router.replace(target) : router.push(target));
}

function toggle(chip: ChipKey) {
  const on = !state.value[chip];
  const change: Partial<ListState> = chip === 'drafts' ? { drafts: on, mine: false, unread: false } : { [chip]: on };
  setState(change);
}

function onSearch() {
  clearTimeout(searchTimer);
  searchTimer = setTimeout(() => {
    const text = searchInput.value.trim();
    if (text === state.value.search.trim() || (text.length > 0 && text.length < searchMinLength)) return;
    setState({ search: text }, true);
  }, 300);
}

async function toggleSearch() {
  searchShown.value = !searchShown.value;
  if (searchShown.value) {
    await nextTick();
    searchField.value?.focus();
  }
}

function removeFilter(filter: 'search' | ChipKey) {
  if (filter === 'search') {
    searchInput.value = '';
    setState({ search: '' });
  } else {
    setState({ [filter]: false });
  }
}

function clearFilters() {
  searchInput.value = '';
  setState({ ...emptyListState, sort: state.value.sort });
}

const pageLink = (target: number) => ({ path: route.path, query: listStateToQuery({ ...state.value, page: target }) });

async function load() {
  const mine = ++sequence;
  reloading.value = true;
  loadedAtSeq.value = currentPostedSeq();
  if (props.groupId) rememberListState(props.groupId, state.value);
  const result = await (props.loader ?? getCases)(props.groupId ?? null, listApiQuery(phone.value ? { ...state.value, page: 1 } : state.value, casePageSize, null, props.kind, locale.value));
  if (mine !== sequence) return;
  reloading.value = false;

  if (!result.ok) {
    const outcome = loadOutcome(result);
    if (outcome.kind === 'signedOut') {
      await session.refresh();
      await router.replace('/login');
    } else if (outcome.kind === 'notFound') {
      emit('notFound');
    } else {
      errorKey.value = outcome.messageKey;
      status.value = 'error';
    }
    return;
  }

  cases.value = result.data;
  items.value = result.data.items;
  searchInput.value = state.value.search;
  status.value = 'ready';
  emit('loaded', result.data);
  await nextTick();
  observeSentinel();
  const row = props.highlight ? listEl.value?.querySelector<HTMLElement>(`[data-case="${CSS.escape(props.highlight)}"]`) : null;
  if (row) {
    row.querySelector<HTMLElement>('a.title')?.focus({ preventScroll: true });
    row.scrollIntoView({ block: 'center' });
  }
}

// The phone scrolls on: the next items come by keyset (the last answer's cursor) when the end of the list comes into view.
async function loadMore() {
  const current = cases.value;
  if (!phone.value || !current?.nextCursor || loadingMore.value) return;
  const mine = sequence;
  loadingMore.value = true;
  const result = await (props.loader ?? getCases)(props.groupId ?? null, listApiQuery(state.value, casePageSize, current.nextCursor, props.kind, locale.value));
  loadingMore.value = false;
  if (mine !== sequence || !result.ok) return;
  cases.value = result.data;
  items.value = [...items.value, ...result.data.items.filter((item) => !items.value.some((have) => have.id === item.id))];
  await nextTick();
  observeSentinel();
}

function observeSentinel() {
  observer?.disconnect();
  if (phone.value && sentinel.value && typeof IntersectionObserver !== 'undefined') {
    observer = new IntersectionObserver((entries) => {
      if (entries.some((e) => e.isIntersecting)) void loadMore();
    }, { rootMargin: '200px' });
    observer.observe(sentinel.value);
  }
}

function onPhoneChange(event: MediaQueryListEvent) {
  phone.value = event.matches;
  void load();
}

watch(() => [props.groupId, props.kind], () => {
  cases.value = null;
  items.value = [];
  status.value = 'loading';
});
watch(() => [props.groupId, props.kind, locale.value, route.fullPath.split('?')[1] ?? ''], load);
onMounted(() => {
  phoneQuery = window.matchMedia('(max-width: 560px)');
  phone.value = phoneQuery.matches;
  phoneQuery.addEventListener('change', onPhoneChange);
  void load();
});
onBeforeUnmount(() => {
  sequence++;
  clearTimeout(searchTimer);
  observer?.disconnect();
  phoneQuery?.removeEventListener('change', onPhoneChange);
});

defineExpose({ reload: load });
</script>

<template>
  <template v-if="status === 'loading'">
    <div class="filters" aria-hidden="true"><span class="sk sk-filters" /></div>
    <div class="list rowlist busy-host" aria-busy="true" data-testid="case-list-loading">
      <TableBusy loading skeleton variant="list" testid="case-busy" />
    </div>
  </template>
  <template v-else-if="status === 'error'">
    <div class="note bad" role="alert">{{ t(errorKey) }}</div>
    <button type="button" class="sbtn" @click="load">{{ t('shell.retry') }}</button>
  </template>
  <template v-else-if="cases && range">
    <div v-if="phone" class="filters fcompact" data-testid="case-filters-compact">
      <div class="cbar">
        <button
          type="button" class="ibtn2" :class="{ on: searchShown || active.includes('search') }" :aria-expanded="searchShown" :aria-label="t('shell.caseList.searchOpen')"
          data-testid="case-search-toggle" @click="toggleSearch"
        >
          <Icon name="search" size="22" /><span v-if="active.includes('search')" class="fbadge" aria-hidden="true">1</span>
        </button>
        <button
          type="button" class="ibtn2" :class="{ on: panelOpen || chipCount > 0 }" :aria-expanded="panelOpen" aria-controls="case-filter-panel"
          :aria-label="chipCount > 0 ? `${t('shell.caseList.filters')} (${t('shell.caseList.filtersActive', { n: chipCount })})` : t('shell.caseList.filters')"
          data-testid="case-filter-toggle" @click="panelOpen = !panelOpen"
        >
          <Icon name="filter_list" size="22" /><span v-if="chipCount > 0" class="fbadge" aria-hidden="true" data-testid="case-filter-count">{{ chipCount }}</span>
        </button>
        <span class="grow" />
        <select class="sortsel" :value="state.sort" :aria-label="t('shell.caseList.sortLabel')" data-testid="case-sort" @change="setState({ sort: ($event.target as HTMLSelectElement).value as CaseSort })">
          <option v-for="sort in sortChoices" :key="sort" :value="sort">{{ sortLabel(sort) }}</option>
        </select>
      </div>
      <label v-if="searchShown" class="search">
        <Icon name="search" size="20" />
        <input ref="searchField" v-model="searchInput" type="search" :placeholder="t('shell.caseList.search')" :aria-label="t('shell.caseList.search')" maxlength="100" data-testid="case-search" @input="onSearch">
      </label>
      <div v-if="panelOpen" id="case-filter-panel" class="fpanel" data-testid="case-filter-panel">
        <button
          v-for="chip in chips" :key="chip" type="button" class="chip" :class="{ on: state[chip] }" :aria-pressed="state[chip]"
          :disabled="state.drafts && chip !== 'drafts'" :data-testid="chipTestIds[chip]" @click="toggle(chip)"
        >
          {{ t(chipLabels[chip]) }}
        </button>
        <slot name="toolbar" :page="cases" />
      </div>
      <div v-if="active.length > 0" class="achips" data-testid="active-filters">
        <button
          v-for="filter in active" :key="filter" type="button" class="chip on rm" :data-testid="`active-${filter}`"
          :aria-label="t('shell.caseList.removeFilter', { name: filter === 'search' ? state.search.trim() : t(chipLabels[filter]) })" @click="removeFilter(filter)"
        >
          <span class="rmtext">{{ filter === 'search' ? `“${state.search.trim()}”` : t(chipLabels[filter]) }}</span> <Icon name="close" size="16" />
        </button>
      </div>
    </div>
    <div v-else class="filters">
      <label class="search">
        <Icon name="search" size="20" />
        <input v-model="searchInput" type="search" :placeholder="t('shell.caseList.search')" :aria-label="t('shell.caseList.search')" maxlength="100" data-testid="case-search" @input="onSearch">
      </label>
      <button
        v-for="chip in chips" :key="chip" type="button" class="chip" :class="{ on: state[chip] }" :aria-pressed="state[chip]"
        :disabled="state.drafts && chip !== 'drafts'" :data-testid="chipTestIds[chip]" @click="toggle(chip)"
      >
        {{ t(chipLabels[chip]) }}
      </button>
      <slot name="toolbar" :page="cases" />
      <select class="sortsel" :value="state.sort" :aria-label="t('shell.caseList.sortLabel')" data-testid="case-sort" @change="setState({ sort: ($event.target as HTMLSelectElement).value as CaseSort })">
        <option v-for="sort in sortChoices" :key="sort" :value="sort">{{ sortLabel(sort) }}</option>
      </select>
    </div>

    <div class="newline" aria-live="polite">
      <button v-if="newArrivals > 0" type="button" class="linkbtn" data-testid="new-cases-line" @click="load">
        {{ t('shell.caseList.newCasesReload', newArrivals) }}
      </button>
    </div>

    <p v-if="cases.totalCount === 0" class="empty" data-testid="case-empty">
      <template v-if="state.drafts">
        {{ t('shell.caseList.noDrafts') }}
        <RouterLink class="link" to="/drafts" data-testid="drafts-link">{{ t('shell.drafts.title') }}</RouterLink>
      </template>
      <template v-else-if="filtered">{{ t('shell.caseList.noMatch') }}</template>
      <slot v-else name="empty">{{ t('shell.caseList.empty') }}</slot>
      <button v-if="filtered" type="button" class="linkbtn" data-testid="clear-filters" @click="clearFilters">{{ t('shell.caseList.clear') }}</button>
    </p>
    <div v-else class="list rowlist busy-host" :class="gridClass" :aria-busy="reloading">
      <TableBusy :loading="reloading" testid="case-busy" />
      <div>
        <div class="lh" role="group" :aria-label="t('shell.caseList.sortLabel')" data-testid="case-list-header">
          <span />
          <span>{{ t('shell.caseList.colCase') }}</span>
          <span class="c2">
            <span>
              <button type="button" :aria-sort="ariaSortOf(state.sort, 'sender')" data-testid="sort-sender" @click="sortBy('sender')">{{ t('shell.caseList.sort.sender') }} <Icon v-if="arrow('sender')" :name="arrow('sender')!" size="18" /></button>
            </span>
            <template v-if="columns.type">
              <span aria-hidden="true">/</span>
              <span>
                <button type="button" :aria-sort="ariaSortOf(state.sort, 'type')" data-testid="sort-type" @click="sortBy('type')">{{ t('shell.caseList.sort.type') }} <Icon v-if="arrow('type')" :name="arrow('type')!" size="18" /></button>
              </span>
            </template>
          </span>
          <span v-if="columns.detail" class="c1">
            <span v-if="columns.accession">
              <button type="button" :aria-sort="ariaSortOf(state.sort, 'accession')" data-testid="sort-accession" @click="sortBy('accession')">{{ t('shell.caseList.sort.accession') }} <Icon v-if="arrow('accession')" :name="arrow('accession')!" size="18" /></button>
            </span>
            <span v-if="columns.accession && columns.bodySite" aria-hidden="true">/</span>
            <span v-if="columns.bodySite">
              <button type="button" :aria-sort="ariaSortOf(state.sort, 'bodysite')" data-testid="sort-bodysite" @click="sortBy('bodysite')">{{ t('shell.caseList.sort.bodysite') }} <Icon v-if="arrow('bodysite')" :name="arrow('bodysite')!" size="18" /></button>
            </span>
          </span>
          <span class="c3">
            <span>
              <button type="button" :aria-sort="ariaSortOf(state.sort, 'date')" data-testid="sort-date" @click="sortBy('date')">{{ t('shell.caseList.date') }} <Icon v-if="arrow('date')" :name="arrow('date')!" size="18" /></button>
            </span>
          </span>
        </div>
      </div>
      <ul ref="listEl" class="caselist" data-testid="case-list">
        <CaseListRow v-for="item in items" :key="item.id" :item="item" :columns="columns" :show-group="showGroup" :highlight="item.id === highlight" :phone-layout="phoneLayout || phone" />
      </ul>
      <nav v-if="!phone && range.pages > 1" class="pager" :aria-label="t('shell.caseList.pages')">
        <span class="info">{{ t('shell.caseList.range', { from: range.from, to: range.to, total: cases.totalCount }) }}</span>
        <div class="pages">
          <RouterLink v-if="cases.page > 1" class="sbtn" :to="pageLink(cases.page - 1)"><Icon name="chevron_left" size="18" /> {{ t('shell.caseList.previous') }}</RouterLink>
          <span class="pos">{{ t('shell.caseList.pageOf', { page: cases.page, pages: range.pages }) }}</span>
          <RouterLink v-if="cases.page < range.pages" class="sbtn" :to="pageLink(cases.page + 1)">{{ t('shell.caseList.next') }} <Icon name="chevron_right" size="18" /></RouterLink>
        </div>
      </nav>
      <div v-if="phone" ref="sentinel" class="more-load" data-testid="more-load">
        <span v-if="cases.nextCursor">{{ t('shell.caseList.loadingMore') }}</span>
      </div>
    </div>
  </template>
</template>
