<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getValueSetFolder, type ValueSetFolder } from '../api/system';
import { listValueSets, type ValueSetInfo } from '../api/valueSets';

// VS1: read only. What the server loaded from its value set folder at startup; with nothing loaded, the setting and the folder's name
// (never its full path) and what to do. The server sends only the last path segment.
const { t, n, locale } = useI18n();
const sets = ref<ValueSetInfo[] | null>(null);
const folder = ref<ValueSetFolder | null>(null);
const failed = ref(false);

onMounted(async () => {
  const [list, where] = await Promise.all([listValueSets(locale.value), getValueSetFolder()]);
  if (list.ok && where.ok) {
    sets.value = list.data;
    folder.value = where.data;
  } else {
    failed.value = true;
  }
});
</script>

<template>
  <section class="gcard" data-testid="system-value-sets">
    <div class="shead"><h2>{{ t('admin.system.valueSets.title') }}</h2></div>
    <p v-if="failed" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="!sets || !folder" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <p v-else-if="sets.length === 0" class="intro" data-testid="value-sets-empty">
      {{ folder.folderName
        ? t('admin.system.valueSets.empty', { setting: folder.setting, folder: folder.folderName })
        : t('admin.system.valueSets.emptyUnset', { setting: folder.setting }) }}
    </p>
    <template v-else>
      <p class="intro">{{ t('admin.system.valueSets.intro') }}</p>
      <div class="tscroll">
        <table class="admintable" data-testid="value-sets-table">
          <thead>
            <tr>
              <th scope="col">{{ t('admin.system.valueSets.id') }}</th>
              <th scope="col">{{ t('admin.system.valueSets.type') }}</th>
              <th scope="col">{{ t('admin.system.valueSets.languages') }}</th>
              <th scope="col">{{ t('admin.system.valueSets.codes') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="set in sets" :key="set.id" :data-testid="`value-set-${set.id}`">
              <td class="mono">{{ set.id }}</td>
              <td>{{ set.kind === 'morphology' ? t('admin.system.valueSets.kind.morphology') : t('admin.system.valueSets.kind.topography') }}</td>
              <td>{{ set.languages.join(', ') }}</td>
              <td class="num">{{ n(set.codeCount) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
    </template>
  </section>
</template>

<style scoped>
.shead { padding: 10px 14px; border-bottom: 1px solid var(--line); }
.shead h2 { margin: 0; font-size: 15px; font-weight: 600; }
.intro { margin: 0; padding: 12px 14px; font-size: 13px; color: var(--text-2); }
.mono { font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; }
.num { font-variant-numeric: tabular-nums; }
</style>
