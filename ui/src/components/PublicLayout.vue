<script setup lang="ts">
import PublicFooter from './PublicFooter.vue';
import PublicHeader from './PublicHeader.vue';

// card: the page's content in one centred card ("wide" for the register form); without it the slot fills the page.
defineProps<{ card?: 'narrow' | 'wide'; footer?: boolean; hideRegister?: boolean }>();
</script>

<template>
  <div class="public" :class="{ bare: !card }">
    <PublicHeader :hide-register="hideRegister" />
    <main class="pubmain" :class="{ center: card }">
      <div v-if="card" class="card" :class="card"><slot /></div>
      <slot v-else />
    </main>
    <PublicFooter v-if="footer" />
  </div>
</template>
