<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { readingMinutes } from '../account/readingMinutes';
import type { TermsText } from '../api/types';
import MarkdownView from './MarkdownView.vue';

// The terms a registration shows and the one acceptance box (the front-page registration and, since GOOG3, the Google/OIDC completion page).
// The page checks the box before it posts; `error` is the already translated message for an unchecked box.
const props = defineProps<{
  general: TermsText | null;
  community: TermsText | null;
  communityName: string | null;
  id: string;
  error?: string;
}>();
const accepted = defineModel<boolean>({ required: true });
const { t } = useI18n();

const acceptKey = computed(() =>
  props.general && props.community
    ? 'account.register.acceptBoth'
    : props.general
      ? 'account.register.acceptGeneral'
      : 'account.register.acceptCommunity',
);
</script>

<template>
  <template v-if="general || community">
    <h2 class="secttl">{{ t('account.register.termsTitle') }}</h2>
    <details v-if="general" class="terms" data-testid="general-terms" open>
      <summary>
        {{ t('account.register.generalTitle') }}
        <small>{{ t('account.register.termsMeta', { version: general.version, minutes: readingMinutes(general.text) }) }}</small>
      </summary>
      <MarkdownView class="tbody" tabindex="0" :source="general.text" :heading-offset="2" />
    </details>
    <details v-if="community" class="terms" data-testid="community-terms">
      <summary>
        {{ t('account.register.communityTitle', { name: communityName ?? '' }) }}
        <small>{{ t('account.register.termsMeta', { version: community.version, minutes: readingMinutes(community.text) }) }}</small>
      </summary>
      <MarkdownView class="tbody" tabindex="0" :source="community.text" :heading-offset="2" />
    </details>
    <label class="row start terms-accept">
      <input
        :id="id" v-model="accepted" type="checkbox" :aria-invalid="error ? 'true' : undefined"
        :aria-describedby="error ? `${id}-error` : undefined"
      >
      <span>{{ t(acceptKey) }}</span>
    </label>
    <p v-if="error" :id="`${id}-error`" class="err terms-err">{{ error }}</p>
  </template>
</template>
