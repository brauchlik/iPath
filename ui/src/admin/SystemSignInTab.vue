<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getSignInProviders, type SignInProviders } from '../api/signInProviders';
import TwoFactorGate from '../components/TwoFactorGate.vue';
import SignInProviderCard from './SignInProviderCard.vue';

// GOOGLE1: Administration › System › Sign-in. Google and the generic OpenID Connect provider, each one block with its own Save; both are views of
// one settings object, so they share the version of its read (a save of one block gives the other block the new version too).
const { t } = useI18n();
const providers = ref<SignInProviders | null>(null);
const failed = ref(false);

onMounted(async () => {
  const result = await getSignInProviders();
  if (result.ok) providers.value = result.data;
  else failed.value = true;
});
</script>

<template>
  <div data-testid="system-signin">
    <p class="intro">{{ t('admin.signin.intro') }}</p>
    <p v-if="failed" class="intro bad" role="alert">{{ t('common.error.generic') }}</p>
    <TwoFactorGate v-if="providers">
      <SignInProviderCard :provider="providers.google" :version="providers.version" @saved="providers = $event" />
      <SignInProviderCard :provider="providers.oidc" :version="providers.version" @saved="providers = $event" />
    </TwoFactorGate>
  </div>
</template>

<style scoped>
.intro { margin: 0 0 12px; color: var(--text-2); font-size: 13px; line-height: 1.5; }
.bad { color: var(--bad); }
</style>
