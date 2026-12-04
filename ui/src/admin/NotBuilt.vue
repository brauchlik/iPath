<script setup lang="ts">
import { useI18n } from 'vue-i18n';

defineProps<{ note?: string }>();
const { t } = useI18n();
</script>

<template>
  <p class="sub" data-testid="not-built">{{ t('admin.notBuilt') }}<span v-if="note"> ({{ note }})</span></p>
</template>
