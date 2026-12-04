<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { createPage, deletePage, savePage, type ContentPage } from '../api/news';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import StickySaveBar from '../components/StickySaveBar.vue';
import { contentErrorKey } from '../content/contentErrors';
import { formatShortDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import ContentTextEditor from './ContentTextEditor.vue';
import Icon from '../components/Icon.vue';

// Mockup 20, Pages tab: the named pages (imprint, privacy, about, ...), each with a name, a title and a Markdown text, opened at /p/<name>.
// The list, and the editor below it with its preview. The name is chosen once and never changes. The front page has its own tab.
const props = defineProps<{ pages: ContentPage[] }>();
const emit = defineEmits<{ changed: [] }>();
const { t, locale } = useI18n();

const rows = computed(() => props.pages.filter((p) => p.name !== 'front'));
const editing = ref<ContentPage | 'new' | null>(null);
const name = ref('');
const title = ref('');
const body = ref('');
const saving = ref(false);
const message = ref('');
const bad = ref(false);
const confirming = ref(false);
const isNew = computed(() => editing.value === 'new');
// The editor is opened on purpose, so the sticky bar shows for as long as it is open; "Unsaved changes" when a field differs from the page as stored.
const dirty = computed(() => {
  const page = editing.value;
  if (!page) return false;
  const stored = page === 'new' ? { name: '', title: '', body: '' } : page;
  return name.value !== stored.name || title.value !== stored.title || body.value !== stored.body;
});
const ready = computed(() => title.value.trim() !== '' && body.value.trim() !== '' && (!isNew.value || name.value.trim() !== ''));

function open(page: ContentPage | 'new') {
  editing.value = page;
  name.value = page === 'new' ? '' : page.name;
  title.value = page === 'new' ? '' : page.title;
  body.value = page === 'new' ? '' : page.body;
  message.value = '';
}

async function save() {
  saving.value = true;
  message.value = '';
  const current = editing.value;
  const result = current === 'new' ? await createPage(name.value, title.value, body.value) : current ? await savePage(current.name, current.version, title.value, body.value) : null;
  saving.value = false;
  if (!result) return;
  bad.value = !result.ok;
  if (!result.ok) {
    message.value = t(contentErrorKey(result));
    return;
  }

  message.value = t('content.saved');
  editing.value = result.data;
  name.value = result.data.name;
  emit('changed');
}

async function remove() {
  confirming.value = false;
  const current = editing.value;
  if (!current || current === 'new') return;
  const result = await deletePage(current.name);
  bad.value = !result.ok;
  if (!result.ok) {
    message.value = t(contentErrorKey(result));
    return;
  }

  editing.value = null;
  emit('changed');
}
</script>

<template>
  <section class="gcard" data-testid="content-pages">
    <div class="chead">
      <h2>{{ t('content.pages.title') }}</h2>
      <span class="cnt">{{ t('content.pages.count', { count: rows.length }) }}</span>
      <span class="grow" />
      <button type="button" class="abtn adm" data-testid="content-page-new" @click="open('new')"><Icon name="add" size="18" /> {{ t('content.pages.new') }}</button>
    </div>
    <p v-if="rows.length === 0" class="sub pad" data-testid="content-pages-empty">{{ t('content.pages.empty') }}</p>
    <div v-else class="tscroll">
      <table class="ctable">
        <thead>
          <tr><th>{{ t('content.pages.col.name') }}</th><th>{{ t('content.pages.col.title') }}</th><th>{{ t('content.pages.col.opens') }}</th><th>{{ t('content.pages.col.updated') }}</th></tr>
        </thead>
        <tbody>
          <tr v-for="page in rows" :key="page.id" :data-testid="`content-page-row-${page.name}`">
            <td><button type="button" class="linkbtn mono" @click="open(page)">{{ page.name }}</button></td>
            <td>{{ page.title }}</td>
            <td class="mono">/p/{{ page.name }}</td>
            <td class="nowrap-date">{{ formatShortDate(page.modifiedOn, locale as Locale) }}</td>
          </tr>
        </tbody>
      </table>
    </div>
    <form v-if="editing" class="ctled-form" data-testid="content-page-editor" @submit.prevent="ready && !saving && save()">
      <div class="pad">
        <label class="lb" for="content-page-name">{{ t('content.pages.name') }}</label>
        <input id="content-page-name" v-model="name" :disabled="!isNew" maxlength="40" data-testid="content-page-name">
        <p class="hint">{{ t('content.pages.nameHint') }}</p>
      </div>
      <ContentTextEditor
        v-model:title="title" v-model:body="body" :title-label="t('content.pages.titleLabel')" :text-label="t('content.pages.text')"
        testid="content-page" :max-body="50000"
      />
      <div v-if="!isNew" class="foot">
        <button type="button" class="sbtn dng" data-testid="content-page-delete" @click="confirming = true">{{ t('content.pages.delete') }}</button>
        <span class="grow" />
      </div>
      <StickySaveBar
        always :dirty="dirty" :saving="saving" :can-save="ready" :message="message" :failed="bad" save-testid="content-page-save" cancel-testid="content-page-cancel"
        message-testid="content-page-message" @save="save" @cancel="editing = null"
      />
    </form>
    <ConfirmDialog
      v-if="confirming" :title="t('content.pages.deleteTitle')" :message="t('content.pages.deleteMessage')"
      :confirm-label="t('content.pages.deleteConfirm')" @confirm="remove" @cancel="confirming = false"
    />
  </section>
</template>
