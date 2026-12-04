<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, ref, useId, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ToolbarAction } from '../content/actions';
import Icon from './Icon.vue';

// The toolbar of the window block (mockup 09): square buttons, icon with a short teaser word on desktop and the icon
// alone on the phone, the full name as tooltip and accessible name. One line by default: the buttons keep their order
// and wrap, only the first line shows. When something does not fit, the toggle (arrow down, +n) sits at the right end of line 1 and
// opens the other lines below it (line 1 does not move); it becomes the arrow up and "Less". The order is the priority.
const props = defineProps<{ actions: readonly ToolbarAction[] }>();
const { t, locale } = useI18n();

const wrap = ref<HTMLElement | null>(null);
const bar = ref<HTMLElement | null>(null);
const barId = useId();
const toggle = ref<HTMLButtonElement | null>(null);
const expanded = ref(false);
const hidden = ref(0);

const startsGroup = (action: ToolbarAction, index: number) => {
  const before = props.actions[index - 1];
  return before !== undefined && before.group !== action.group;
};

function measure() {
  const row = bar.value;
  const more = toggle.value;
  if (!row || !more) return;
  const buttons = [...row.querySelectorAll<HTMLElement>(':scope > .tb:not(.more)')];
  const first = buttons[0];
  if (!first) return;

  row.style.maxHeight = 'none';
  buttons.forEach((button) => { button.style.visibility = ''; });
  more.style.display = '';
  // Everything fits in the full width: no toggle, no room kept for it. Only when a button wraps is the right end kept free for the toggle.
  row.style.paddingRight = '';
  let wrapped = buttons.filter((button) => button.offsetTop > first.offsetTop + 4);
  if (wrapped.length > 0) {
    row.style.paddingRight = `${more.offsetWidth + 18}px`;
    wrapped = buttons.filter((button) => button.offsetTop > first.offsetTop + 4);
  }
  // A separator that starts a wrapped line is dropped.
  row.querySelectorAll<HTMLElement>(':scope > .tbsep').forEach((sep) => {
    const before = sep.previousElementSibling as HTMLElement | null;
    const after = sep.nextElementSibling as HTMLElement | null;
    sep.style.visibility = before && after && after.offsetTop > before.offsetTop + 4 ? 'hidden' : '';
  });
  hidden.value = wrapped.length;
  if (wrapped.length === 0) expanded.value = false;
  more.style.display = wrapped.length === 0 ? 'none' : '';
  if (!expanded.value) {
    row.style.maxHeight = `${first.offsetTop + first.offsetHeight + parseFloat(getComputedStyle(row).paddingBottom) + 1}px`;
    wrapped.forEach((button) => { button.style.visibility = 'hidden'; });
  }
}

let observer: ResizeObserver | null = null;
onMounted(() => {
  measure();
  // The wrapper, not the row: measure() sets the row's max-height, which would trigger itself. Only a new width matters.
  if (wrap.value && typeof ResizeObserver !== 'undefined') {
    let width = wrap.value.clientWidth;
    observer = new ResizeObserver(() => {
      if (wrap.value && wrap.value.clientWidth !== width) {
        width = wrap.value.clientWidth;
        measure();
      }
    });
    observer.observe(wrap.value);
  }

  void document.fonts?.ready.then(measure);
});
onBeforeUnmount(() => observer?.disconnect());
watch(() => [props.actions.map((a) => `${a.id}:${Object.values(a.params).join()}`).join(), locale.value], async () => {
  await nextTick();
  measure();
});

async function flip() {
  expanded.value = !expanded.value;
  await nextTick();
  measure();
}
</script>

<template>
  <div ref="wrap">
    <div :id="barId" ref="bar" class="toolbar" role="toolbar" :aria-label="t('shell.actions.label')">
      <template v-for="(action, i) in actions" :key="action.id">
        <span v-if="startsGroup(action, i)" class="tbsep" aria-hidden="true" />
        <button
          type="button" class="tb" :class="{ primary: action.primary, module: action.group === 'module', adm: action.admin, on: action.pressed }"
          :data-action="action.id" :aria-label="t(action.labelKey, action.params)" :title="t(action.labelKey, action.params)"
          :aria-pressed="action.pressed ? 'true' : undefined" @click="action.run()"
        >
          <Icon class="ic" :name="action.icon" /><span class="lbl" aria-hidden="true">{{ t(action.teaserKey, action.params) }}</span>
        </button>
      </template>
      <button
        ref="toggle" type="button" class="tb more" data-testid="more-actions" :aria-expanded="expanded" :aria-controls="barId"
        :aria-label="t('shell.actions.showAll', { n: hidden })"
        :title="expanded ? t('shell.actions.showOne') : t('shell.actions.showAll', { n: hidden })" @click="flip"
      >
        <Icon class="ic" :name="expanded ? 'expand_less' : 'expand_more'" />
        <span class="lbl" aria-hidden="true"><template v-if="expanded">{{ t('shell.actions.less') }}</template><span v-else class="n">+{{ hidden }}</span></span>
      </button>
    </div>
  </div>
</template>
