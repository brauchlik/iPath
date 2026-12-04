<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { useRegistration } from '../account/useRegistration';
import BrandWordmark from './BrandWordmark.vue';
import LanguageSwitcher from './LanguageSwitcher.vue';
import Icon from './Icon.vue';

// About, Imprint, Privacy and Terms stay hidden until their pages exist.
defineProps<{ hideRegister?: boolean }>();
const { t } = useI18n();
const { page } = useRegistration();
</script>

<template>
  <header class="pubbar">
    <RouterLink to="/" class="brand"><BrandWordmark /></RouterLink>
    <nav class="util-nav" :aria-label="t('common.siteLinks')">
      <span class="util"><Icon name="language" size="16" /><LanguageSwitcher /></span>
      <RouterLink v-if="page?.open && !hideRegister" class="util reg-link" to="/account/register">
        {{ t('common.createAccount') }}
      </RouterLink>
    </nav>
  </header>
</template>
