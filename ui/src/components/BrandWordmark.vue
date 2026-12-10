<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import logo from '../assets/brand/ipath-logo.png';

// The iPath logo (the original wordmark, a PNG with a transparent background). The page styles size it by height (.wordmark, main.css).
const { t } = useI18n();
</script>

<template>
  <img class="wordmark" :src="logo" width="156" height="100" :alt="t('common.brand')" />
</template>
