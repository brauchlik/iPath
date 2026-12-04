<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getLegacyImagesOverview, type LegacyImagesOverview, type LegacyImageStatus } from '../api/system';

// IMG1: the old images served read-only from the legacy share. Counts per status and whether the feature is on; no paths, no file names, no
// actions (the check pass is a command on the server).
const { t, n } = useI18n();
const overview = ref<LegacyImagesOverview | null>(null);
const failed = ref(false);
const labels = computed<Record<LegacyImageStatus, string>>(() => ({
  NotChecked: t('admin.system.legacyImages.status.NotChecked'),
  OnShare: t('admin.system.legacyImages.status.OnShare'),
  Moved: t('admin.system.legacyImages.status.Moved'),
  Missing: t('admin.system.legacyImages.status.Missing'),
  NeedsConversion: t('admin.system.legacyImages.status.NeedsConversion'),
}));

onMounted(async () => {
  const result = await getLegacyImagesOverview();
  if (result.ok) overview.value = result.data;
  else failed.value = true;
});
</script>

<template>
  <section class="gcard" data-testid="legacy-images">
    <div class="shead"><h2>{{ t('admin.system.legacyImages.title') }}</h2></div>
    <p v-if="failed" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="!overview" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <template v-else>
      <p class="intro" data-testid="legacy-images-state">
        <template v-if="!overview.enabled">{{ t('admin.system.legacyImages.off') }}</template>
        <template v-else-if="!overview.reachable">{{ t('admin.system.legacyImages.unreachable') }}</template>
        <template v-else>{{ t('admin.system.legacyImages.on') }}</template>
      </p>
      <dl class="kv">
        <template v-for="entry in overview.counts" :key="entry.status">
          <dt>{{ labels[entry.status] }}</dt>
          <dd :data-testid="`legacy-images-${entry.status}`">{{ n(entry.count) }}</dd>
        </template>
        <dt class="total">{{ t('admin.system.legacyImages.total') }}</dt>
        <dd class="total" data-testid="legacy-images-total">{{ n(overview.total) }}</dd>
        <dt>{{ t('admin.system.legacyImages.files') }}</dt>
        <dd data-testid="legacy-images-files">{{ n(overview.files) }}</dd>
      </dl>
    </template>
  </section>
</template>

<style scoped>
.gcard { margin-top: 16px; }
.shead { padding: 10px 14px; border-bottom: 1px solid var(--line); }
.shead h2 { margin: 0; font-size: 15px; font-weight: 600; }
.intro { margin: 0; padding: 10px 14px 0; font-size: 13px; color: var(--text-2); }
.kv { display: grid; grid-template-columns: 220px 1fr; gap: 6px 16px; font-size: 13px; padding: 14px; margin: 0; }
.kv dt { color: var(--text-3); }
.kv dd { margin: 0; font-variant-numeric: tabular-nums; }
.total { font-weight: 600; }
</style>
