<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { countNews, searchNews, type NewsItem } from '../api/news';
import type { GridRequest } from '../api/admin';
import NewsEditor from '../components/NewsEditor.vue';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { visibilityOf } from '../news/newsDisplay';
import AdminGrid, { type ChipCounts } from './AdminGrid.vue';
import type { GridHandle } from './gridHandle';
import Icon from '../components/Icon.vue';

// Mockup 20, News tab: the list of §14 (count, search, chips, title with a pin, date, visible to, author); a row opens the editor, the
// button opens it for new news. The same editor is used in place on the home page.
const { t, locale } = useI18n();
const grid = ref<GridHandle | null>(null);
const editing = ref<NewsItem | 'new' | null>(null);
const chips = computed(() => [
  { key: 'all', label: t('content.news.chip.all') },
  { key: 'pinned', label: t('content.news.chip.pinned') },
  { key: 'public', label: t('content.news.chip.public') },
  { key: 'signedIn', label: t('content.news.chip.signedIn') },
  { key: 'community', label: t('content.news.chip.community') },
]);
const columns = computed(() => [
  { key: 'title', label: t('content.news.col.title'), sortable: true },
  { key: 'date', label: t('content.news.col.date'), sortable: true, hidePhone: true, cls: 'col-fix' },
  { key: 'visible', label: t('content.news.col.visible'), hidePhone: true },
  { key: 'author', label: t('content.news.col.author'), hidePhone: true },
]);

async function load(request: GridRequest) {
  const result = await searchNews(request);
  if (!result.ok) return { ok: false as const };
  return { ok: true as const, items: result.data.items, total: result.data.totalCount };
}

async function loadCounts(request: GridRequest): Promise<ChipCounts | null> {
  const result = await countNews(request.search);
  return result.ok ? { ...result.data } : null;
}

const visible = (item: NewsItem) => {
  const kind = visibilityOf(item);
  return kind === 'community'
    ? t('content.news.vis.community', { name: item.communityName ?? '' })
    : kind === 'signedIn' ? t('content.news.vis.signedIn') : t('content.news.vis.public');
};

function done() {
  editing.value = null;
  void grid.value?.reload();
}
</script>

<template>
  <AdminGrid
    ref="grid" :title="t('content.news.title')" :columns="columns" testid="content-news" :load="load" :chips="chips" :load-counts="loadCounts"
    :address="false" heading="h2" :search-placeholder="t('content.news.search')"
  >
    <template #actions>
      <button type="button" class="abtn adm" data-testid="content-news-new" @click="editing = 'new'"><Icon name="add" size="18" /> {{ t('content.news.new') }}</button>
    </template>
    <template #cell-title="{ row }">
      <button type="button" class="linkbtn" :data-testid="`content-news-open-${row.id}`" @click="editing = row">
        <span v-if="row.pinned" class="pin" aria-hidden="true">📌 </span>{{ row.title }}
      </button>
      <small class="pline">{{ formatShortDate(row.publishedOn, locale as Locale) }} · {{ visible(row) }}</small>
    </template>
    <template #cell-date="{ row }"><span class="nw">{{ formatShortDate(row.publishedOn, locale as Locale) }}</span></template>
    <template #cell-visible="{ row }">{{ visible(row) }}</template>
    <template #cell-author="{ row }">{{ row.authorName ?? '' }}</template>
  </AdminGrid>
  <NewsEditor v-if="editing" :item="editing === 'new' ? null : editing" @saved="done" @deleted="done" @close="editing = null" />
</template>
