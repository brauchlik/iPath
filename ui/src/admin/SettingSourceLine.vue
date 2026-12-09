<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';

// SETSRC1: read-only "in use" line of a setting that has two possible sources: the server's own configuration (environment) or the admin page (database).
// Shows only what the server reports as in force; never a secret (the lines say "set" or "not set"). Mixed: some values from each source (push).
export type SettingSource = 'None' | 'Settings' | 'Configuration' | 'Mixed';

// idle: the values are saved or configured but not used right now (switched off, not complete, not readable): the title then says where they come from, not "In use".
const props = defineProps<{ source: SettingSource; lines: readonly string[]; testid?: string; idle?: boolean }>();
const { t } = useI18n();

const sourceTexts: Readonly<Record<SettingSource, string>> = {
  None: 'admin.source.none',
  Settings: 'admin.source.settings',
  Configuration: 'admin.source.configuration',
  Mixed: 'admin.source.mixed',
};
const title = computed(() => (props.source === 'None' ? t(sourceTexts.None) : t(props.idle ? 'admin.source.idle' : 'admin.source.inUse', { source: t(sourceTexts[props.source]) })));
</script>

<template>
  <p class="srcline" :class="`src-${source.toLowerCase()}`" :data-source="source" :data-testid="testid">
    <b>{{ title }}</b>
    <span v-if="lines.length > 0" class="srcvals"> {{ lines.join(' · ') }}</span>
  </p>
</template>

<style scoped>
.srcline { margin: 6px 18px 8px; padding: 7px 10px; border: 1px solid var(--line); border-radius: 6px; background: var(--surface-2, transparent); font-size: 13px; line-height: 1.45; overflow-wrap: anywhere; }
.srcvals { color: var(--text-2, inherit); }
</style>
