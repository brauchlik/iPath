<script setup lang="ts">
import type { RouteLocationRaw } from 'vue-router';
import Icon from './Icon.vue';

// Previous, up and next as one button group (the maintainer's findings 8 and "Case page layout v2"): the neighbours on this level, for everyone
// (keys and swipe are shortcuts). An end without a neighbour shows the button inactive, so the three keep their places.
// hint: a small word of what the three do on this level, left of the group.
withDefaults(defineProps<{
  label: string;
  previous: RouteLocationRaw | null;
  up: RouteLocationRaw;
  next: RouteLocationRaw | null;
  previousLabel: string;
  upLabel: string;
  nextLabel: string;
  // Where Up leads (the group, the case), for the tooltip and screen readers.
  upHint?: string;
  hint?: string;
  replace?: boolean;
  // false: only Up (the level has no neighbours to offer, e.g. the API answered 404).
  steps?: boolean;
}>(), { upHint: undefined, hint: undefined, replace: false, steps: true });
</script>

<template>
  <nav class="browse" :aria-label="label" data-testid="browse">
    <span v-if="hint" class="navhint" aria-hidden="true" data-testid="browse-hint">{{ hint }}</span>
    <span class="bgroup">
      <template v-if="!steps" />
      <RouterLink v-else-if="previous" class="bn step" :to="previous" :replace="replace" rel="prev" :title="previousLabel" data-testid="browse-previous">
        <Icon name="chevron_left" /><span class="bn-tx">{{ previousLabel }}</span>
      </RouterLink>
      <span v-else class="bn step off" aria-disabled="true" data-testid="browse-previous">
        <Icon name="chevron_left" /><span class="bn-tx">{{ previousLabel }}</span>
      </span>
      <RouterLink class="bn" :to="up" :title="upHint ? `${upLabel}: ${upHint}` : upLabel" data-testid="browse-up">
        <Icon name="arrow_upward" /><span class="bn-tx">{{ upLabel }}</span><span v-if="upHint" class="sr-only">: {{ upHint }}</span>
      </RouterLink>
      <template v-if="!steps" />
      <RouterLink v-else-if="next" class="bn step" :to="next" :replace="replace" rel="next" :title="nextLabel" data-testid="browse-next">
        <span class="bn-tx">{{ nextLabel }}</span><Icon name="chevron_right" />
      </RouterLink>
      <span v-else class="bn step off" aria-disabled="true" data-testid="browse-next">
        <span class="bn-tx">{{ nextLabel }}</span><Icon name="chevron_right" />
      </span>
    </span>
  </nav>
</template>
