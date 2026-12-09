<script setup lang="ts">
import { computed, useId } from 'vue';
import { useI18n } from 'vue-i18n';
import { setLocale } from '../i18n';
import { saveAccountLanguage } from '../session/accountLanguage';
import { isLocale, localeNames, supportedLocales } from '../i18n/locale';
import { offeredLocales, useSystemStatus } from '../session/useSystemStatus';

// labelled: the label shows (the account menu's row "Language: Deutsch"); else it is read by screen readers only.
defineProps<{ testid?: string; labelled?: boolean }>();
// Signed in, the choice is also saved to the account (UIMOB2); failed: that save did not work (the browser keeps the choice).
const emit = defineEmits<{ failed: [] }>();
const { t, locale } = useI18n();
const id = useId();
// S1: only the languages the system admin switched on (English always, and the one in use).
const status = useSystemStatus();
const offered = computed(() => offeredLocales(supportedLocales, status.value.activeLanguages, locale.value));

async function change(event: Event) {
  const select = event.target as HTMLSelectElement;
  if (isLocale(select.value)) {
    const wanted = select.value;
    await setLocale(wanted);
    // Shows English again when the chosen language could not be loaded.
    select.value = locale.value;
    if (select.value === wanted && !(await saveAccountLanguage(wanted))) emit('failed');
  }
}
</script>

<template>
  <span class="lang">
    <label :class="{ 'sr-only': !labelled }" :for="id">{{ t('common.language') }}</label>
    <select :id="id" class="langsel" :value="locale" :data-testid="testid ?? 'language'" @change="change">
      <option v-for="code in offered" :key="code" :value="code" :lang="code">{{ localeNames[code] }}</option>
    </select>
  </span>
</template>
