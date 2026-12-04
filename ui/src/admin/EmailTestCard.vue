<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { sendAdminTestMail } from '../api/mail';

// Mockup 19, Sending > Test: a free-text test mail to YOUR OWN address, sent directly (not through the queue, so it works while sending is
// paused). No recipient field: the server takes the signed-in admin's confirmed address. The "last alert of one user" variant is not built.
const { t } = useI18n();
const text = ref('');
const sending = ref(false);
const outcome = ref<{ ok: boolean; message: string } | null>(null);

async function send() {
  sending.value = true;
  outcome.value = null;
  const result = await sendAdminTestMail(text.value.trim() || null);
  sending.value = false;
  if (result.ok) {
    outcome.value = { ok: true, message: t('admin.email.test.sent', { address: result.data.sentTo, ms: result.data.milliseconds }) };
    return;
  }

  const code = result.code ?? String(result.status);
  outcome.value = { ok: false, message: code === 'Mail.NotConfigured' ? t('admin.email.test.notConfigured') : t('admin.email.test.failed', { code }) };
}
</script>

<template>
  <section class="gcard tst" data-testid="mail-test">
    <p class="intro">{{ t('admin.email.test.intro') }}</p>
    <div class="row">
      <textarea v-model="text" rows="3" maxlength="500" :placeholder="t('admin.email.test.placeholder')" :aria-label="t('admin.email.test.label')" data-testid="mail-test-text" />
      <button type="button" class="abtn primary" :disabled="sending" data-testid="mail-test-send" @click="send">{{ t('admin.email.test.send') }}</button>
    </div>
    <p v-if="outcome" class="out" :class="{ bad: !outcome.ok }" role="status" data-testid="mail-test-result">{{ outcome.message }}</p>
  </section>
</template>

<style scoped>
.intro { margin: 0; padding: 12px 18px; color: var(--text-2); font-size: 13px; line-height: 1.5; border-bottom: 1px solid var(--line); }
.row { display: flex; gap: 12px; align-items: flex-start; padding: 14px 18px; }
.row textarea { flex: 1; border: 1px solid var(--line); border-radius: 6px; padding: 8px 10px; background: var(--surface-2); color: var(--text); font: inherit; font-size: 13px; resize: vertical; }
.out { margin: 0; padding: 0 18px 14px; color: var(--text-2); font-size: 13px; }
.out.bad { color: var(--bad); }
</style>
