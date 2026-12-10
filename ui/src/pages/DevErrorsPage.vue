<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import AppShell from '../components/AppShell.vue';
import CopyButton from '../components/CopyButton.vue';
import { getErrorLogEntry, searchErrorLog, type ErrorLogDetail, type ErrorLogRow } from '../api/errorLog';
import { copyText, emptyFilter, toQuery } from '../dev/errorLogFilter';
import { devErrorKey } from '../dev/devErrors';

// ERRLOG1, Developer > Errors: the Error and Fatal events of the server, newest first. Desktop only. The route is for the Developer role (router.ts); the
// server refuses everyone else. The list shows the route template and the masked text; a row opens its entry with the full stack trace and a copy button.
const pageSize = 25;
const { t, locale } = useI18n();

const filter = ref(emptyFilter());
const page = ref(1);
const total = ref(0);
const rows = ref<ErrorLogRow[]>([]);
const loading = ref(false);
const refusal = ref('');
const detail = ref<ErrorLogDetail | null>(null);
const detailRefusal = ref('');
const pages = computed(() => Math.max(1, Math.ceil(total.value / pageSize)));
const dateTime = computed(
  () => new Intl.DateTimeFormat(locale.value === 'en' ? 'en-GB' : locale.value, { dateStyle: 'medium', timeStyle: 'medium' }),
);

async function load(nextPage: number) {
  loading.value = true;
  refusal.value = '';
  const result = await searchErrorLog(toQuery(filter.value, nextPage, pageSize));
  loading.value = false;
  if (!result.ok) {
    refusal.value = devErrorKey(result, 'developer');
    rows.value = [];
    return;
  }

  page.value = result.data.page;
  total.value = result.data.totalCount;
  rows.value = result.data.items;
}

async function open(row: ErrorLogRow) {
  detailRefusal.value = '';
  const result = await getErrorLogEntry(row.id);
  if (!result.ok) {
    detail.value = null;
    detailRefusal.value = devErrorKey(result, 'developer');
    return;
  }

  detail.value = result.data;
}

function clear() {
  filter.value = emptyFilter();
  detail.value = null;
  void load(1);
}

onMounted(() => load(1));
</script>

<template>
  <AppShell>
    <main class="dev" data-testid="dev-errors">
      <h1 tabindex="-1">{{ t('dev.errors.title') }}</h1>
      <p class="sub">{{ t('dev.errors.intro') }}</p>
      <form class="tools" data-testid="dev-errors-filter" @submit.prevent="load(1)">
        <label for="err-level">{{ t('dev.errors.level') }}</label>
        <select id="err-level" v-model="filter.level" class="inp">
          <option value="">{{ t('dev.errors.allLevels') }}</option>
          <option value="Error">{{ t('dev.errors.levelError') }}</option>
          <option value="Fatal">{{ t('dev.errors.levelFatal') }}</option>
        </select>
        <label for="err-text">{{ t('dev.errors.text') }}</label>
        <input id="err-text" v-model="filter.text" class="inp" type="search" maxlength="100" :placeholder="t('dev.errors.textHint')">
        <label for="err-from">{{ t('dev.errors.from') }}</label>
        <input id="err-from" v-model="filter.fromDate" class="inp" type="date">
        <label for="err-to">{{ t('dev.errors.to') }}</label>
        <input id="err-to" v-model="filter.toDate" class="inp" type="date">
        <button type="submit" class="sbtn" :disabled="loading">{{ t('dev.errors.apply') }}</button>
        <button type="button" class="sbtn" :disabled="loading" @click="clear">{{ t('dev.errors.clear') }}</button>
      </form>
      <p v-if="refusal" class="note bad" role="alert">{{ t(refusal) }}</p>
      <p v-if="loading && rows.length === 0">{{ t('common.loading') }}</p>
      <p v-else-if="rows.length === 0 && !refusal" data-testid="dev-errors-empty">{{ t('dev.errors.empty') }}</p>
      <table v-if="rows.length > 0" class="devtable" data-testid="dev-errors-table">
        <thead>
          <tr>
            <th>{{ t('dev.errors.when') }}</th>
            <th>{{ t('dev.errors.level') }}</th>
            <th>{{ t('dev.errors.count') }}</th>
            <th>{{ t('dev.errors.message') }}</th>
            <th>{{ t('dev.errors.request') }}</th>
            <th><span class="sr-only">{{ t('dev.errors.open') }}</span></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in rows" :key="row.id" :class="{ sel: detail?.id === row.id }">
            <td class="nw">{{ dateTime.format(new Date(row.occurredOn)) }}</td>
            <td>{{ row.level }}</td>
            <td>{{ row.count }}</td>
            <td class="msg">{{ row.message }}<small v-if="row.exceptionType" class="type">{{ row.exceptionType }}</small></td>
            <td class="nw">{{ row.requestMethod }} {{ row.requestPath }}</td>
            <td><button type="button" class="sbtn sm" :data-testid="`dev-error-open-${row.id}`" @click="open(row)">{{ t('dev.errors.open') }}</button></td>
          </tr>
        </tbody>
      </table>
      <div v-if="rows.length > 0" class="tools">
        <button type="button" class="sbtn" :disabled="loading || page <= 1" @click="load(page - 1)">{{ t('dev.paging.previous') }}</button>
        <span>{{ t('dev.paging.summary', { page, pages, total }) }}</span>
        <button type="button" class="sbtn" :disabled="loading || page >= pages" @click="load(page + 1)">{{ t('dev.paging.next') }}</button>
      </div>
      <p v-if="detailRefusal" class="note bad" role="alert">{{ t(detailRefusal) }}</p>
      <section v-if="detail" aria-labelledby="dev-error-detail" data-testid="dev-error-detail">
        <h2 id="dev-error-detail">{{ t('dev.errors.detail') }}</h2>
        <dl class="facts">
          <dt>{{ t('dev.errors.when') }}</dt><dd>{{ dateTime.format(new Date(detail.occurredOn)) }}</dd>
          <dt>{{ t('dev.errors.level') }}</dt><dd>{{ detail.level }}<template v-if="detail.count > 1"> · {{ t('dev.errors.times', { count: detail.count }) }}</template></dd>
          <dt>{{ t('dev.errors.message') }}</dt><dd>{{ detail.message }}</dd>
          <dt>{{ t('dev.errors.request') }}</dt><dd>{{ detail.requestMethod }} {{ detail.requestPath }}</dd>
          <dt>{{ t('dev.errors.trace') }}</dt><dd class="mono">{{ detail.traceId }}</dd>
          <dt>{{ t('dev.errors.user') }}</dt><dd class="mono">{{ detail.userId }}</dd>
          <dt>{{ t('dev.errors.version') }}</dt><dd>{{ detail.appVersion }}</dd>
        </dl>
        <div class="tools">
          <h3>{{ t('dev.errors.stack') }}</h3>
          <CopyButton :text="copyText(detail)" :label="t('dev.errors.copy')" :name="t('dev.errors.copyName')" />
        </div>
        <pre class="stack" data-testid="dev-error-stack">{{ detail.stackTrace ?? t('dev.errors.noStack') }}</pre>
      </section>
    </main>
  </AppShell>
</template>

<style scoped>
.nw { white-space: nowrap; }
.msg { max-width: 640px; overflow-wrap: anywhere; }
.type { display: block; color: var(--text-3); font-family: ui-monospace, Consolas, monospace; font-size: 12px; }
.sel { background: var(--surface-2); }
.facts { display: grid; grid-template-columns: max-content 1fr; gap: 4px 16px; margin: 0 0 12px; font-size: 13px; }
.facts dt { color: var(--text-3); }
.facts dd { margin: 0; overflow-wrap: anywhere; }
.mono { font-family: ui-monospace, Consolas, monospace; }
.stack { margin: 0; padding: 10px 12px; max-height: 480px; overflow: auto; font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; line-height: 1.45; background: var(--surface-2); border: 1px solid var(--line); border-radius: 6px; white-space: pre; }
h3 { font-size: 14px; margin: 0; }
</style>
