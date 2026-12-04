<script setup lang="ts">
import { onMounted, ref } from 'vue';
import PublicLayout from '../components/PublicLayout.vue';
import SignInForm from '../components/SignInForm.vue';
import { getExternalProviders } from '../api/account';
import type { ExternalProvider } from '../api/account';

const providers = ref<ExternalProvider[]>([]);

onMounted(async () => {
  const result = await getExternalProviders();
  if (result.ok) {
    providers.value = result.data;
  }
});
</script>

<template>
  <PublicLayout card="narrow">
    <SignInForm :providers="providers" />
  </PublicLayout>
</template>
