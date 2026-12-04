<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import type { OutboxItem } from '../offline/types';
import { pendingReason, reasonKeys } from './pendingReason';

// The comments written on this phone that the server has not confirmed: waiting for a connection, or refused (with the reason). A refused one stays
// until the person discards it; there is no edit. A slide comment that saves its view (VIEW1-APP) shows the small picture the phone captured when it
// was written (a decoration), and the words "With the saved view"; there is no slide thumbnail to frame it on yet.
// The chip says "With the saved view" whenever the comment has one (a screen reader hears it with or without the picture, which is decoration).
// A refused comment names a short class of reason, not the server's code (pendingReason.ts). The picture is a data string made by this app; it has no link (the comment is not part of the case until the server has it).
// showCode: a debug build also shows the server's raw code after the reason; a production build never does.
withDefaults(defineProps<{ items: OutboxItem[]; showCode?: boolean }>(), { showCode: __DEBUG_TOOLS__ });
defineEmits<{ discard: [id: string] }>();
const { t } = useI18n();
</script>

<template>
  <section v-if="items.length > 0" class="m-pending" data-testid="pending-comments" aria-labelledby="pending-heading">
    <h2 id="pending-heading" class="m-h2">{{ t('mobile.pending.title') }}</h2>
    <ul class="m-pending-list">
      <li v-for="item in items" :key="item.id" :data-status="item.status" data-testid="pending-comment">
        <img v-if="item.viewRegion?.thumbnail" class="m-pending-crop" :src="`data:image/jpeg;base64,${item.viewRegion.thumbnail}`" alt="" data-testid="pending-crop">
        <p class="m-pending-text">{{ item.text }}</p>
        <p v-if="item.viewRegion || item.hasView" class="m-pending-view" data-testid="pending-view">{{ t('mobile.pending.view') }}</p>
        <p class="sub" :class="{ bad: item.status === 'failed' }">
          {{ item.status === 'failed' ? t('mobile.pending.failed', { reason: t(reasonKeys[pendingReason(item.error)]) }) : t('mobile.pending.waiting') }}
          <template v-if="item.status === 'failed' && showCode && item.error"> · {{ item.error }}</template>
        </p>
        <button v-if="item.status === 'failed'" type="button" class="linkbtn" data-testid="pending-discard" @click="$emit('discard', item.id)">{{ t('mobile.pending.discard') }}</button>
      </li>
    </ul>
  </section>
</template>
