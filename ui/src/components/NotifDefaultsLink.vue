<script setup lang="ts">
import { nextTick } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';

// NOTIFUI1: "your default for all groups": a link from the group dialog to the "For all my groups" section of the notification settings page. The dialog
// closes first (it sits on that page or on the group page); the page scrolls to the section itself when it opens, and here for the case that it is already open.
const emit = defineEmits<{ go: [] }>();
const { t } = useI18n();
const router = useRouter();
const target = { path: '/my/notification-settings', hash: '#notif-defaults' };

async function go() {
  emit('go');
  await router.push(target);
  await nextTick();
  document.getElementById('notif-defaults')?.scrollIntoView?.({ block: 'start' });
}
</script>

<template>
  <a :href="router.resolve(target).href" class="link" data-testid="notif-defaults-link" @click.prevent="go">{{ t('notif.defaults.linkText') }}</a>
</template>
