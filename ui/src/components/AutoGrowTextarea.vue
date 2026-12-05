<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { growTo } from '../content/autoGrow';

// R30: a textarea that starts one line high and grows with its text (typed or stored) up to maxLines, then scrolls. Attributes (id, aria-*, class) go to the textarea.
defineOptions({ inheritAttrs: false });
const props = withDefaults(defineProps<{ maxLines?: number }>(), { maxLines: 12 });
const text = defineModel<string>({ required: true });
const box = ref<HTMLTextAreaElement | null>(null);
let width = 0;
let observer: ResizeObserver | undefined;

function fit() {
  const el = box.value;
  if (!el) return;
  el.style.setProperty('height', 'auto', 'important');
  if (el.scrollHeight === 0) return; // not laid out (hidden)
  const style = getComputedStyle(el);
  const px = (value: string) => parseFloat(value) || 0;
  const lineHeight = px(style.lineHeight) || px(style.fontSize) * 1.4;
  const { height, scrolls } = growTo({
    scrollHeight: el.scrollHeight,
    paddingY: px(style.paddingTop) + px(style.paddingBottom),
    borderY: px(style.borderTopWidth) + px(style.borderBottomWidth),
    borderBox: style.boxSizing === 'border-box',
    lineHeight,
    maxLines: props.maxLines,
  });
  el.style.setProperty('height', `${height}px`, 'important');
  el.style.overflowY = scrolls ? 'auto' : 'hidden';
}

onMounted(() => {
  void nextTick(fit);
  if (typeof ResizeObserver === 'undefined' || !box.value) return;
  // a change of width re-wraps the text
  observer = new ResizeObserver(() => {
    const now = box.value?.clientWidth ?? 0;
    if (now !== width) { width = now; fit(); }
  });
  observer.observe(box.value);
});
onBeforeUnmount(() => observer?.disconnect());
watch(text, () => void nextTick(fit));
</script>

<template>
  <textarea ref="box" v-bind="$attrs" v-model="text" class="autogrow" rows="1" @input="fit" />
</template>
