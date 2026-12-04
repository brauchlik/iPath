<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { savePage, type ContentPage } from '../api/news';
import { contentErrorKey } from '../content/contentErrors';
import { formatDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import StickySaveBar from '../components/StickySaveBar.vue';
import ContentTextEditor from './ContentTextEditor.vue';

// Mockup 20, Front page tab: the headline and the text of the landing page, one general text (the page named "front"). Until it is
// saved the shipped texts show. One save, with the version of the read.
const props = defineProps<{ page: ContentPage | null }>();
const emit = defineEmits<{ saved: [page: ContentPage] }>();
const { t, locale } = useI18n();

const title = ref(props.page?.title ?? '');
const body = ref(props.page?.body ?? '');
const saving = ref(false);
const message = ref('');
const bad = ref(false);
const dirty = computed(() => title.value !== (props.page?.title ?? '') || body.value !== (props.page?.body ?? ''));
const ready = computed(() => title.value.trim() !== '' && body.value.trim() !== '');

watch(() => props.page, (page) => {
  title.value = page?.title ?? '';
  body.value = page?.body ?? '';
});

async function save() {
  saving.value = true;
  message.value = '';
  const result = await savePage('front', props.page?.version ?? '0', title.value, body.value);
  saving.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    message.value = t(contentErrorKey(result));
    return;
  }

  message.value = t('content.saved');
  emit('saved', result.data);
}

function cancel() {
  title.value = props.page?.title ?? '';
  body.value = props.page?.body ?? '';
  message.value = '';
}
</script>

<template>
  <form class="gcard" data-testid="content-front" @submit.prevent>
    <p v-if="!page" class="note info" data-testid="content-front-default">{{ t('content.front.default') }}</p>
    <ContentTextEditor
      v-model:title="title" v-model:body="body" :title-label="t('content.front.headline')" :text-label="t('content.front.text')"
      testid="content-front" :max-body="50000"
    />
    <p v-if="page" class="hint pad">{{ t('content.lastChanged', { date: formatDate(page.modifiedOn, locale as Locale) }) }}</p>
    <StickySaveBar
      :dirty="dirty" :saving="saving" :can-save="ready" :message="message" :failed="bad" save-testid="content-front-save" cancel-testid="content-front-cancel"
      message-testid="content-front-message" @save="save" @cancel="cancel"
    />
  </form>
</template>

<style scoped>
.hint { color: var(--text-3); font-size: 12.5px; }
</style>
