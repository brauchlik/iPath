<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import { joinRoom } from '../api/rooms';
import { consumeRoomLink } from '../account/linkFragment';
import PublicLayout from '../components/PublicLayout.vue';

// The invitation link (CR1): the token was taken out of the address before the router started (linkFragment) and goes only into the
// body of this one request; then the address is the room's, with no token in it.
const { t } = useI18n();
const router = useRouter();
const state = ref<'joining' | 'invalid' | 'full'>('joining');

onMounted(async () => {
  const link = consumeRoomLink();
  if (!link) {
    state.value = 'invalid';
    return;
  }

  const result = await joinRoom(link.roomId, link.token);
  if (result.ok) {
    await router.replace(`/rooms/${encodeURIComponent(link.roomId)}`);
  } else {
    state.value = result.status === 409 ? 'full' : 'invalid';
  }
});
</script>

<template>
  <PublicLayout card="narrow" hide-register>
    <h1 tabindex="-1">{{ t('shell.room.join.title') }}</h1>
    <p v-if="state === 'joining'" role="status">{{ t('shell.room.join.joining') }}</p>
    <p v-else-if="state === 'full'" class="note bad" role="alert">{{ t('shell.room.join.full') }}</p>
    <p v-else class="note bad" role="alert">{{ t('shell.room.join.invalid') }}</p>
  </PublicLayout>
</template>
