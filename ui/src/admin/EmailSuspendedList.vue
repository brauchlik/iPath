<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { ipathUserKey } from '../content/personCard';
import { formatShortDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { listSuspendedAlerts, restoreAlerts, type SuspendedAlertUser } from '../api/mail';

// Mockup 19, Sending > Suspended alerts: users whose address bounced for good. iPath sends them no alerts; their subscriptions are kept; they
// still sign in. Restore switches their alerts on again (saving a new address does it by itself). The code and "subscriptions kept" columns
// of the mockup are not built (E1 report).
const emit = defineEmits<{ changed: [] }>();
const { t, locale } = useI18n();
const users = ref<SuspendedAlertUser[]>([]);
const total = ref(0);
const status = ref<'loading' | 'ready' | 'error'>('loading');
const failed = ref(false);
const busy = ref('');

const PAGE = 50;

// The first page, or (more) the next one appended: a mass suspension can list far more than one page.
async function load(more = false) {
  const result = await listSuspendedAlerts(more ? Math.floor(users.value.length / PAGE) + 1 : 1, PAGE);
  status.value = result.ok ? 'ready' : 'error';
  if (!result.ok) return;
  users.value = more ? [...users.value, ...result.data.items] : result.data.items;
  total.value = result.data.totalCount;
}

async function restore(user: SuspendedAlertUser) {
  busy.value = user.userId;
  failed.value = false;
  const result = await restoreAlerts(user.userId);
  busy.value = '';
  if (!result.ok) {
    failed.value = true;
    return;
  }

  await load();
  emit('changed');
}

onMounted(() => load());
</script>

<template>
  <section class="gcard sus" data-testid="mail-suspended">
    <p class="intro">{{ t('admin.email.suspended.intro') }}</p>
    <p v-if="status === 'error'" class="bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="status === 'ready' && users.length === 0" class="none" data-testid="mail-suspended-none">{{ t('admin.email.suspended.none') }}</p>
    <div v-else-if="status === 'ready'" class="tscroll">
      <table class="plain" data-testid="mail-suspended-table">
        <thead>
          <tr><th>{{ t('admin.email.suspended.user') }}</th><th>{{ t('admin.email.suspended.address') }}</th><th>{{ t('admin.email.suspended.since') }}</th><th /></tr>
        </thead>
        <tbody>
          <tr v-for="u in users" :key="u.userId" :data-testid="`suspended-${u.userId}`">
            <td>{{ u.userName ?? t(ipathUserKey) }}</td>
            <td>{{ u.address }}</td>
            <td class="nowrap-date">{{ formatShortDateTime(u.since, locale as Locale) }}</td>
            <td class="act"><button type="button" class="abtn sm" :disabled="busy === u.userId" data-testid="mail-restore" @click="restore(u)">{{ t('admin.email.suspended.restore') }}</button></td>
          </tr>
        </tbody>
      </table>
    </div>
    <p v-if="users.length < total" class="more"><button type="button" class="abtn sm" data-testid="mail-suspended-more" @click="load(true)">{{ t('admin.email.suspended.more', { shown: users.length, total }) }}</button></p>
    <p v-if="failed" class="bad" role="alert" data-testid="mail-suspended-failed">{{ t('common.error.generic') }}</p>
  </section>
</template>

<style scoped>
.intro { margin: 0; padding: 12px 18px; color: var(--text-2); font-size: 13px; line-height: 1.5; border-bottom: 1px solid var(--line); }
.none, .bad { margin: 0; padding: 14px 18px; color: var(--text-3); }
.bad { color: var(--bad); }
.plain { width: 100%; border-collapse: collapse; font-size: 13px; }
.plain th { text-align: left; padding: 8px 18px; color: var(--text-3); font-weight: 600; font-size: 12px; border-bottom: 1px solid var(--line); }
.plain td { padding: 9px 18px; border-bottom: 1px solid var(--line); }
.plain tr:last-child td { border-bottom: 0; }
.nw { white-space: nowrap; }
.more { margin: 0; padding: 10px 18px; }
.act { text-align: right; }
</style>
