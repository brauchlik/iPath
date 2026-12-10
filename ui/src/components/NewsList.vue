<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { getNews, saveNews, type NewsItem } from '../api/news';
import { formatDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { newestFreshId, visibilityOf } from '../news/newsDisplay';
import MarkdownView from './MarkdownView.vue';
import NewsEditor from './NewsEditor.vue';
import Icon from './Icon.vue';

// The news of the front page and the home page (CT1). The server filters by who is asking (anonymous, signed in, member of a
// community), so this shows whatever it is given. `admin`: the amber in-place tools of mockup 20, for system admins only (the server
// refuses everyone else anyway). `limit`: the first n items with a link to the whole list; none: the whole list, paged.
const props = withDefaults(defineProps<{ admin?: boolean; limit?: number }>(), { admin: false, limit: undefined });
const { t, locale } = useI18n();

const pageSize = computed(() => props.limit ?? 20);
const items = ref<NewsItem[]>([]);
const total = ref(0);
const status = ref<'loading' | 'ready' | 'error'>('loading');
const page = ref(1);
const open = ref(new Set<string>());
// Items whose text does not fit in the clamped three lines; only they get "Read more" / "Show less" (U1.1 design review).
const clipped = ref(new Set<string>());
const list = ref<HTMLElement | null>(null);
const editing = ref<NewsItem | 'new' | null>(null);
const pinFailed = ref(false);

const freshId = computed(() => newestFreshId(items.value, new Date()));
const moreToShow = computed(() => items.value.length < total.value);

async function load(next = 1) {
  const result = await getNews(next, pageSize.value);
  if (!result.ok) {
    status.value = 'error';
    return;
  }

  items.value = next === 1 ? result.data.items : [...items.value, ...result.data.items];
  total.value = result.data.totalCount;
  page.value = next;
  status.value = 'ready';
  if (next === 1) {
    const fresh = newestFreshId(items.value, new Date());
    open.value = new Set(fresh ? [fresh] : []);
  }

  await nextTick();
  measure();
}

function toggle(id: string) {
  const next = new Set(open.value);
  if (!next.delete(id)) {
    next.add(id);
  }
  open.value = next;
}

// Measured in the clamped state: an open item is closed for the moment of the measurement and opened again in the same
// task, so nothing is painted in between.
function measure() {
  const found = new Set<string>();
  for (const item of list.value?.querySelectorAll<HTMLElement>('li[data-id]') ?? []) {
    const wasOpen = item.classList.contains('open');
    item.classList.remove('open');
    const text = item.querySelector<HTMLElement>('.txt');
    if (text && text.scrollHeight > text.clientHeight + 1) {
      found.add(item.dataset.id as string);
    }
    if (wasOpen) item.classList.add('open');
  }

  clipped.value = found;
}

async function togglePin(item: NewsItem) {
  pinFailed.value = false;
  const result = await saveNews(item.id, item.version, { title: item.title, body: item.body, audience: item.audience, communityId: item.communityId, pinned: !item.pinned });
  if (!result.ok) {
    pinFailed.value = true;
    return;
  }

  await load(1);
}

async function afterEdit() {
  editing.value = null;
  await load(1);
}

const badge = (item: NewsItem) => {
  const kind = visibilityOf(item);
  return kind === 'community' ? t('news.communityOnly', { name: item.communityName ?? '' }) : kind === 'signedIn' ? t('news.signedInOnly') : '';
};

let observer: ResizeObserver | null = null;
onMounted(async () => {
  await load();
  observer = new ResizeObserver(() => measure());
  if (list.value) observer.observe(list.value);
});
onBeforeUnmount(() => observer?.disconnect());
watch(locale, async () => {
  await nextTick();
  measure();
});
</script>

<template>
  <section class="news" aria-labelledby="news-heading">
    <h2 id="news-heading" class="sechead">
      {{ t('news.title') }}
      <span class="grow" />
      <button v-if="admin" type="button" class="mini icon-only" data-testid="news-add" :aria-label="t('news.addNews')" :title="t('news.addNews')" @click="editing = 'new'"><Icon name="add" size="16" /></button>
    </h2>
    <p v-if="pinFailed" class="note bad" role="alert" data-testid="news-pin-failed">{{ t('content.error.Conflict.Concurrency') }}</p>
    <p v-if="status === 'error'" class="empty" data-testid="news-error">{{ t('common.error.generic') }}</p>
    <p v-else-if="status === 'ready' && items.length === 0" class="empty" data-testid="news-empty">{{ t('news.empty') }}</p>
    <ul ref="list">
      <li
        v-for="item in items" :key="item.id" class="item" :class="{ open: open.has(item.id) }" :data-id="item.id"
        :data-testid="`news-${item.id}`"
      >
        <span v-if="admin" class="tools">
          <button
            type="button" class="mini" :aria-label="item.pinned ? t('news.unpin') : t('news.pin')" :aria-pressed="item.pinned"
            data-testid="news-pin" @click="togglePin(item)"
          >
            <span aria-hidden="true">{{ item.pinned ? '📍' : '📌' }}</span>
          </button>
          <button type="button" class="mini" :aria-label="t('news.edit')" data-testid="news-edit" @click="editing = item"><Icon name="edit" size="16" /></button>
        </span>
        <time :datetime="item.publishedOn">{{ formatDate(item.publishedOn, locale as Locale) }}</time>
        <span v-if="item.id === freshId" class="new-tag">{{ t('news.new') }}</span>
        <h3>
          <span v-if="item.pinned" class="pin" aria-hidden="true">📌 </span>{{ item.title }}
          <span v-if="badge(item)" class="badge">{{ badge(item) }}</span>
        </h3>
        <div :id="`news-text-${item.id}`" class="txt">
          <MarkdownView :source="item.body" :heading-offset="2" />
        </div>
        <p v-if="open.has(item.id)" class="sig">{{ t('news.signature') }}</p>
        <button
          v-if="clipped.has(item.id)" type="button" class="rm" :aria-expanded="open.has(item.id) ? 'true' : 'false'"
          :aria-controls="`news-text-${item.id}`" @click="toggle(item.id)"
        >
          {{ open.has(item.id) ? t('news.showLess') : t('news.readMore') }}
        </button>
      </li>
    </ul>
    <button v-if="limit === undefined && moreToShow" type="button" class="sbtn" data-testid="news-more" @click="load(page + 1)">{{ t('news.showMore') }}</button>
    <RouterLink v-if="limit !== undefined && total > items.length" class="allnews" to="/news" data-testid="news-all">{{ t('news.allNews') }} <Icon name="chevron_right" size="16" /></RouterLink>
    <NewsEditor v-if="editing" :item="editing === 'new' ? null : editing" @saved="afterEdit" @deleted="afterEdit" @close="editing = null" />
  </section>
</template>
