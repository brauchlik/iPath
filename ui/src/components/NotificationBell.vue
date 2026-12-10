<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import type { AppNotification, NotificationFilter } from '../api/types';
import { formatDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { badgeText } from '../content/badgeCount';
import { caseDisplayTitle } from '../content/caseSummary';
import { initials } from '../content/initials';
import { isTaskKind } from '../content/taskText';
import { ipathUserKey, shownUserName } from '../content/personCard';
import { useNotifications } from '../notifications/useNotifications';
import Icon from './Icon.vue';
import MessageBox from './MessageBox.vue';
import NotificationLine from './NotificationLine.vue';

// The bell (mockup 09, N1a, N1b): the unread count, one list newest first with All / Messages / Cases (each with its own unread count),
// "Load more", a click marks an item read, "Mark all as read". Messages show their text (plain text only), the case they are about,
// Reply and Delete. Live by SSE: a new item pulses the bell and shows a note bottom right for 4 s; the poll stays as the fallback.
const props = defineProps<{ accountId: string }>();
const { t, locale } = useI18n();
// The server names a case (caseId) only for a reader who may see it; its title may be empty.
const shown = (item: AppNotification) => caseDisplayTitle({ title: item.caseTitle }, t);
const notes = useNotifications();
const open = ref(false);
const box = ref<HTMLElement | null>(null);
const bellButton = ref<HTMLButtonElement | null>(null);
const replyTo = ref<string | null>(null);
const filters: { value: NotificationFilter; key: string; unread: () => number }[] = [
  { value: 'All', key: 'shell.notifications.all', unread: () => 0 },
  { value: 'Messages', key: 'shell.notifications.messages', unread: () => notes.unread.value.messages },
  { value: 'Cases', key: 'shell.notifications.cases', unread: () => notes.unread.value.cases },
];
const count = computed(() => notes.unread.value.total);
// TASK1c: "n tasks waiting for me" (left out of the count while 0); it links to My tasks.
const tasksWaiting = computed(() => notes.unread.value.tasksWaiting ?? 0);
const countText = computed(() => badgeText(count.value));
const capped = (n: number) => (n > 99 ? '99+' : String(n));
const nameOf = (item: AppNotification) => shownUserName(item.actor?.userName) ?? t(ipathUserKey);
const noteShownMs = 4000;
const pinging = ref(false);
const note = ref<AppNotification | null>(null);
let noteTimer: ReturnType<typeof setTimeout> | undefined;

// A new item arrived live: the bell pulses, the note shows it for a moment, and an open list takes it in.
watch(notes.arrivals, async () => {
  const item = notes.arrived.value;
  if (!item) return;
  pinging.value = false;
  await nextTick();
  pinging.value = true;
  note.value = item;
  clearTimeout(noteTimer);
  noteTimer = setTimeout(() => {
    note.value = null;
  }, noteShownMs);
  if (open.value && replyTo.value === null) await notes.load();
});

function snippet(text: string | null) {
  const line = (text ?? '').replace(/\s+/g, ' ').trim();
  return line.length > 80 ? `${line.slice(0, 80)}…` : line;
}

async function toggle() {
  open.value = !open.value;
  replyTo.value = null;
  if (open.value) {
    await Promise.all([notes.load(), notes.refreshCount()]);
  }
}

async function choose(filter: NotificationFilter) {
  replyTo.value = null;
  await notes.load(filter);
}

function when(item: AppNotification) {
  return formatDateTime(item.createdOn, locale.value as Locale);
}

async function close() {
  open.value = false;
  await nextTick();
  bellButton.value?.focus();
}

function onOutside(event: MouseEvent) {
  if (open.value && box.value && !box.value.contains(event.target as Node)) open.value = false;
}

async function onEscape(event: KeyboardEvent) {
  if (open.value && event.key === 'Escape') {
    event.preventDefault();
    await close();
  }
}

async function remove(item: AppNotification) {
  if (replyTo.value === item.id) replyTo.value = null;
  await notes.remove(item);
}

onMounted(() => {
  notes.start(props.accountId);
  document.addEventListener('click', onOutside);
  document.addEventListener('keydown', onEscape);
});
onBeforeUnmount(() => {
  clearTimeout(noteTimer);
  notes.stop();
  document.removeEventListener('click', onOutside);
  document.removeEventListener('keydown', onEscape);
});
</script>

<template>
  <div ref="box" class="bellbox">
    <button
      ref="bellButton" type="button" class="bell" :class="{ on: open, ping: pinging }" :aria-expanded="open ? 'true' : 'false'" aria-controls="notification-panel"
      :aria-label="count > 0 ? t('shell.notifications.openUnread', { count }) : t('shell.notifications.open')" data-testid="bell" @click="toggle"
      @animationend="pinging = false"
    >
      <Icon name="notifications" size="22" />
      <span v-if="count > 0" class="n" aria-hidden="true" data-testid="bell-count">{{ countText }}</span>
    </button>
    <div v-if="open" id="notification-panel" class="npanel" role="region" :aria-label="t('shell.notifications.title')" data-testid="notification-panel">
      <div class="nh">
        <b>{{ t('shell.notifications.title') }}</b>
        <span class="grow" />
        <button type="button" class="linkbtn" data-testid="notifications-mark-all" @click="notes.markAll()">{{ t('shell.notifications.markAll') }}</button>
      </div>
      <div class="nchips" role="group" :aria-label="t('shell.notifications.filter')">
        <button
          v-for="f in filters" :key="f.value" type="button" :class="{ on: notes.filter.value === f.value }" :aria-pressed="notes.filter.value === f.value ? 'true' : 'false'"
          :data-testid="`notifications-filter-${f.value}`" @click="choose(f.value)"
        >
          {{ t(f.key) }}<span v-if="f.unread() > 0" class="cn" :data-testid="`notifications-unread-${f.value}`"> {{ capped(f.unread()) }}</span>
        </button>
      </div>
      <RouterLink v-if="tasksWaiting > 0" class="ntasks" to="/my/tasks" data-testid="notifications-tasks-waiting" @click="close">
        {{ t('shell.tasks.waitingBadge', tasksWaiting) }}
      </RouterLink>
      <p v-if="notes.loadState.value === 'loading' && notes.items.value.length === 0" class="nempty" aria-busy="true">{{ t('common.loading') }}</p>
      <p v-else-if="notes.loadState.value === 'error'" class="nempty" role="alert">{{ t('common.error.generic') }}</p>
      <p v-else-if="notes.items.value.length === 0" class="nempty" data-testid="notifications-empty">{{ t('shell.notifications.empty') }}</p>
      <ul v-else class="nlist" data-testid="notification-list">
        <li
          v-for="item in notes.items.value" :key="item.id" class="nit" :class="{ unread: !item.read }" :data-kind="item.kind"
          :data-read="item.read ? 'true' : 'false'" data-testid="notification" @click="notes.markRead(item)"
        >
          <span v-if="item.kind === 'Message'" class="ic av" aria-hidden="true">{{ initials(nameOf(item)) }}</span>
          <span v-else class="ic" aria-hidden="true"><Icon :name="isTaskKind(item.kind) ? 'person_add' : item.kind === 'CaseComment' ? 'comment' : 'description'" size="16" /></span>
          <div class="bd">
            <template v-if="item.kind === 'Message'">
              <span><b>{{ nameOf(item) }}</b> {{ t('shell.notifications.sentYou') }}</span>
              <small>{{ when(item) }}</small>
              <p class="msg" data-testid="notification-text">{{ item.text }}</p>
              <RouterLink v-if="!!item.caseId" class="about" :to="`/cases/${item.caseId}`" @click="close">
                {{ t('shell.notifications.about', { title: shown(item) }) }}
              </RouterLink>
              <MessageBox
                v-if="replyTo === item.id && item.actor" :user-id="item.actor.userId" :name="nameOf(item)"
                :case-id="!!item.caseId ? item.caseId : null" @done="replyTo = null"
              />
              <div v-else class="acts">
                <button v-if="item.actor" type="button" class="linkbtn" data-testid="notification-reply" @click.stop="replyTo = item.id">{{ t('shell.notifications.reply') }}</button>
                <button type="button" class="linkbtn" data-testid="notification-delete" @click.stop="remove(item)">{{ t('shell.notifications.delete') }}</button>
              </div>
            </template>
            <template v-else-if="isTaskKind(item.kind)">
              <RouterLink v-if="!!item.caseId" class="line" :to="`/cases/${item.caseId}`" data-testid="notification-task" @click="notes.markRead(item); close()">
                <NotificationLine :item="item" />
              </RouterLink>
              <span v-else class="line">{{ t('shell.notifications.taskHidden') }}</span>
              <small>{{ when(item) }}</small>
            </template>
            <template v-else>
              <RouterLink v-if="!!item.caseId" class="line" :to="`/cases/${item.caseId}`" @click="notes.markRead(item); close()">
                <NotificationLine :item="item" />
              </RouterLink>
              <span v-else class="line">{{ item.kind === 'CaseComment' ? t('shell.notifications.commentedHidden') : t('shell.notifications.newCaseHidden') }}</span>
              <small>{{ when(item) }}</small>
            </template>
          </div>
        </li>
      </ul>
      <div v-if="notes.nextCursor.value && notes.items.value.length > 0" class="nmore">
        <button type="button" class="linkbtn" :disabled="notes.loadingMore.value" data-testid="notifications-more" @click.stop="notes.loadMore()">
          {{ t('shell.notifications.loadMore') }}
        </button>
      </div>
      <div class="nf"><RouterLink to="/my/notification-settings" @click="close">{{ t('shell.notifications.settings') }}</RouterLink></div>
    </div>
    <div v-if="note" class="ntoast" role="status" data-testid="notification-toast">
      <template v-if="note.kind === 'Message'">
        <span><b>{{ nameOf(note) }}</b> {{ t('shell.notifications.sentYou') }}</span>
        <span class="snip">{{ snippet(note.text) }}</span>
      </template>
      <NotificationLine v-else-if="!!note.caseId" :item="note" />
      <span v-else>{{ isTaskKind(note.kind) ? t('shell.notifications.taskHidden') : note.kind === 'CaseComment' ? t('shell.notifications.commentedHidden') : t('shell.notifications.newCaseHidden') }}</span>
    </div>
  </div>
</template>
