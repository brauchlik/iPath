<script setup lang="ts">
import { onMounted, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import { getNotifications } from '@ui/api/notifications';
import type { AppNotification } from '@ui/api/types';
import NotificationLine from '@ui/components/NotificationLine.vue';
import { isTaskKind } from '@ui/content/taskText';
import { ipathUserKey, shownUserName } from '@ui/content/personCard';
import { formatDateTime } from '@ui/i18n/formatDate';
import type { Locale } from '@ui/i18n/locale';
import { useNotifications } from '@ui/notifications/useNotifications';
import { manager } from '../services';

// MOB8: the bell's list on the phone, online only: newest first, an unread row marked, a tap marks it read and opens what it is about (the case; for a task waiting
// for an answer, My tasks). Messages show their text; replying and deleting stay on the web (a device may not call them).
const { t, locale } = useI18n();
const router = useRouter();
const notes = useNotifications();
const nameOf = (item: AppNotification) => shownUserName(item.actor?.userName) ?? t(ipathUserKey);
const when = (item: AppNotification) => formatDateTime(item.createdOn, locale.value as Locale);

async function reload() {
  await Promise.all([notes.load('All'), notes.refreshCount()]);
}

// A new row came over the stream (the count rose): the newest page is read and the rows not yet in the list are put in front, so the pages the person loaded stay.
async function takeNewRows() {
  if (notes.items.value.length === 0) {
    await notes.load('All');
    return;
  }

  const result = await getNotifications('All');
  if (!result.ok) return;
  const known = new Set(notes.items.value.map((n) => n.id));
  const fresh = result.data.items.filter((n) => !known.has(n.id));
  if (fresh.length > 0) notes.items.value = [...fresh, ...notes.items.value];
}

watch(() => notes.unread.value.total, (now, before) => {
  if (now > before && manager.online.value) void takeNewRows();
});

// The phone comes back online (the list was never loaded, or is old): load it again.
watch(() => manager.online.value, (online) => {
  if (online) void reload();
});

onMounted(() => {
  if (manager.online.value) void reload();
});

function target(item: AppNotification): string | null {
  if (item.kind === 'TaskProposed') return '/tasks';
  if (item.kind === 'TaskAssigned') return '/tasks?tab=inProgress';
  return item.caseId ? `/cases/${item.caseId}` : null;
}

async function open(item: AppNotification) {
  const to = target(item);
  void notes.markRead(item);
  if (to) await router.push(to);
}

const hiddenKey = (item: AppNotification) =>
  isTaskKind(item.kind) ? 'shell.notifications.taskHidden' : item.kind === 'CaseComment' ? 'shell.notifications.commentedHidden' : 'shell.notifications.newCaseHidden';
</script>

<template>
  <main class="m-page" data-testid="notifications-screen">
    <div class="m-headrow">
      <h1 class="m-title">{{ t('shell.notifications.title') }}</h1>
      <button v-if="manager.online.value && notes.items.value.some((n) => !n.read)" type="button" class="linkbtn m-markall" data-testid="notifications-mark-all" @click="notes.markAll()">
        {{ t('shell.notifications.markAll') }}
      </button>
    </div>
    <p v-if="!manager.online.value" class="note warn" role="status" data-testid="notifications-offline">{{ t('mobile.offline.listNeedsConnection') }}</p>
    <template v-else>
      <p v-if="notes.loadState.value === 'loading' && notes.items.value.length === 0" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <div v-else-if="notes.loadState.value === 'error'" class="note bad" role="alert">
        <span>{{ t('common.error.generic') }}</span>
        <button type="button" class="linkbtn" @click="reload">{{ t('shell.retry') }}</button>
      </div>
      <p v-else-if="notes.items.value.length === 0" class="empty" data-testid="notifications-empty">{{ t('shell.notifications.empty') }}</p>
      <ul v-else class="m-list m-notes" data-testid="notification-list">
        <li v-for="item in notes.items.value" :key="item.id" :data-kind="item.kind" :data-read="item.read ? 'true' : 'false'" data-testid="notification">
          <button type="button" class="m-note" :class="{ unread: !item.read }" @click="open(item)">
            <span v-if="item.kind === 'Message'" class="m-note-text"><b>{{ nameOf(item) }}</b> {{ t('shell.notifications.sentYou') }}</span>
            <span v-else-if="item.caseId" class="m-note-text"><NotificationLine :item="item" /></span>
            <span v-else class="m-note-text">{{ t(hiddenKey(item)) }}</span>
            <span v-if="item.kind === 'Message' && item.text" class="m-note-body" data-testid="notification-text">{{ item.text }}</span>
            <small class="m-note-when">{{ when(item) }}</small>
          </button>
        </li>
      </ul>
      <button v-if="notes.nextCursor.value && notes.items.value.length > 0" type="button" class="btn ghost m-more" :disabled="notes.loadingMore.value" data-testid="notifications-more" @click="notes.loadMore()">
        {{ t('shell.notifications.loadMore') }}
      </button>
    </template>
  </main>
</template>
