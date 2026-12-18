<script setup lang="ts">
import { ref, type Component } from 'vue';
import AppShell from '../components/AppShell.vue';
import TwoFactorGate from '../components/TwoFactorGate.vue';
import { isSystemAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';

// QROLE1: the questionnaire pages of a questionnaire admin who is no system admin. The role needs 2FA on every questionnaire call, so the code
// (or the "set it up first" notice) comes before the page; a system admin gets the page at once, as before. The server still refuses without it.
defineProps<{ page: Component }>();
const open = ref(isSystemAdmin(useSession().me.value));
</script>

<template>
  <component :is="page" v-if="open" />
  <AppShell v-else>
    <div class="qgate" data-testid="questionnaire-gate"><TwoFactorGate @open="open = true" /></div>
  </AppShell>
</template>

<style scoped>
.qgate { padding: 18px 22px; max-width: 640px; }
</style>
