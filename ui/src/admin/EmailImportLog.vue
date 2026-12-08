<script setup lang="ts">
import { onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { countEmailImportLog, searchEmailImportLog, type EmailImportLogCounts, type EmailImportLogRow, type EmailImportStatus } from '../api/emailImport';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { statusText } from './emailImportText';
import { useRowLink } from '../content/useRowLink';

// EMAILIN1: the import log: a status per message and the counts per status. Ids, codes and counts only; never a subject, a text or a file name.
const props = defineProps<{ mailboxIds: string[]; refresh: number }>();
const { t, locale } = useI18n();
const rowLink = useRowLink();
const pageSize = 25;
const counts = ref<EmailImportLogCounts | null>(null);
const rows = ref<EmailImportLogRow[]>([]);
const total = ref(0);
const status = ref<EmailImportStatus | ''>('');
const mailbox = ref('');
const failed = ref(false);
const statuses: EmailImportStatus[] = ['Published', 'Draft', 'Retrying', 'Rejected', 'UnknownSender', 'SenderNotVerified', 'Ignored', 'Failed'];

async function load(more = false) {
  failed.value = false;
  const page = more ? Math.floor(rows.value.length / pageSize) + 1 : 1;
  const [list, count] = await Promise.all([
    searchEmailImportLog(mailbox.value === '' ? null : mailbox.value, status.value === '' ? null : status.value, page, pageSize),
    countEmailImportLog(mailbox.value === '' ? null : mailbox.value),
  ]);
  if (!list.ok || !count.ok) {
    failed.value = true;
    return;
  }

  rows.value = more ? [...rows.value, ...list.data.items] : list.data.items;
  total.value = list.data.totalCount;
  counts.value = count.data;
}

const when = (value: string) => formatDateTime(value, locale.value as Locale);

watch([status, mailbox, () => props.refresh], () => load());
onMounted(() => load());
</script>

<template>
  <section class="log" data-testid="mailimport-log">
    <h3>{{ t('admin.mailimport.logTitle') }}</h3>
    <p class="hintline">{{ t('admin.mailimport.logHint') }}</p>
    <p v-if="failed" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-if="counts" class="counts" data-testid="mailimport-log-counts">
      <span v-for="s in statuses" :key="s" class="chip">{{ statusText(t, s) }}: {{ counts.byStatus[s] ?? 0 }}</span>
    </p>
    <div class="filters">
      <select v-model="mailbox" class="inp sel" :aria-label="t('admin.mailimport.logMailbox')" data-testid="mailimport-log-mailbox">
        <option value="">{{ t('admin.mailimport.logAllMailboxes') }}</option>
        <option v-for="id in mailboxIds" :key="id" :value="id">{{ id }}</option>
      </select>
      <select v-model="status" class="inp sel" :aria-label="t('admin.mailimport.logStatus')" data-testid="mailimport-log-status">
        <option value="">{{ t('admin.mailimport.logAllStatuses') }}</option>
        <option v-for="s in statuses" :key="s" :value="s">{{ statusText(t, s) }}</option>
      </select>
    </div>
    <div class="scrollx">
      <table class="admintable" data-testid="mailimport-log-table">
        <thead>
          <tr>
            <th scope="col">{{ t('admin.mailimport.logWhen') }}</th>
            <th scope="col">{{ t('admin.mailimport.logMailbox') }}</th>
            <th scope="col">{{ t('admin.mailimport.logSender') }}</th>
            <th scope="col">{{ t('admin.mailimport.logStatus') }}</th>
            <th scope="col">{{ t('admin.mailimport.logFiles') }}</th>
            <th scope="col">{{ t('admin.mailimport.logCase') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-if="rows.length === 0"><td colspan="6">{{ t('admin.mailimport.logEmpty') }}</td></tr>
          <tr v-for="r in rows" :key="r.id" data-testid="mailimport-log-row" v-bind="r.caseId ? rowLink(`/cases/${r.caseId}`) : {}">
            <td>{{ when(r.createdOn) }}</td>
            <td>{{ r.mailboxId }}</td>
            <td>{{ r.sender ?? '–' }}</td>
            <td>{{ statusText(t, r.status) }}<small v-if="r.reason"> ({{ r.reason }})</small><small v-if="r.attempts > 1 && r.status === 'Retrying'"> × {{ r.attempts }}</small></td>
            <td>{{ r.files }}<small v-if="r.filesSkipped > 0"> (+{{ r.filesSkipped }} {{ t('admin.mailimport.logSkipped') }})</small></td>
            <td><RouterLink v-if="r.caseId" :to="`/cases/${r.caseId}`">{{ t('admin.mailimport.logOpen') }}</RouterLink><template v-else>–</template></td>
          </tr>
        </tbody>
      </table>
    </div>
    <p v-if="rows.length < total" class="more"><button type="button" class="sbtn" data-testid="mailimport-log-more" @click="load(true)">{{ t('admin.mailimport.logMore') }}</button></p>
  </section>
</template>

<style scoped>
.log { border-top: 1px solid var(--line); padding-bottom: 10px; }
.log h3 { margin: 12px 14px 2px; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); }
.hintline { margin: 4px 14px; color: var(--text-3); font-size: 12.5px; line-height: 1.45; }
.counts { margin: 6px 14px; display: flex; flex-wrap: wrap; gap: 6px; }
.chip { display: inline-block; padding: 1px 8px; border: 1px solid var(--line); border-radius: 10px; font-size: 12px; }
.filters { display: flex; flex-wrap: wrap; gap: 8px; padding: 6px 14px; }
.sel { width: auto; max-width: 100%; min-width: 0; }
.scrollx { position: relative; overflow-x: auto; }
.more { padding: 8px 14px 0; margin: 0; }
small { color: var(--text-3); }
</style>
