<script setup lang="ts">
import { computed, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { useGroups } from '@ui/content/useGroups';
import { useNotifications } from '@ui/notifications/useNotifications';
import Icon from '@ui/components/Icon.vue';
import { banner, dismissBanner } from './live/banner';
import FreshnessBar from './components/FreshnessBar.vue';
import LockScreen from './screens/LockScreen.vue';
import { destinationFor } from './router';
import { openPath } from './notices/screen';
import { connection, manager } from './services';

const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const { groups } = useGroups();
const { unread } = useNotifications();

const kind = connection.kind;
const signedIn = computed(() => kind.value === 'ready');
const atHome = computed(() => route.path === '/home');

watch(() => route.path, (path) => (openPath.value = path), { immediate: true });
watch([kind, () => route.path], () => {
  const to = destinationFor(kind.value, route.path);
  if (to) void router.replace(to);
}, { immediate: true });

const bannerText = computed(() => {
  const current = banner.value;
  if (!current) return '';
  const group = groups.value?.find((g) => g.id === current.groupId)?.name ?? '';
  return t(current.kind === 'case' ? 'mobile.banner.newCase' : 'mobile.banner.newComment', { group });
});

function openBanner() {
  const current = banner.value;
  if (!current) return;
  dismissBanner();
  void router.push(`/cases/${current.caseId}`);
}

// Pull to refresh: a drag down of at least 90 px that starts with the page at its top asks for a sync (the same as the Refresh button).
let pullFrom: number | null = null;
const onTouchStart = (event: TouchEvent) => {
  // A finger on a picture pans it (zoomed or not): it never starts a pull. The whole picture box counts, with the caption, arrows and button lying over it.
  const onPicture = event.target instanceof Element && event.target.closest('.imgbox, [data-testid="slide-viewer"]') !== null;
  if (document.documentElement.classList.contains('focus-open') || onPicture) {
    pullFrom = null;
    return;
  }
  pullFrom = window.scrollY <= 0 ? (event.touches[0]?.clientY ?? null) : null;
};
const onTouchEnd = (event: TouchEvent) => {
  const end = event.changedTouches[0]?.clientY;
  if (pullFrom !== null && end !== undefined && end - pullFrom >= 90 && window.scrollY <= 0 && signedIn.value) void manager.requestSync('refresh');
  pullFrom = null;
};

function back() {
  if (window.history.state?.back) router.back();
  else void router.replace('/home');
}
</script>

<template>
  <div class="m-app" @touchstart.passive="onTouchStart" @touchend.passive="onTouchEnd">
    <header v-if="signedIn" class="m-bar">
      <button v-if="!atHome" type="button" class="m-icon" :aria-label="t('mobile.back')" data-testid="back" @click="back"><Icon name="arrow_back" size="24" /></button>
      <RouterLink class="m-brand" to="/home">iPath</RouterLink>
      <RouterLink
        class="m-icon m-bell" to="/notifications" :aria-label="unread.total > 0 ? t('shell.notifications.openUnread', { count: unread.total }) : t('shell.notifications.open')"
        data-testid="open-notifications"
      >
        <Icon name="notifications" size="24" />
        <span v-if="unread.total > 0" class="m-bell-n" aria-hidden="true" data-testid="bell-count">{{ unread.total > 99 ? '99+' : unread.total }}</span>
      </RouterLink>
      <RouterLink class="m-icon" to="/settings" :aria-label="t('mobile.settings.title')" data-testid="open-settings"><Icon name="settings" size="24" /></RouterLink>
    </header>
    <div v-if="manager.wipeFailed.value" class="note bad m-wipe" role="alert" data-testid="wipe-failed">
      <span>{{ t('mobile.wipe.failed') }}</span>
      <button type="button" class="linkbtn" data-testid="wipe-retry" @click="manager.wipeData()">{{ t('mobile.wipe.retry') }}</button>
    </div>
    <FreshnessBar v-if="signedIn" />
    <div v-if="banner && signedIn" class="m-banner" role="status" data-testid="live-banner">
      <button type="button" class="m-banner-open" @click="openBanner">{{ bannerText }}</button>
      <button type="button" class="m-icon" :aria-label="t('mobile.banner.dismiss')" @click="dismissBanner"><Icon name="close" size="24" /></button>
    </div>
    <LockScreen v-if="signedIn && manager.locked.value" />
    <div v-else-if="manager.curtain.value" class="m-curtain" data-testid="curtain" />
    <RouterView v-else />
  </div>
</template>
