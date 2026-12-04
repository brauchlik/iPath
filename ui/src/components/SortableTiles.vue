<script setup lang="ts" generic="T extends { key: string }">
import Sortable from 'sortablejs';
import { computed, nextTick, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { moveItem } from '../content/imageOrder';

// The one sortable gallery (mockup 22), used by the case gallery's edit mode and the wizard: tiles in a wrapping grid, drag
// to reorder (the tile lifts, the others slide aside, a dashed slot shows the target), Esc or a drop outside puts it back;
// keyboard: Space picks up, ← → move, Space drops, Esc cancels. It only reports a finished move; the parent saves it.
// Tiles that are not `movable` (a running upload) can neither be dragged nor passed.
const props = defineProps<{
  items: readonly T[];
  movable: (item: T) => boolean;
  label: (item: T, index: number) => string;
  disabled?: boolean;
  testId?: string;
  listLabel?: string;
}>();
const emit = defineEmits<{ move: [from: number, to: number] }>();
const { t } = useI18n();

const list = ref<HTMLElement | null>(null);
const live = ref('');
const picked = shallowRef<{ key: string; from: number; order: T[] } | null>(null);
// The list changed under a pick (an upload finished, a delete went out): the pick is void, the screen shows the real list again.
watch(() => props.items, () => {
  if (picked.value) {
    picked.value = null;
    live.value = t('shell.sort.cancelled');
  }
});

function onFocusOut(event: FocusEvent, item: T) {
  const to = event.relatedTarget;
  if (picked.value?.key === item.key && to instanceof HTMLElement && to !== event.currentTarget) {
    picked.value = null;
    live.value = t('shell.sort.cancelled');
  }
}

const shown = computed(() => picked.value?.order ?? props.items);

function nameOf(item: T, index: number) {
  return props.label(item, index);
}

async function focusTile(key: string) {
  await nextTick();
  list.value?.querySelector<HTMLElement>(`[data-key="${CSS.escape(key)}"]`)?.focus();
}

function onKey(event: KeyboardEvent, item: T, index: number) {
  if (event.target !== event.currentTarget || props.disabled) return;
  if (event.key === ' ') {
    if (!props.movable(item)) return;
    event.preventDefault();
    const current = picked.value;
    if (!current) {
      picked.value = { key: item.key, from: index, order: [...props.items] };
      live.value = t('shell.sort.picked', { name: nameOf(item, index), n: index + 1, count: props.items.length });
      return;
    }

    picked.value = null;
    const to = current.order.findIndex((other) => other.key === current.key);
    if (current.from !== to) emit('move', current.from, to);
    else live.value = t('shell.sort.putBack');
    return;
  }

  const current = picked.value;
  if (!current) return;
  if (event.key === 'Escape') {
    event.preventDefault();
    event.stopPropagation();
    picked.value = null;
    live.value = t('shell.sort.cancelled');
    void focusTile(item.key);
    return;
  }

  const step = event.key === 'ArrowLeft' ? -1 : event.key === 'ArrowRight' ? 1 : 0;
  if (step === 0) return;
  event.preventDefault();
  event.stopPropagation();
  const target = index + step;
  const beside = current.order[target];
  if (!beside || !props.movable(beside)) return;
  picked.value = { ...current, order: moveItem(current.order, index, target) };
  live.value = t('shell.sort.movedTo', { n: target + 1, count: props.items.length });
  void focusTile(item.key);
}

let sortable: Sortable | null = null;
let cancelled = false;

// Esc during a drag: end Sortable's drag with a pointer release, and ignore the move in onEnd.
function onEscape(event: KeyboardEvent) {
  if (event.key !== 'Escape') return;
  event.preventDefault();
  event.stopPropagation();
  cancelled = true;
  for (const type of ['pointerup', 'mouseup']) document.dispatchEvent(new MouseEvent(type, { bubbles: true }));
}

function outsideTheGallery(event: Event | undefined) {
  const box = list.value?.getBoundingClientRect();
  const touch = (event as TouchEvent | undefined)?.changedTouches?.[0];
  const pointer = touch ?? (event as MouseEvent | undefined);
  if (!box || typeof pointer?.clientX !== 'number') return false;
  return pointer.clientX < box.left - 20 || pointer.clientX > box.right + 20 || pointer.clientY < box.top - 20 || pointer.clientY > box.bottom + 20;
}

function onEnd(event: Sortable.SortableEvent) {
  document.removeEventListener('keydown', onEscape, true);
  document.body.classList.remove('dragging');
  // Sortable moved the node itself; Vue owns the list, so the node goes back before the data changes.
  event.item.remove();
  event.from.insertBefore(event.item, event.from.children[event.oldIndex ?? 0] ?? null);
  const from = event.oldDraggableIndex;
  const to = event.newDraggableIndex;
  if (cancelled || outsideTheGallery((event as Sortable.SortableEvent & { originalEvent?: Event }).originalEvent) || from === undefined || to === undefined || from === to) {
    live.value = t('shell.sort.cancelled');
    return;
  }

  emit('move', from, to);
}

onMounted(() => {
  if (!list.value) return;
  sortable = Sortable.create(list.value, {
    draggable: '.movable',
    filter: '.rm, input, button',
    preventOnFilter: false,
    forceFallback: true,
    fallbackOnBody: true,
    fallbackClass: 'lifted',
    fallbackTolerance: 6,
    delay: 250,
    delayOnTouchOnly: true,
    touchStartThreshold: 6,
    ghostClass: 'slot',
    chosenClass: 'chosen',
    animation: 150,
    disabled: props.disabled === true,
    onMove: (event) => event.related.classList.contains('movable'),
    onStart: () => {
      cancelled = false;
      document.body.classList.add('dragging');
      document.addEventListener('keydown', onEscape, true);
    },
    onEnd,
  });
});

watch(() => props.disabled, (value) => sortable?.option('disabled', value === true));
onBeforeUnmount(() => {
  document.removeEventListener('keydown', onEscape, true);
  document.body.classList.remove('dragging');
  sortable?.destroy();
});
</script>

<template>
  <ol ref="list" class="sgrid" :class="{ picking: picked }" :aria-label="listLabel" data-testid="sortable">
    <li
      v-for="(item, index) in shown" :key="item.key" class="stile" :class="{ movable: movable(item), kbd: picked?.key === item.key }" :data-key="item.key"
      :tabindex="movable(item) ? 0 : undefined" :aria-label="nameOf(item, index)" :aria-roledescription="movable(item) ? t('shell.sort.roleDescription') : undefined"
      :data-testid="testId" @keydown="onKey($event, item, index)"
      @focusout="onFocusOut($event, item)"
    >
      <slot :item="item" :index="index" />
    </li>
    <slot name="after" />
  </ol>
  <p class="sr-only" role="status" aria-live="polite">{{ live }}</p>
</template>
