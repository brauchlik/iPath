<script setup lang="ts">
import { nextTick, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { acceptTerms, getCurrentTerms } from '../api/account';
import type { TermsText } from '../api/types';
import { errorMessageKey } from '../account/errorMessages';
import { useSession } from '../session/useSession';
import MarkdownView from './MarkdownView.vue';
import NoticeBox from './NoticeBox.vue';
import PublicLayout from './PublicLayout.vue';

// The terms gate (api-for-ui.md §6.4), shown by App.vue instead of the page while the account must accept the general
// terms. The route stays as it was, so accepting continues to where the user was going. Signing out stays possible.
const { t } = useI18n();
const session = useSession();

const terms = ref<TermsText | null>(null);
const state = ref<'loading' | 'ready' | 'none' | 'failed'>('loading');
const busy = ref(false);
const failureKey = ref('');
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);
const heading = ref<HTMLElement | null>(null);

async function load() {
  state.value = 'loading';
  const result = await getCurrentTerms();
  if (!result.ok) {
    state.value = 'failed';
    failureKey.value = errorMessageKey(result);
    return;
  }

  terms.value = result.data.generalTerms;
  state.value = terms.value ? 'ready' : 'none';
}

async function accept() {
  if (!terms.value) return;
  busy.value = true;
  failureKey.value = '';
  const result = await acceptTerms(terms.value.version);
  if (result.ok) {
    await session.refresh();
    busy.value = false;
    return;
  }

  busy.value = false;
  failureKey.value = errorMessageKey(result);
  if (result.code === 'Terms.Outdated') {
    await load();
  }

  await nextTick();
  notice.value?.focus();
}

async function signOut() {
  busy.value = true;
  if (!(await session.signOut())) {
    failureKey.value = 'common.error.generic';
  }

  busy.value = false;
}

onMounted(async () => {
  await load();
  await nextTick();
  heading.value?.focus();
});
</script>

<template>
  <PublicLayout card="wide" hide-register>
    <section class="stack terms-gate" data-testid="terms-gate" aria-labelledby="tg-title">
      <h1 id="tg-title" ref="heading" tabindex="-1">{{ t('account.termsGate.title') }}</h1>
      <p class="sub">{{ t('account.termsGate.subtitle') }}</p>
      <NoticeBox ref="notice" :visible="failureKey !== ''">
        <span>{{ failureKey ? t(failureKey) : '' }}</span>
      </NoticeBox>
      <p v-if="state === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <div v-else-if="state === 'none'" class="note warn">{{ t('account.termsGate.none') }}</div>
      <template v-else-if="state === 'ready' && terms">
        <h2 class="secttl">{{ t('account.termsGate.version', { version: terms.version }) }}</h2>
        <MarkdownView class="tbody" tabindex="0" data-testid="terms-text" :source="terms.text" :heading-offset="1" />
      </template>
      <div class="grow" />
      <div class="actions">
        <button v-if="state === 'ready'" class="btn" type="button" :disabled="busy" @click="accept">
          {{ busy ? t('account.termsGate.accepting') : t('account.termsGate.accept') }}
        </button>
        <button v-if="state === 'failed'" class="btn ghost" type="button" :disabled="busy" @click="load">
          {{ t('account.termsGate.retry') }}
        </button>
        <button class="btn ghost" type="button" :disabled="busy" @click="signOut">{{ t('account.termsGate.signOut') }}</button>
      </div>
    </section>
  </PublicLayout>
</template>
