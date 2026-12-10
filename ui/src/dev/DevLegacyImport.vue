<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import {
  getLegacyGroups,
  getLegacyRun,
  getLegacyRuns,
  startLegacyImport,
  type LegacyGroup,
  type LegacyReviewKind,
  type LegacyRun,
  type LegacyRunDetails,
  type LegacyRunState,
} from '../api/dev';
import { devErrorKey } from './devErrors';

// The legacy group import (P1b): search the old iPath's groups, start an import, follow its progress and log. The server
// needs Developer and Admin; titles appear only in the review list of a run, never in its log.
const pageSize = 20;
const runPageSize = 10;
const refreshMs = 2000;
const { t, locale } = useI18n();

const text = ref('');
const searched = ref('');
const page = ref(1);
const total = ref(0);
const groups = ref<LegacyGroup[]>([]);
const runs = ref<LegacyRun[]>([]);
const selected = ref<LegacyRunDetails | null>(null);
const loading = ref(false);
const busy = ref(false);
const refusal = ref('');
const notConfigured = ref(false);
const done = ref('');
const pages = computed(() => Math.max(1, Math.ceil(total.value / pageSize)));
let timer: ReturnType<typeof setInterval> | undefined;

// Listed literally so the key check sees them.
const stateKeys: Record<LegacyRunState, string> = {
  Queued: 'dev.legacy.state.Queued',
  Running: 'dev.legacy.state.Running',
  Succeeded: 'dev.legacy.state.Succeeded',
  Failed: 'dev.legacy.state.Failed',
};
const reviewKeys: Record<LegacyReviewKind, string> = {
  GroupRootFolder: 'dev.legacy.review.GroupRootFolder',
  NestedCase: 'dev.legacy.review.NestedCase',
};

const dateTime = computed(
  () => new Intl.DateTimeFormat(locale.value === 'en' ? 'en-GB' : locale.value, { dateStyle: 'medium', timeStyle: 'medium' }),
);
const formatDate = (value: string | null) => (value ? dateTime.value.format(new Date(value)) : '');
const active = (run: LegacyRun) => run.state === 'Queued' || run.state === 'Running';
const refreshing = computed(() => runs.value.some(active) || (selected.value !== null && active(selected.value.run)));

async function loadGroups(nextPage: number) {
  loading.value = true;
  refusal.value = '';
  const result = await getLegacyGroups(searched.value, nextPage, pageSize);
  loading.value = false;
  if (!result.ok) {
    // Not an error on a machine without the legacy database: a plain notice.
    notConfigured.value = result.code === 'LegacyImport.NotConfigured';
    refusal.value = notConfigured.value ? '' : devErrorKey(result, 'developerAndAdmin');
    groups.value = [];
    return;
  }

  page.value = result.data.page;
  total.value = result.data.totalCount;
  groups.value = result.data.items;
}

async function loadRuns() {
  const result = await getLegacyRuns(1, runPageSize);
  if (result.ok) {
    runs.value = result.data.items;
  } else if (!refusal.value) {
    refusal.value = devErrorKey(result, 'developerAndAdmin');
  }
}

async function show(id: string) {
  const result = await getLegacyRun(id);
  if (!result.ok) {
    refusal.value = devErrorKey(result, 'developerAndAdmin');
    return;
  }

  selected.value = result.data;
}

async function search() {
  done.value = '';
  searched.value = text.value.trim();
  await loadGroups(1);
}

async function start(group: LegacyGroup) {
  busy.value = true;
  done.value = '';
  refusal.value = '';
  const result = await startLegacyImport(group.legacyId);
  busy.value = false;
  if (!result.ok) {
    refusal.value = devErrorKey(result, 'developerAndAdmin');
    return;
  }

  done.value = t('dev.legacy.started', { id: group.legacyId });
  await loadRuns();
  await show(result.data.id);
}

// Polls only while something runs, so an idle page sends nothing.
async function tick() {
  if (!refreshing.value) {
    return;
  }

  const wasActive = runs.value.some(active);
  await loadRuns();
  if (selected.value) {
    await show(selected.value.run.id);
  }

  if (wasActive && !runs.value.some(active)) {
    await loadGroups(page.value);
  }
}

onMounted(async () => {
  await Promise.all([loadGroups(1), loadRuns()]);
  timer = setInterval(tick, refreshMs);
});

onUnmounted(() => clearInterval(timer));
</script>

<template>
  <section aria-labelledby="dev-legacy" data-testid="dev-legacy">
    <h2 id="dev-legacy">{{ t('dev.legacy.title') }}</h2>
    <form class="tools" @submit.prevent="search">
      <label for="dev-legacy-search">{{ t('dev.legacy.search') }}</label>
      <input id="dev-legacy-search" v-model="text" class="inp" type="search">
      <button type="submit" class="sbtn" :disabled="loading">{{ t('dev.legacy.searchButton') }}</button>
    </form>
    <p v-if="refusal" class="note bad" role="alert">{{ t(refusal) }}</p>
    <p v-if="notConfigured" class="note" data-testid="dev-legacy-not-configured">{{ t('dev.error.LegacyImport.NotConfigured') }}</p>
    <p v-if="done" class="note ok" role="status">{{ done }}</p>
    <p v-if="loading && groups.length === 0">{{ t('common.loading') }}</p>
    <p v-else-if="groups.length === 0 && !refusal && !notConfigured">{{ t('dev.legacy.empty') }}</p>
    <template v-if="groups.length > 0">
      <table class="devtable">
        <thead>
          <tr>
            <th>{{ t('dev.legacy.group') }}</th>
            <th>{{ t('dev.legacy.communities') }}</th>
            <th>{{ t('dev.legacy.cases') }}</th>
            <th>{{ t('dev.legacy.members') }}</th>
            <th>{{ t('dev.legacy.lastActivity') }}</th>
            <th>{{ t('dev.legacy.imported') }}</th>
            <th>{{ t('dev.users.actions') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="group in groups" :key="group.legacyId" :data-legacy-group="group.legacyId">
            <td>{{ group.name }} <small>#{{ group.legacyId }}</small></td>
            <td>{{ group.communities.map((c) => c.name).join(', ') }}</td>
            <td>{{ group.caseCount }}</td>
            <td>{{ group.memberCount }}</td>
            <td>{{ formatDate(group.lastActivity) }}</td>
            <td>{{ group.importedGroupId ? t('dev.yes') : t('dev.no') }}</td>
            <td>
              <button
                type="button" class="sbtn sm" :disabled="busy || !group.homeCommunityDecided"
                :aria-label="t('dev.actionFor', { action: t('dev.legacy.import'), user: group.name })"
                @click="start(group)"
              >
                {{ group.importedGroupId ? t('dev.legacy.reimport') : t('dev.legacy.import') }}
              </button>
              <small v-if="!group.homeCommunityDecided">{{ t('dev.legacy.undecided') }}</small>
            </td>
          </tr>
        </tbody>
      </table>
      <div class="tools">
        <button type="button" class="sbtn" :disabled="loading || page <= 1" @click="loadGroups(page - 1)">{{ t('dev.paging.previous') }}</button>
        <span>{{ t('dev.paging.summary', { page, pages, total }) }}</span>
        <button type="button" class="sbtn" :disabled="loading || page >= pages" @click="loadGroups(page + 1)">{{ t('dev.paging.next') }}</button>
      </div>
    </template>

    <h3>{{ t('dev.legacy.runs') }}</h3>
    <p v-if="refreshing" class="sub" role="status">{{ t('dev.legacy.refreshing') }}</p>
    <p v-if="runs.length === 0">{{ t('dev.legacy.noRuns') }}</p>
    <table v-else class="devtable" data-testid="dev-legacy-runs">
      <thead>
        <tr>
          <th>{{ t('dev.legacy.startedOn') }}</th>
          <th>{{ t('dev.legacy.group') }}</th>
          <th>{{ t('dev.legacy.stateLabel') }}</th>
          <th>{{ t('dev.legacy.phase') }}</th>
          <th>{{ t('dev.legacy.attempts') }}</th>
          <th>{{ t('dev.legacy.lastError') }}</th>
          <th>{{ t('dev.users.actions') }}</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="run in runs" :key="run.id" :data-run="run.id">
          <td>{{ formatDate(run.startedOn) }}</td>
          <td>{{ run.groupName ?? '' }} <small>#{{ run.legacyGroupId }}</small></td>
          <td>{{ t(stateKeys[run.state] ?? 'common.error.generic') }}</td>
          <td>{{ run.phase }}</td>
          <td>{{ run.attempts }}</td>
          <td>{{ run.lastError ?? '' }}</td>
          <td>
            <button
              type="button" class="sbtn sm"
              :aria-label="t('dev.actionFor', { action: t('dev.legacy.show'), user: String(run.legacyGroupId) })"
              @click="show(run.id)"
            >
              {{ t('dev.legacy.show') }}
            </button>
          </td>
        </tr>
      </tbody>
    </table>

    <div v-if="selected" data-testid="dev-legacy-run">
      <h3>{{ t('dev.legacy.details', { id: selected.run.legacyGroupId }) }}</h3>
      <p>{{ t('dev.legacy.stateLabel') }}: {{ t(stateKeys[selected.run.state] ?? 'common.error.generic') }} · {{ t('dev.legacy.phase') }}: {{ selected.run.phase }}</p>
      <h4>{{ t('dev.legacy.counts') }}</h4>
      <table class="devtable" data-testid="dev-legacy-counts">
        <thead>
          <tr>
            <th>{{ t('dev.legacy.kind') }}</th>
            <th>{{ t('dev.legacy.outcome') }}</th>
            <th>{{ t('dev.legacy.reason') }}</th>
            <th>{{ t('dev.legacy.count') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="count in selected.counts" :key="`${count.kind}|${count.outcome}|${count.reason}`">
            <td>{{ count.kind }}</td>
            <td>{{ count.outcome }}</td>
            <td>{{ count.reason ?? '' }}</td>
            <td>{{ count.count }}</td>
          </tr>
        </tbody>
      </table>
      <h4>{{ t('dev.legacy.reviewTitle') }}</h4>
      <p v-if="selected.review.length === 0">{{ t('dev.legacy.noReview') }}</p>
      <table v-else class="devtable" data-testid="dev-legacy-review">
        <thead>
          <tr>
            <th>{{ t('dev.legacy.review.kind') }}</th>
            <th>{{ t('dev.legacy.review.legacyId') }}</th>
            <th>{{ t('dev.legacy.review.title') }}</th>
            <th>{{ t('dev.legacy.cases') }}</th>
            <th>{{ t('dev.legacy.images') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="item in selected.review" :key="`${item.kind}|${item.legacyId}`">
            <td>{{ t(reviewKeys[item.kind] ?? 'common.error.generic') }}</td>
            <td>{{ item.legacyId }}<template v-if="item.parentLegacyId"> ({{ item.parentLegacyId }})</template></td>
            <td>{{ item.title ?? '' }}</td>
            <td>{{ item.caseCount }}</td>
            <td>{{ item.imageCount }}</td>
          </tr>
        </tbody>
      </table>
      <h4>{{ t('dev.legacy.log') }}</h4>
      <ol class="devlog" data-testid="dev-legacy-log">
        <li v-for="(line, index) in selected.log" :key="index"><time :datetime="line.at">{{ formatDate(line.at) }}</time> {{ line.text }}</li>
      </ol>
    </div>
  </section>
</template>
