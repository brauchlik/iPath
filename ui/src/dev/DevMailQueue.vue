<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getMailQueue, getMailStatus, type MailQueueItem, type MailStatus } from '../api/dev';
import { devErrorKey } from './devErrors';

const pageSize = 20;
const { t, locale } = useI18n();

const status = ref<MailStatus | ''>('');
const page = ref(1);
const total = ref(0);
const mails = ref<MailQueueItem[]>([]);
const loading = ref(false);
const refusal = ref('');
const configured = ref(true);
const pages = computed(() => Math.max(1, Math.ceil(total.value / pageSize)));

// Listed literally so the key check sees them.
const statusKeys: Record<MailStatus, string> = {
  Queued: 'dev.mail.state.Queued',
  Processing: 'dev.mail.state.Processing',
  Succeeded: 'dev.mail.state.Succeeded',
  Failed: 'dev.mail.state.Failed',
};
const statuses = Object.keys(statusKeys) as MailStatus[];

const dateTime = computed(
  () => new Intl.DateTimeFormat(locale.value === 'en' ? 'en-GB' : locale.value, { dateStyle: 'medium', timeStyle: 'medium' }),
);

async function load(nextPage: number) {
  loading.value = true;
  refusal.value = '';
  const result = await getMailQueue(nextPage, pageSize, status.value || null);
  loading.value = false;
  if (!result.ok) {
    refusal.value = devErrorKey(result, 'developer');
    mails.value = [];
    return;
  }

  page.value = result.data.page;
  total.value = result.data.totalCount;
  mails.value = result.data.items;
}

onMounted(async () => {
  const mail = await getMailStatus();
  configured.value = !mail.ok || mail.data.configured;
  await load(1);
});
</script>

<template>
  <section aria-labelledby="dev-mail" data-testid="dev-mail">
    <h2 id="dev-mail">{{ t('dev.mail.title') }}</h2>
    <div class="tools">
      <label for="dev-mail-status">{{ t('dev.mail.status') }}</label>
      <select id="dev-mail-status" v-model="status" class="inp" @change="load(1)">
        <option value="">{{ t('dev.mail.all') }}</option>
        <option v-for="value in statuses" :key="value" :value="value">{{ t(statusKeys[value]) }}</option>
      </select>
      <button type="button" class="sbtn" :disabled="loading" @click="load(page)">{{ t('dev.reload') }}</button>
    </div>
    <p v-if="!configured" class="note bad" role="status" data-testid="dev-mail-unconfigured">{{ t('dev.mail.notConfigured') }}</p>
    <p v-if="refusal" class="note bad" role="alert">{{ t(refusal) }}</p>
    <p v-if="loading && mails.length === 0">{{ t('common.loading') }}</p>
    <p v-else-if="mails.length === 0 && !refusal">{{ t('dev.mail.empty') }}</p>
    <template v-if="mails.length > 0">
      <table class="devtable">
        <thead>
          <tr>
            <th>{{ t('dev.mail.created') }}</th>
            <th>{{ t('dev.mail.template') }}</th>
            <th>{{ t('dev.mail.recipient') }}</th>
            <th>{{ t('dev.mail.subject') }}</th>
            <th>{{ t('dev.mail.status') }}</th>
            <th>{{ t('dev.mail.attempts') }}</th>
            <th>{{ t('dev.mail.lastError') }}</th>
            <th>{{ t('dev.mail.finished') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="mail in mails" :key="mail.id">
            <td>{{ dateTime.format(new Date(mail.createdOn)) }}</td>
            <td>{{ mail.templateName }}</td>
            <td>{{ mail.recipient }}</td>
            <td>{{ mail.subject }}</td>
            <td>{{ t(statusKeys[mail.status] ?? 'common.error.generic') }}</td>
            <td>{{ mail.attempts }}</td>
            <td>{{ mail.lastError }}</td>
            <td>{{ mail.finishedOn ? dateTime.format(new Date(mail.finishedOn)) : '' }}</td>
          </tr>
        </tbody>
      </table>
      <div class="tools">
        <button type="button" class="sbtn" :disabled="loading || page <= 1" @click="load(page - 1)">{{ t('dev.paging.previous') }}</button>
        <span>{{ t('dev.paging.summary', { page, pages, total }) }}</span>
        <button type="button" class="sbtn" :disabled="loading || page >= pages" @click="load(page + 1)">{{ t('dev.paging.next') }}</button>
      </div>
    </template>
  </section>
</template>
