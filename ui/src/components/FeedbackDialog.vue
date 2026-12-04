<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import { sendFeedback } from '../api/feedback';
import { buildFeedbackContext } from '../feedback/context';
import { recentErrors, recentFailedCalls } from '../feedback/recent';
import ModalDialog from './ModalDialog.vue';

// "Give feedback…" (mockup 21): one plain text and what is sent with it, shown before Send. The context is built once, when the dialog
// opens, by the one allow-list builder (never case text, titles, comment text, search text or images).
const props = defineProps<{ userId: string; name: string }>();
const emit = defineEmits<{ close: [] }>();
const { t } = useI18n();
const route = useRoute();
const maxLength = 4000;
const text = ref('');
const showContext = ref(false);
const state = ref<'editing' | 'sending' | 'sent' | 'error' | 'tooMany'>('editing');
const canSend = computed(() => text.value.trim().length > 0 && state.value !== 'sending');
let closeTimer: number | undefined;

const context = buildFeedbackContext({
  routePattern: route.matched.at(-1)?.path ?? route.path,
  routeParams: route.params,
  version: __APP_VERSION__,
  commit: __APP_COMMIT__,
  userAgent: navigator.userAgent,
  width: window.innerWidth,
  height: window.innerHeight,
  now: new Date(),
  userId: props.userId,
  failedCalls: recentFailedCalls(),
  errors: recentErrors(),
});
const lastErrors = [
  ...context.failedCalls.map((c) => `${c.method} ${c.path} → ${c.status === 0 ? t('feedback.noAnswer') : c.status}`),
  ...context.errors.map((e) => e.message),
];

async function send(close: () => void) {
  if (!canSend.value) return;
  state.value = 'sending';
  const result = await sendFeedback(text.value, context);
  if (result.ok) {
    state.value = 'sent';
    closeTimer = window.setTimeout(close, 1600);
    return;
  }

  state.value = result.status === 429 ? 'tooMany' : 'error';
}

onBeforeUnmount(() => window.clearTimeout(closeTimer));
</script>

<template>
  <ModalDialog :title="t('feedback.title')" @close="emit('close')">
    <div v-if="state === 'sent'" class="thanks" role="status" data-testid="feedback-thanks">
      <b>{{ t('feedback.thanks') }}</b>
    </div>
    <template v-else>
      <label class="sr-only" for="feedback-text">{{ t('feedback.label') }}</label>
      <textarea
        id="feedback-text" v-model="text" class="ftext" :maxlength="maxLength" :placeholder="t('feedback.placeholder')"
        data-testid="feedback-text"
      />
      <p class="fctx">
        {{ t('feedback.sentWith') }} <b>{{ t('feedback.never') }}</b>
        <button type="button" class="flink" :aria-expanded="showContext" data-testid="feedback-show" @click="showContext = !showContext">
          {{ showContext ? t('feedback.hide') : t('feedback.show') }}
        </button>
      </p>
      <dl v-if="showContext" class="fdl" data-testid="feedback-context">
        <dt>{{ t('feedback.ctx.page') }}</dt><dd>{{ context.page.path }}</dd>
        <dt>{{ t('feedback.ctx.version') }}</dt><dd>{{ context.version }} · {{ context.commit }}</dd>
        <dt>{{ t('feedback.ctx.browser') }}</dt><dd>{{ context.browser }} · {{ context.window.width }} × {{ context.window.height }}</dd>
        <dt>{{ t('feedback.ctx.time') }}</dt><dd>{{ context.time }}</dd>
        <dt>{{ t('feedback.ctx.user') }}</dt><dd>{{ name }}</dd>
        <dt>{{ t('feedback.ctx.errors') }}</dt>
        <dd>
          <template v-if="lastErrors.length"><span v-for="(line, i) in lastErrors" :key="i" class="fline">{{ line }}</span></template>
          <template v-else>{{ t('feedback.ctx.none') }}</template>
        </dd>
      </dl>
      <p v-if="state === 'tooMany'" class="fnote bad" role="alert">{{ t('feedback.tooMany') }}</p>
      <p v-else-if="state === 'error'" class="fnote bad" role="alert">{{ t('common.error.generic') }}</p>
    </template>
    <template v-if="state !== 'sent'" #footer="{ close }">
      <button type="button" class="sbtn" data-testid="feedback-cancel" @click="close()">{{ t('common.cancel') }}</button>
      <button type="button" class="sbtn pri" :disabled="!canSend" data-testid="feedback-send" @click="send(close)">{{ t('feedback.send') }}</button>
    </template>
  </ModalDialog>
</template>

<style scoped>
.ftext { width: 100%; min-height: 130px; box-sizing: border-box; border: 1px solid var(--line); border-radius: 6px; padding: 8px 10px; background: var(--surface-2); color: var(--text); font: inherit; resize: vertical; }
.fctx { margin: 10px 0 0; color: var(--text-2); font-size: 13px; line-height: 1.5; }
.fctx b { color: var(--text); }
.flink { background: none; border: 0; padding: 0 0 0 4px; color: var(--accent); font: inherit; cursor: pointer; }
.fdl { display: grid; grid-template-columns: 90px 1fr; gap: 4px 12px; margin: 10px 0 0; font-size: 12.5px; }
.fdl dt { color: var(--text-3); }
.fdl dd { margin: 0; overflow-wrap: anywhere; }
.fline { display: block; }
.fnote { margin: 8px 0 0; font-size: 13px; }
.fnote.bad { color: var(--bad); }
.thanks { padding: 18px 4px; font-size: 15px; }
</style>
