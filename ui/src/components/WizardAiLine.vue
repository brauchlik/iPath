<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import type { Found, LineState } from '../content/caseAssist';

// AI1b: the one line of the case wizard that says what the AI is doing (the case assist design note (project archive) section 1), under the step header on every page. A single row
// that ends in an ellipsis on a phone (the whole text is the title); the small line below it says whether a local or a cloud AI read the case. No dialog, no
// toast, nothing blocks: "Try again" is the only control. The wrapper is always there so a screen reader announces the changes (aria-live).
const props = defineProps<{ line: LineState; source: 'local' | 'cloud' | null }>();
const emit = defineEmits<{ again: [] }>();
const { t } = useI18n();

function parts(found: Found): string {
  return [
    found.site ? t('shell.wizard.ai.partSite') : '',
    found.form ? t('shell.wizard.ai.partForm') : '',
    found.answers > 0 ? t('shell.wizard.ai.partAnswers', found.answers) : '',
  ].filter((part) => part !== '').join(', ');
}

const text = computed(() => {
  const line = props.line;
  switch (line.kind) {
    case 'running': return t('shell.wizard.ai.running');
    case 'found': return t('shell.wizard.ai.found', { parts: parts(line.found) });
    case 'nothing': return t('shell.wizard.ai.nothing');
    case 'leak': return t('shell.wizard.ai.leak');
    case 'failed': return t('shell.wizard.ai.failed');
    default: return '';
  }
});
const provenance = computed(() => (props.source && (props.line.kind === 'found' || props.line.kind === 'nothing') ? t(props.source === 'local' ? 'shell.wizard.ai.local' : 'shell.wizard.ai.cloud') : ''));
</script>

<template>
  <div class="ailine" :class="{ 'sr-only': line.kind === 'hidden' }" aria-live="polite" data-testid="ai-line" :data-state="line.kind">
    <p v-if="text" class="ai-row">
      <span v-if="line.kind === 'running'" class="ai-spin" aria-hidden="true" />
      <span class="ai-text" :title="text" data-testid="ai-text">{{ text }}</span>
      <button v-if="line.kind === 'failed' && line.canRetry" type="button" class="ai-again" data-testid="ai-again" @click="emit('again')">{{ t('shell.wizard.ai.tryAgain') }}</button>
    </p>
    <p v-if="provenance" class="ai-prov" :title="provenance" data-testid="ai-source" :data-source="source">{{ provenance }}</p>
  </div>
</template>

<style scoped>
.ai-row { display: flex; align-items: center; gap: 8px; margin: 0; font-size: 13px; color: var(--text-2); }
.ai-text { flex: 1 1 auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.ai-again { flex: none; border: 0; background: none; padding: 0; color: var(--accent); font: inherit; cursor: pointer; text-decoration: underline; }
.ai-prov { margin: 2px 0 0; font-size: 12px; color: var(--text-3); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.ai-spin { flex: none; width: 12px; height: 12px; border: 2px solid var(--line); border-top-color: var(--accent); border-radius: 50%; }
@media (prefers-reduced-motion: no-preference) { .ai-spin { animation: ai-spin 0.9s linear infinite; } }
@keyframes ai-spin { to { transform: rotate(360deg); } }
@media (max-width: 767px) { .ailine { padding: 8px 16px 0; } }
</style>
