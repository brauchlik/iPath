<script setup lang="ts">
import EnvLine from './EnvLine.vue';
import PublicFooter from './PublicFooter.vue';
import PublicHeader from './PublicHeader.vue';
import { useEnvText } from '../session/useEnvText';

// card: the page's content in one centred card ("wide" for the register form); without it the slot fills the page.
defineProps<{ card?: 'narrow' | 'wide'; footer?: boolean; hideRegister?: boolean }>();
const envText = useEnvText();
</script>

<template>
  <div class="public" :class="{ bare: !card }">
    <PublicHeader :hide-register="hideRegister" />
    <main class="pubmain" :class="{ center: card }">
      <div v-if="card" class="card" :class="card"><slot /></div>
      <slot v-else />
    </main>
    <PublicFooter v-if="footer" />
    <!-- ENV1: the card pages have no footer; the installation's name and version still show, one small line under the card. -->
    <div v-else-if="envText" class="pubenv"><EnvLine /></div>
  </div>
</template>
