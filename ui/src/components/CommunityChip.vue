<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';

const props = defineProps<{ name: string }>();
const { t } = useI18n();

const initials = computed(() =>
  props.name
    .split(/\s+/)
    .filter((word) => word !== '')
    .slice(0, 2)
    .map((word) => word.charAt(0).toUpperCase())
    .join(''),
);
</script>

<template>
  <div class="comm" data-testid="community-chip">
    <span class="dot" aria-hidden="true">{{ initials }}</span>
    <div><b>{{ name }}</b><small>{{ t('account.register.joining') }}</small></div>
  </div>
</template>
