<script setup lang="ts">
import { useI18n } from 'vue-i18n';

const { t } = useI18n();
</script>

<template>
  <svg class="wordmark" viewBox="0 0 120 44" role="img" :aria-label="t('common.brand')">
    <ellipse
      cx="60" cy="24" rx="56" ry="15" transform="rotate(-8 60 24)" fill="none"
      stroke="#EA4A51" stroke-width="1.6" stroke-dasharray="250 60" stroke-dashoffset="40"
    />
    <text
      x="60" y="33" text-anchor="middle" font-family="Georgia, 'Times New Roman', serif" font-style="italic"
      font-weight="700" font-size="32" fill="currentColor" aria-hidden="true"
    >iPath</text>
  </svg>
</template>
