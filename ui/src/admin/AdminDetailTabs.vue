<script setup lang="ts">
import { ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { confirmLeave } from './unsavedChanges';

// One shape for every admin detail page: a tab bar and one panel per tab (slot "tab-<key>"). A panel renders when first opened.
// A tab's slot gets `active`, so a heavy panel (the membership grid) can render only while its tab shows.
// active: the tab named by the address, when the page keeps it there; a change is announced with `change`.
// wide: the tabs whose panel is not held to the narrow form width (the membership grids).
// head: the item's header (AdminDetailHeader); with it, header and tabs form one card as in mockup 15 (4) and 16.
// A tab with `preview` is a part not built yet (italic, mockup 16 "Concepts (preview)").
const props = defineProps<{ tabs: { key: string; label: string; preview?: boolean }[]; testid: string; active?: string; wide?: string[] }>();
const emit = defineEmits<{ change: [key: string] }>();
const { t } = useI18n();
const known = (key: string | undefined) => props.tabs.find((tab) => tab.key === key)?.key ?? props.tabs[0]?.key ?? '';
const active = ref(known(props.active));
const opened = ref(new Set([active.value]));

// A page that keeps the tab in the address switches only once the address changed, so every switch (a click, Back, Forward) passes
// the router's guard, which asks about unsaved changes once; a page without it asks here.
watch(() => props.active, (key) => open(known(key), false));

function open(key: string, announce = true) {
  if (announce && props.active !== undefined) {
    if (key !== active.value) emit('change', key);
    return;
  }
  if (announce && key !== active.value && !confirmLeave((n) => t('membership.unsaved', n))) return;
  active.value = key;
  opened.value.add(key);
  if (announce) emit('change', key);
}
</script>

<template>
  <div :class="{ 'gcard dcard': $slots.head }" :data-testid="$slots.head ? `${testid}-head` : undefined">
    <slot name="head" />
    <div class="admintabs" :class="{ intab: !!$slots.head }" role="tablist" :data-testid="`${testid}-tabs`">
      <button
        v-for="tab in tabs" :id="`${testid}-tab-${tab.key}`" :key="tab.key" type="button" role="tab" :aria-selected="active === tab.key"
        :aria-controls="`${testid}-panel-${tab.key}`" :class="{ pre: tab.preview }" :data-testid="`tab-${tab.key}`" @click="open(tab.key)"
      >
        {{ tab.label }}
      </button>
    </div>
  </div>
  <template v-for="tab in tabs" :key="tab.key">
    <div
      v-if="opened.has(tab.key)" v-show="active === tab.key" :id="`${testid}-panel-${tab.key}`" class="adminpanel" :class="{ wide: wide?.includes(tab.key) }" role="tabpanel"
      :aria-labelledby="`${testid}-tab-${tab.key}`" :data-testid="`panel-${tab.key}`"
    >
      <slot :name="`tab-${tab.key}`" :active="active === tab.key" />
    </div>
  </template>
</template>
