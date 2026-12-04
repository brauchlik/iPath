<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import Icon from './Icon.vue';

// REVIEW2: the one copy button for a secret or a code shown for copying (the API token, the recovery codes, the two-factor key): the copy icon, an
// word beside it ("Copy", or `label`, like "Copy all") and a short "Copied" (icon and word change for two seconds). The text goes to the clipboard and nowhere
// else. `name` is the longer accessible name ("Copy the token").
const props = defineProps<{ text: string; label?: string; name?: string }>();
const { t } = useI18n();
const copied = ref(false);
let timer: ReturnType<typeof setTimeout> | undefined;

async function copy() {
  try {
    await navigator.clipboard.writeText(props.text);
    copied.value = true;
    clearTimeout(timer);
    timer = setTimeout(() => { copied.value = false; }, 2000);
  } catch {
    copied.value = false;
  }
}

onBeforeUnmount(() => clearTimeout(timer));
</script>

<template>
  <button type="button" class="copybtn" :class="{ done: copied }" :title="name ?? label ?? t('common.copy')" :aria-label="copied ? t('common.copied') : (name ?? label ?? t('common.copy'))" @click="copy">
    <Icon :name="copied ? 'check' : 'content_copy'" size="18" />
    <span class="copylbl">{{ copied ? t('common.copied') : (label ?? t('common.copy')) }}</span>
  </button>
</template>

<style scoped>
.copybtn { display: inline-flex; align-items: center; justify-content: center; gap: 6px; min-width: 40px; min-height: 40px; padding: 0 8px; font: inherit; font-size: 13px; color: var(--text); background: var(--surface); border: 1px solid var(--line); border-radius: 6px; cursor: pointer; }
.copybtn:hover { background: var(--surface-2); }
.copybtn:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
.copybtn.done { color: var(--ok); }
.copylbl { white-space: nowrap; }
</style>
