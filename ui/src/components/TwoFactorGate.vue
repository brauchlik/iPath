<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { gateTwoFactor, type TwoFactorGate } from '../account/stepUp';

// ADMIN2FA2: wraps an admin screen that is one sensitive form (outgoing mail, a sign-in provider). When it opens it asks the 2FA status:
// not set up -> a short notice with the link to the profile, no form; set up but no code yet in this session -> the code dialog first, no form
// when it is cancelled (a button asks again); otherwise the form (the slot) is shown. The server still guards every save.
// QROLE1: 'open' tells a parent that shows its screen itself (QuestionnaireGate) that the code is there.
const emit = defineEmits<{ open: [] }>();
const { t } = useI18n();
const state = ref<TwoFactorGate | 'checking'>('checking');

async function check() {
  state.value = 'checking';
  state.value = await gateTwoFactor();
  if (state.value === 'open') emit('open');
}

onMounted(check);
</script>

<template>
  <slot v-if="state === 'open'" />
  <p v-else-if="state === 'checking'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
  <div v-else-if="state === 'setup'" class="gcard tfgate" data-testid="twofactor-gate-setup">
    <p>{{ t('stepUp.setupIntro') }}</p>
    <p><RouterLink class="sbtn pri" to="/account/security" data-testid="twofactor-gate-profile-link">{{ t('stepUp.setupLink') }}</RouterLink></p>
  </div>
  <div v-else class="gcard tfgate" data-testid="twofactor-gate-verify">
    <p>{{ t('stepUp.gateVerify') }}</p>
    <p><button type="button" class="sbtn pri" data-testid="twofactor-gate-retry" @click="check">{{ t('stepUp.gateRetry') }}</button></p>
  </div>
</template>

<style scoped>
.tfgate { padding: 14px 18px; }
.tfgate p { margin: 0 0 10px; }
</style>
