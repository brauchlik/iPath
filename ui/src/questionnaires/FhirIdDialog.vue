<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';

// Mockup 16: the warning when a new version's file has another FHIR id. "Import anyway" stores it under this questionnaire's id.
defineProps<{ fileId: string; fhirId: string; nextVersion: number; busy?: boolean }>();
const emit = defineEmits<{ cancel: []; importAnyway: [] }>();
const { t } = useI18n();
const cancelButton = ref<HTMLButtonElement | null>(null);
onMounted(() => cancelButton.value?.focus());
</script>

<template>
  <div class="scrim" @keydown.esc="emit('cancel')">
    <div class="dlg" role="alertdialog" aria-modal="true" aria-labelledby="fhirid-title" aria-describedby="fhirid-body" data-testid="fhirid-dialog">
      <header id="fhirid-title"><span class="warn" aria-hidden="true">⚠</span> {{ t('questionnaire.mismatch.title') }}</header>
      <div id="fhirid-body" class="b">
        {{ t('questionnaire.mismatch.body1') }} <code>{{ fileId }}</code>{{ t('questionnaire.mismatch.body2') }} <code>{{ fhirId }}</code>.<br>
        {{ t('questionnaire.mismatch.body3', { version: nextVersion }) }} <code>{{ fhirId }}</code>.
      </div>
      <div class="foot">
        <button ref="cancelButton" type="button" class="abtn" data-testid="fhirid-cancel" @click="emit('cancel')">{{ t('common.cancel') }}</button>
        <button type="button" class="abtn adm" :disabled="busy" data-testid="fhirid-import" @click="emit('importAnyway')">{{ t('questionnaire.mismatch.importAnyway') }}</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.scrim { position: fixed; inset: 0; background: rgba(0,0,0,.35); display: flex; align-items: flex-start; justify-content: center; padding-top: 140px; z-index: 50; }
.dlg { width: 520px; max-width: calc(100vw - 32px); background: var(--surface); border-radius: 10px; box-shadow: 0 12px 40px rgba(0,0,0,.25); }
.dlg header { padding: 12px 16px; border-bottom: 1px solid var(--line); font-weight: 600; display: flex; gap: 8px; align-items: center; }
.dlg .b { padding: 14px 16px; line-height: 1.55; color: var(--text-2); }
.dlg .b code { background: var(--surface-2); padding: 1px 5px; border-radius: 4px; color: var(--text); }
.dlg .warn { color: var(--admin); font-size: 18px; }
.dlg .foot { border-radius: 0 0 10px 10px; }
</style>
