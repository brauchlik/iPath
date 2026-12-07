<script setup lang="ts">
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getExternalProviders } from '../api/account';
import type { ExternalProvider } from '../api/account';

// The external sign-in buttons and the "or with email" divider, shared by the front page, /login and the register page
// (signUp: the buttons say "Sign up with ..."). A new external user lands on /account/register/<provider> after the
// provider's return; the external flow carries only the return address, no community.
// The provider list comes from the server; an empty or failed list shows nothing, divider included.
const props = defineProps<{ remember?: boolean; signUp?: boolean }>();
const { t } = useI18n();
const providers = ref<ExternalProvider[]>([]);

onMounted(async () => {
  const result = await getExternalProviders();
  if (result.ok) {
    providers.value = result.data;
  }
});

// An external sign-in is a whole-page navigation to the provider and back; the form only carries the settings.
function start(provider: ExternalProvider) {
  const url = new URL(`/api/account/${provider.id}/`, window.location.href);
  url.searchParams.set('returnUrl', '/');
  if (props.remember) {
    url.searchParams.set('rememberMe', 'true');
  }
  window.location.href = url.toString();
}
</script>

<template>
  <template v-if="providers.length">
    <button v-for="provider in providers" :key="provider.id" type="button" class="btn ghost" @click="start(provider)">
      {{ t(signUp ? 'account.register.signUpWith' : 'account.login.withProvider', { name: provider.displayName }) }}
    </button>
    <div class="or">{{ t('account.login.orEmail') }}</div>
  </template>
</template>
