<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { listCommunities, type AdminCommunity } from '../api/admin';
import { createNews, deleteNews, saveNews, type NewsAudience, type NewsItem } from '../api/news';
import { contentErrorKey } from '../content/contentErrors';
import ConfirmDialog from './ConfirmDialog.vue';
import MarkdownView from './MarkdownView.vue';
import ModalDialog from './ModalDialog.vue';
import NoticeBox from './NoticeBox.vue';

// The news editor (mockup 20): one dialog, used from the Content list and in place on the home page. Title, Markdown text with a live
// preview, who sees it (everyone, or signed-in users only; one community: its members only, which is signed-in by itself), pinned,
// delete. The server decides every rule; a stale version (someone else saved first) is told as such and nothing is overwritten.
const props = defineProps<{ item: NewsItem | null }>();
const emit = defineEmits<{ saved: [item: NewsItem]; deleted: [id: string]; close: [] }>();
const { t } = useI18n();

const title = ref(props.item?.title ?? '');
const body = ref(props.item?.body ?? '');
const audience = ref<NewsAudience>(props.item?.audience ?? 'Public');
const communityId = ref(props.item?.communityId ?? '');
const pinned = ref(props.item?.pinned ?? false);
const communities = ref<AdminCommunity[]>([]);
const saving = ref(false);
const failureKey = ref('');
const confirming = ref(false);
const notice = ref<InstanceType<typeof NoticeBox> | null>(null);
const closing = ref<(() => void) | null>(null);

const heading = computed(() => (props.item ? t('content.news.editor.edit') : t('content.news.editor.new')));
const ready = computed(() => title.value.trim() !== '' && body.value.trim() !== '');

watch(communityId, (id) => {
  if (id) audience.value = 'SignedIn';
});

async function save() {
  saving.value = true;
  failureKey.value = '';
  const input = {
    title: title.value,
    body: body.value,
    audience: communityId.value ? ('SignedIn' as const) : audience.value,
    communityId: communityId.value || null,
    pinned: pinned.value,
  };
  const result = props.item ? await saveNews(props.item.id, props.item.version, input) : await createNews(input);
  saving.value = false;
  if (!result.ok) {
    failureKey.value = contentErrorKey(result);
    notice.value?.focus();
    return;
  }

  emit('saved', result.data);
  closing.value?.();
}

async function remove() {
  if (!props.item) return;
  confirming.value = false;
  const result = await deleteNews(props.item.id);
  if (!result.ok) {
    failureKey.value = contentErrorKey(result);
    return;
  }

  emit('deleted', props.item.id);
  closing.value?.();
}

onMounted(async () => {
  const result = await listCommunities();
  if (result.ok) communities.value = [...result.data].sort((a, b) => a.name.localeCompare(b.name));
});
</script>

<template>
  <ModalDialog :title="heading" wide @close="emit('close')">
    <NoticeBox ref="notice" :visible="failureKey !== ''">
      <span>{{ failureKey ? t(failureKey) : '' }}</span>
    </NoticeBox>
    <form class="newsed" data-testid="news-editor" @submit.prevent="save">
      <div class="ed">
        <div>
          <label class="lb" for="news-title">{{ t('content.news.editor.titleLabel') }}</label>
          <input id="news-title" v-model="title" maxlength="200" required data-testid="news-title">
          <label class="lb" for="news-text">{{ t('content.news.editor.textLabel') }}</label>
          <textarea id="news-text" v-model="body" maxlength="20000" required data-testid="news-text" />
          <p class="hint">{{ t('content.markdownHint') }}</p>
          <fieldset class="radio">
            <legend class="lb">{{ t('content.news.editor.visibleTo') }}</legend>
            <label><input v-model="audience" type="radio" value="Public" :disabled="communityId !== ''" data-testid="news-audience-public"> {{ t('content.news.editor.everyone') }}</label>
            <label><input v-model="audience" type="radio" value="SignedIn" data-testid="news-audience-signedin"> {{ t('content.news.editor.signedIn') }}</label>
          </fieldset>
          <label class="lb" for="news-community">{{ t('content.news.editor.community') }}</label>
          <select id="news-community" v-model="communityId" data-testid="news-community">
            <option value="">{{ t('content.news.editor.allCommunities') }}</option>
            <option v-for="c in communities" :key="c.id" :value="c.id">{{ c.name }}</option>
          </select>
          <p class="hint">{{ t('content.news.editor.communityHint') }}</p>
          <label class="check"><input v-model="pinned" type="checkbox" data-testid="news-pinned"> {{ t('content.news.editor.pinned') }}</label>
        </div>
        <div class="pv">
          <p class="pvtag">{{ t('content.preview') }}</p>
          <h3 data-testid="news-preview-title">{{ title }}</h3>
          <MarkdownView :source="body" :heading-offset="2" data-testid="news-preview" />
        </div>
      </div>
      <button type="submit" class="sr-only" tabindex="-1" :disabled="!ready || saving">{{ t('common.save') }}</button>
    </form>
    <template #footer="{ close }">
      <button v-if="item" type="button" class="sbtn dng" data-testid="news-delete" @click="confirming = true">{{ t('content.news.editor.delete') }}</button>
      <span class="grow" />
      <button type="button" class="sbtn" data-testid="news-cancel" @click="close()">{{ t('common.cancel') }}</button>
      <button type="button" class="sbtn pri" :disabled="!ready || saving" data-testid="news-save" @click="closing = close; save()">
        {{ saving ? t('content.saving') : t('common.save') }}
      </button>
    </template>
    <ConfirmDialog
      v-if="confirming" :title="t('content.news.editor.deleteTitle')" :message="t('content.news.editor.deleteMessage')"
      :confirm-label="t('content.news.editor.deleteConfirm')" @confirm="remove" @cancel="confirming = false"
    />
  </ModalDialog>
</template>
