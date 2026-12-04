<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import { saveCommunityTaskSettings } from '../api/tasks';
import type { TaskSettings } from '../api/types';
import SettingsPanel from '../components/SettingsPanel.vue';
import { taskBlock, taskDescriptors, taskKeys } from '../content/taskSettings';

// TASK1c: the community's task settings (api-for-ui.md section 7r): the same three settings as a group's, one Save of its own (PUT .../task-settings);
// empty returns a value to the default. A group that has no value of its own takes these.
const props = defineProps<{ communityId: string; settings: TaskSettings | undefined }>();
const emit = defineEmits<{ saved: [] }>();
const { t } = useI18n();
const current = ref<TaskSettings | undefined>(props.settings);
const messages = ref<Record<string, string>>({});
const general = ref('');
const saving = ref(false);
const saved = ref(false);
const fieldOfCode: Readonly<Record<string, string>> = {
  'Task.StrategyInvalid': taskKeys.strategy,
  'Task.TimeoutInvalid': taskKeys.timeout,
  'Task.MaxAttemptsInvalid': taskKeys.attempts,
};
const descriptors = () => taskDescriptors(t, current.value, true, messages.value, {
  inheritKey: 'shell.tasks.settings.asDefault', inheritHintKey: 'shell.tasks.settings.asDefaultHint', emptyHintKey: 'shell.tasks.settings.emptyCommunity',
});

async function save(changes: Record<string, string>) {
  saved.value = false;
  general.value = '';
  const checked = taskBlock(changes, current.value);
  messages.value = Object.fromEntries(Object.entries(checked.messages).map(([field, key]) => [field, t(key)]));
  if (!checked.block) return;
  saving.value = true;
  const result = await saveCommunityTaskSettings(props.communityId, checked.block);
  saving.value = false;
  if (result.ok) {
    current.value = result.data;
    saved.value = true;
    emit('saved');
    return;
  }

  const field = fieldOfCode[result.code ?? ''];
  if (field) messages.value = { [field]: t(errorMessageKey(result)) };
  else general.value = t(errorMessageKey(result));
}
</script>

<template>
  <section :aria-label="t('shell.tasks.settings.title')" data-testid="community-task-settings">
    <SettingsPanel :settings="descriptors()" :saving="saving" :saved="saved" @save="save" @cancel="messages = {}">
      <p v-if="general" class="err" role="alert" data-testid="community-task-error">{{ general }}</p>
    </SettingsPanel>
  </section>
</template>
