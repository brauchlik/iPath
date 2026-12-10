<script setup lang="ts">
import Icon, { type IconName } from '../components/Icon.vue';

// The room toolbar's icons: decorative, the button carries the name. Material names, see Icon.vue.
export type RoomIconName = 'previous' | 'next' | 'cases' | 'members' | 'invite' | 'close' | 'leave' | 'take' | 'pointer' | 'info' | 'comments' | 'dismiss' | 'mic' | 'chat' | 'send';
defineProps<{ name: RoomIconName }>();

const icons: Record<RoomIconName, IconName> = {
  previous: 'chevron_left',
  next: 'chevron_right',
  cases: 'list',
  members: 'group',
  invite: 'person_add',
  close: 'close',
  leave: 'logout',
  take: 'pan_tool',
  pointer: 'near_me',
  info: 'info',
  comments: 'comment',
  dismiss: 'close',
  mic: 'mic',
  chat: 'chat_bubble_outline',
  send: 'send',
};
</script>

<template>
  <Icon class="ric" :name="icons[name]" size="20" />
</template>
