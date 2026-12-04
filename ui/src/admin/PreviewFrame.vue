<script setup lang="ts">
import { useI18n } from 'vue-i18n';

// Mockup 15 (5) and 16: a part whose API is not built yet, dashed and greyed under "Preview · not yet available". Admin pages only;
// the content is a ghost (no pointer events).
defineProps<{ testid?: string }>();
const { t } = useI18n();
</script>

<template>
  <div class="apreview" :data-testid="testid ?? 'preview-frame'">
    <span class="tag">{{ t('admin.preview.tag') }}</span>
    <div class="ghost" aria-hidden="true"><slot /></div>
  </div>
</template>
