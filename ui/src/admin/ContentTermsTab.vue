<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { TermsVersion } from '../api/admin';
import { getGeneralTermsVersions, publishGeneralTerms } from '../api/news';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import MarkdownView from '../components/MarkdownView.vue';
import ModalDialog from '../components/ModalDialog.vue';
import { contentErrorKey } from '../content/contentErrors';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import ContentTextEditor from './ContentTextEditor.vue';

// Mockup 20, Terms of use tab: the general terms with their versions (published, by, accepted by), a new version and its preview, and
// "Publish version n..." with a confirmation. Nothing about consent changes: the existing endpoints, and publishing asks every account
// again at its next sign-in. A version is never edited or deleted.
const { t, locale } = useI18n();
const versions = ref<TermsVersion[]>([]);
const status = ref<'loading' | 'ready' | 'error'>('loading');
const draft = ref('');
const viewing = ref<TermsVersion | null>(null);
const confirming = ref(false);
const publishing = ref(false);
const message = ref('');
const bad = ref(false);

const current = computed(() => versions.value[0] ?? null);
const nextVersion = computed(() => (current.value?.version ?? 0) + 1);
const number = new Intl.NumberFormat();

async function load() {
  const result = await getGeneralTermsVersions();
  status.value = result.ok ? 'ready' : 'error';
  if (result.ok) versions.value = [...result.data].sort((a, b) => b.version - a.version);
}

async function publish() {
  confirming.value = false;
  publishing.value = true;
  message.value = '';
  const result = await publishGeneralTerms(draft.value);
  publishing.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    message.value = t(contentErrorKey(result));
    return;
  }

  draft.value = '';
  message.value = t('content.terms.published', { version: result.data.version });
  await load();
}

onMounted(load);
</script>

<template>
  <section class="gcard" data-testid="content-terms">
    <div class="chead">
      <h2>{{ t('content.terms.title') }}</h2>
    </div>
    <p class="sub pad">{{ t('content.terms.intro') }}</p>
    <p v-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="status === 'ready' && versions.length === 0" class="sub pad" data-testid="content-terms-none">{{ t('content.terms.none') }}</p>
    <div v-else-if="status === 'ready'" class="tscroll">
      <table class="ctable">
        <thead>
          <tr>
            <th>{{ t('content.terms.col.version') }}</th><th>{{ t('content.terms.col.published') }}</th><th>{{ t('content.terms.col.by') }}</th>
            <th>{{ t('content.terms.col.accepted') }}</th><th />
          </tr>
        </thead>
        <tbody>
          <tr v-for="v in versions" :key="v.version" :data-testid="`content-terms-v${v.version}`">
            <td>{{ v.version }} <span v-if="v === current" class="bd ok">{{ t('content.terms.current') }}</span></td>
            <td class="nowrap-date">{{ formatShortDate(v.publishedOn, locale as Locale) }}</td>
            <td>{{ v.publishedBy }}</td>
            <td>{{ t('content.terms.users', { count: number.format(v.acceptedBy ?? 0) }) }}</td>
            <td><button type="button" class="linkbtn" :data-testid="`content-terms-view-${v.version}`" @click="viewing = v">{{ t('content.terms.view') }}</button></td>
          </tr>
        </tbody>
      </table>
    </div>
    <form class="ctled-form" @submit.prevent="confirming = true">
      <h3 class="pad">{{ t('content.terms.newVersion') }}</h3>
      <ContentTextEditor v-model:body="draft" :title="null" :text-label="t('content.terms.text')" testid="content-terms" :max-body="100000" :heading-offset="1" />
      <p class="hint pad">{{ t('content.terms.draftHint') }}</p>
      <div class="foot">
        <span v-if="message" class="left" :class="{ bad }" role="status" data-testid="content-terms-message">{{ message }}</span>
        <button type="button" class="sbtn" :disabled="draft === ''" @click="draft = ''">{{ t('content.terms.discard') }}</button>
        <button type="submit" class="sbtn pri adm" :disabled="draft.trim() === '' || publishing" data-testid="content-terms-publish">
          {{ t('content.terms.publish', { version: nextVersion }) }}
        </button>
      </div>
    </form>
    <ConfirmDialog
      v-if="confirming" :title="t('content.terms.confirmTitle', { version: nextVersion })" :message="t('content.terms.confirmMessage')"
      :confirm-label="t('content.terms.confirm', { version: nextVersion })" @confirm="publish" @cancel="confirming = false"
    />
    <ModalDialog v-if="viewing" :title="t('content.terms.versionTitle', { version: viewing.version })" wide @close="viewing = null">
      <MarkdownView :source="viewing.text" :heading-offset="1" data-testid="content-terms-view-text" />
    </ModalDialog>
  </section>
</template>
