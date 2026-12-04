<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { banReasonMax } from './membershipChanges';

// The reason of a ban under the other side's name: a required input while the ban is pending, the stored reason (read-only) after.
defineProps<{ pending: boolean; value: string; stored: string | null; invalid: boolean }>();
const emit = defineEmits<{ input: [text: string] }>();
const { t } = useI18n();
</script>

<template>
  <input
    v-if="pending" class="reason" :class="{ bad: invalid }" :value="value" :maxlength="banReasonMax" :placeholder="t('membership.reasonPlaceholder')"
    :aria-label="t('membership.reasonLabel')" :aria-invalid="invalid" data-testid="ban-reason" @input="emit('input', ($event.target as HTMLInputElement).value)"
  >
  <small v-else-if="stored" class="mghint" :title="stored" data-testid="ban-reason-text">{{ t('membership.reasonShown', { reason: stored }) }}</small>
</template>
