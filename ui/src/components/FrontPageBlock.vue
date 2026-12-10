<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { useFrontPage } from '../content/useFrontPage';
import Icon from './Icon.vue';
import MarkdownView from './MarkdownView.vue';

// `editable`: a small pencil in the header line, right aligned, to the editor of the front page (system admins only; the caller decides).
defineProps<{ editable?: boolean }>();
const { t } = useI18n();

const { front } = useFrontPage();
</script>

<template>
  <section v-if="front" class="front-block" aria-labelledby="front-block-title" data-testid="front-block">
    <h2 id="front-block-title" class="sechead">
      <span data-testid="front-block-title">{{ front.title }}</span>
      <span class="grow" />
      <RouterLink v-if="editable" class="mini icon-only" to="/admin/content/front" data-testid="edit-front" :aria-label="t('news.editFront')" :title="t('news.editFront')"><Icon name="edit" size="16" /></RouterLink>
    </h2>
    <MarkdownView class="intro" :source="front.body" :heading-offset="2" data-testid="front-block-text" />
  </section>
</template>
