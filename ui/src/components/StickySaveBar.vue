<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';

// R43 / R46b: the one Save / Cancel bar of every long form (settings pages, profile, questionnaire links, system and email settings, the
// membership grid). Put it as the last child of the form. It shows while the form is dirty (the owner's own dirty logic), flush at the
// bottom of the viewport over the page: the whole width of the content area (from the edge of the sidebar to the right window edge, the
// whole screen width on a phone), text on the left, Cancel and Save on the right, safe-area aware. An invisible copy of it in the flow
// gives the page the room, so the last field is never covered, also when the bar wraps to two lines. Inside a dialog the bar sticks to the
// bottom of the dialog instead. Save and Cancel only emit; the owner keeps its handlers, busy state and messages.
// `note` replaces the "Unsaved changes" text (the membership grid says how many changes are pending). A failure message (`failed`) shows in
// the bar for as long as the owner keeps it; any other message is a short confirmation that shows after the form became clean again, for a
// few seconds, and then goes.
// `always` is for an editor that is opened on purpose (the case editor): the bar then shows for as long as the editor is open, also while
// nothing changed, so Cancel is always within reach. Save stays enabled (saving the unchanged form is harmless); the "Unsaved changes" text
// still follows `dirty`.
const props = withDefaults(defineProps<{
  dirty: boolean;
  saving?: boolean;
  canSave?: boolean;
  message?: string;
  note?: string;
  failed?: boolean;
  always?: boolean;
  saveTestid?: string;
  cancelTestid?: string;
  messageTestid?: string;
}>(), { saving: false, canSave: true, message: '', note: '', failed: false, always: false, saveTestid: 'savebar-save', cancelTestid: 'savebar-cancel', messageTestid: 'savebar-message' });
const emit = defineEmits<{ save: []; cancel: [] }>();
const { t } = useI18n();

const confirmationMs = 4000;
const confirming = ref(false);
let timer: number | undefined;
watch(() => props.message, (message) => {
  window.clearTimeout(timer);
  confirming.value = message !== '' && !props.failed;
  if (confirming.value) timer = window.setTimeout(() => { confirming.value = false; }, confirmationMs);
});
onBeforeUnmount(() => window.clearTimeout(timer));

const shown = computed(() => (props.failed || (!props.dirty && confirming.value) ? props.message : ''));
const visible = computed(() => props.always || props.dirty || shown.value !== '');
const pending = computed(() => props.note || t('common.saveBar.unsaved'));
const spoken = computed(() => (props.dirty ? pending.value : shown.value));
const inDialog = ref(false);
// In a dialog the bar sticks inside it and needs no copy in the flow.
const copies = computed(() => (inDialog.value ? [false] : [true, false]));

const anchor = ref<HTMLElement | null>(null);
let observer: ResizeObserver | undefined;
// The bar is fixed, so it takes its left edge from the content area: the page's own column is narrower than the area it sits in.
function place() {
  const el = anchor.value;
  if (!el || inDialog.value) return;
  // On a phone the rail (position: fixed) lies over the page's left edge: the full-width bar starts right of it.
  const rail = document.querySelector<HTMLElement>('.side');
  const railRight = rail && getComputedStyle(rail).position === 'fixed' ? rail.getBoundingClientRect().right : 0;
  const contentLeft = el.closest('.shell-content')?.getBoundingClientRect().left ?? 0;
  el.style.setProperty('--sb-edge', `${Math.max(contentLeft, railRight)}px`);
}

// On a phone the rail slides away or back with a transition when the window crosses the breakpoint (a turned device, a resized window): it is
// measured again when the slide has ended, not only at its start.
let rail: HTMLElement | null = null;
onMounted(() => {
  rail = document.querySelector<HTMLElement>('.side');
  rail?.addEventListener('transitionend', place);
  inDialog.value = anchor.value?.closest('dialog') != null;
  place();
  window.addEventListener('resize', place);
  const content = anchor.value?.closest('.shell-content');
  if (typeof ResizeObserver !== 'undefined' && content) {
    observer = new ResizeObserver(place);
    observer.observe(content);
  }
});
onBeforeUnmount(() => {
  window.removeEventListener('resize', place);
  rail?.removeEventListener('transitionend', place);
  observer?.disconnect();
});
</script>

<template>
  <div ref="anchor" class="sb-anchor" :class="{ dialog: inDialog }">
    <div class="sr-only" role="status" aria-live="polite" data-testid="savebar-live">{{ spoken }}</div>
    <template v-if="visible">
      <div
        v-for="ghost in copies" :key="String(ghost)" :class="['sb', { ghost }]" :inert="ghost || undefined" :aria-hidden="ghost ? 'true' : undefined"
        :role="ghost ? undefined : 'region'" :aria-label="ghost ? undefined : t('common.saveBar.label')" :data-testid="ghost ? undefined : 'savebar'"
      >
        <span v-if="dirty && !(failed && shown)" class="sb-note" :data-testid="ghost ? undefined : 'savebar-note'">{{ pending }}</span>
        <span
          v-if="shown" class="sb-msg" :class="{ bad: failed }" :role="!ghost && failed ? 'alert' : undefined" :data-testid="ghost ? undefined : messageTestid"
        >{{ shown }}</span>
        <slot v-if="!ghost" name="action" />
        <span class="grow" />
        <template v-if="dirty || always">
          <button type="button" class="abtn sb-btn" :disabled="saving" :data-testid="ghost ? undefined : cancelTestid" :tabindex="ghost ? -1 : undefined" @click="emit('cancel')">{{ t('common.cancel') }}</button>
          <button
            type="button" class="abtn primary sb-btn" :disabled="saving || !canSave" :data-testid="ghost ? undefined : saveTestid" :tabindex="ghost ? -1 : undefined"
            @click="emit('save')"
          >
            {{ t('common.save') }}
          </button>
        </template>
      </div>
    </template>
  </div>
</template>

<style scoped>
.sb-anchor { width: 100%; }
/* The dialog body (.md-body) has 14px / 16px of padding, and a sticky element stays inside its content box: the negative offsets let the bar reach the dialog's edges. */
.sb-anchor.dialog { position: sticky; bottom: -14px; width: auto; margin: 0 -16px; z-index: 2; }
.sb { display: flex; align-items: center; flex-wrap: wrap; gap: 8px 10px; padding: 10px 24px calc(10px + env(safe-area-inset-bottom)); box-sizing: border-box; background: var(--surface); border-top: 1px solid var(--line); }
.sb:not(.ghost) { position: fixed; bottom: 0; left: var(--sb-edge, 0); right: 0; z-index: 12; box-shadow: 0 -6px 16px rgba(0, 0, 0, .1); }
.dialog .sb:not(.ghost) { position: static; box-shadow: 0 -4px 12px rgba(0, 0, 0, .08); }
.sb.ghost { visibility: hidden; }
.sb .grow { flex: 1; }
.sb-note { font-weight: 600; }
.sb-msg { color: var(--ok); font-size: 12.5px; overflow-wrap: anywhere; }
.sb-msg.bad { color: var(--bad); }
.sb-btn { min-height: 36px; }
@media (pointer: coarse) { .sb-btn { min-height: 44px; } }
@media (prefers-reduced-motion: no-preference) {
  .sb:not(.ghost) { animation: sb-in .16s ease-out; }
  .dialog .sb:not(.ghost) { animation: none; }
}
@keyframes sb-in { from { transform: translateY(100%); } to { transform: none; } }
@media (max-width: 760px) {
  .sb { padding-left: 16px; padding-right: 16px; gap: 8px; }
  .sb-note, .sb-msg { flex: 1 1 100%; }
  .sb .grow { display: none; }
  .sb-btn { flex: 1; min-height: 44px; }
}
</style>
