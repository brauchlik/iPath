<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { RouteLocationRaw } from 'vue-router';
import type { ToolbarAction } from '../content/actions';
import ActionToolbar from './ActionToolbar.vue';
import BrowseNav from './BrowseNav.vue';

// The window-style block on top of the case page and the group page (mockup 09): a framed box without gaps. A slim
// title line (the page's h1 left, previous, up and next right with a hint of what they do on this level), the toolbar of square
// buttons, and the compact metadata below (the default slot).
withDefaults(defineProps<{
  title: string;
  // On a phone: the group's name in a small line above the title (one line, cut off with an ellipsis); hidden on a wider screen, where the data block shows it.
  kicker?: string;
  browseLabel: string;
  previous: RouteLocationRaw | null;
  up: RouteLocationRaw;
  next: RouteLocationRaw | null;
  upHint?: string;
  hint?: string;
  steps?: boolean;
  replace?: boolean;
  actions: readonly ToolbarAction[];
}>(), { kicker: undefined, upHint: undefined, hint: undefined, steps: true, replace: false });
const { t } = useI18n();
const heading = ref<HTMLElement | null>(null);
defineExpose({ focusHeading: () => heading.value?.focus() });
</script>

<template>
  <header class="winblock">
    <div class="wb-title">
      <div class="wb-h">
        <span v-if="kicker" class="wb-kicker" data-testid="block-kicker">{{ kicker }}</span>
        <h1 ref="heading" tabindex="-1">{{ title }}</h1>
      </div>
      <BrowseNav
        :label="browseLabel" :previous="previous" :up="up" :next="next" :up-hint="upHint" :hint="hint" :steps="steps" :replace="replace"
        :previous-label="t('shell.browse.previous')" :up-label="t('shell.browse.up')" :next-label="t('shell.browse.next')"
      />
    </div>
    <ActionToolbar v-if="actions.length > 0" :actions="actions" data-testid="block-actions" />
    <div class="wb-meta"><slot /></div>
  </header>
</template>
