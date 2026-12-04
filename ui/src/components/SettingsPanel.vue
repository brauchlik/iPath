<script setup lang="ts">
import { computed, reactive } from 'vue';
import { useI18n } from 'vue-i18n';
import { changedSettings, groupSettings, type SettingDescriptor, type SettingSection } from '../content/settings';
import FoldPanel from './FoldPanel.vue';
import SettingRow from './SettingRow.vue';
import StickySaveBar from './StickySaveBar.vue';

// Renders a list of setting descriptors and asks the owner to save what changed. It knows nothing about groups: the owner
// builds the descriptors (with messages and the caller's rights) and does the saving.
// sticky (R43): Save and Cancel are the page's StickySaveBar; without it (a dialog) they stay at the end of the form. failure: a refusal
// that belongs to no field, shown in the bar.
// sections (REVIEW3, R15): the expandable panels, in order; a setting names its panel with `section`. The first panel starts open; a panel with a
// refusal message or a changed value opens by itself. The one Save is the page's, so what was typed in a closed panel is saved with the rest.
const props = defineProps<{ settings: readonly SettingDescriptor[]; saving?: boolean; saved?: boolean; sticky?: boolean; failure?: string; sections?: readonly SettingSection[] }>();
const emit = defineEmits<{ save: [changes: Record<string, string>]; cancel: [] }>();
const { t } = useI18n();

const drafts = reactive<Record<string, string>>(Object.fromEntries(props.settings.map((s) => [s.key, s.value])));
const changes = computed(() => changedSettings(props.settings, drafts));
const dirty = computed(() => Object.keys(changes.value).length > 0);
const anyEditable = computed(() => props.settings.some((s) => s.editable));
// A field's refusal sits at the field, which may be off screen: the bar says it too.
const failureText = computed(() => props.failure || props.settings.find((s) => s.message)?.message || '');
const barMessage = computed(() => failureText.value || (props.saved ? t('shell.settings.saved') : ''));
const submit = () => {
  if (!props.sticky) emit('save', changes.value);
};
// Cancel discards what was typed (the dialog also closes).
function cancel() {
  for (const setting of props.settings) drafts[setting.key] = setting.value;
  emit('cancel');
}
const grouped = computed(() => groupSettings(props.settings, props.sections ?? []));
const attention = (key: string) => grouped.value.find((g) => g.key === key)?.settings.some((s) => !!s.message || s.key in changes.value) ?? false;
</script>

<template>
  <form class="panel" data-testid="settings-panel" @submit.prevent="submit">
    <template v-if="grouped.length">
      <FoldPanel v-for="(section, i) in grouped" :key="section.key" :title="section.label" :open="i === 0" :attention="attention(section.key)" :data-section="section.key">
        <SettingRow v-for="setting in section.settings" :key="setting.key" :setting="setting" :model-value="drafts[setting.key] ?? ''" @update:model-value="drafts[setting.key] = $event" />
      </FoldPanel>
    </template>
    <div v-else class="srows">
      <SettingRow v-for="setting in settings" :key="setting.key" :setting="setting" :model-value="drafts[setting.key] ?? ''" @update:model-value="drafts[setting.key] = $event" />
    </div>
    <slot />
    <StickySaveBar
      v-if="sticky && anyEditable" :dirty="dirty" :saving="saving" :message="barMessage" :failed="failureText !== ''" save-testid="settings-save"
      cancel-testid="settings-cancel" :message-testid="failureText ? 'settings-bar-message' : 'settings-saved'" @save="emit('save', changes)" @cancel="cancel"
    />
    <div v-else-if="anyEditable" class="pfoot">
      <span v-if="saved" class="ok-text" role="status" data-testid="settings-saved">{{ t('shell.settings.saved') }}</span>
      <button type="button" class="sbtn" data-testid="settings-cancel" @click="cancel">{{ t('common.cancel') }}</button>
      <button type="submit" class="sbtn pri" :disabled="saving || !dirty" data-testid="settings-save">{{ t('common.save') }}</button>
    </div>
  </form>
</template>
