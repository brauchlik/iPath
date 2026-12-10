<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import BrandWordmark from './BrandWordmark.vue';
import LanguageSwitcher from './LanguageSwitcher.vue';
import Icon from './Icon.vue';

// About is always offered (MANLINK1: also before signing in); Imprint, Privacy and Terms stay hidden until their pages exist.
// "Sign in" replaces the old "Create account" link: a new person goes from the sign-in page to the registration page (the sign-in page offers "Create an account" when sign-up is open).
const { t } = useI18n();
const route = useRoute();
</script>

<template>
  <header class="pubbar">
    <RouterLink to="/" class="brand"><BrandWordmark /></RouterLink>
    <nav class="util-nav" :aria-label="t('common.siteLinks')">
      <span class="util"><Icon name="language" size="16" /><LanguageSwitcher /></span>
      <RouterLink class="util" to="/about" data-testid="pub-about">{{ t('shell.util.about') }}</RouterLink>
      <RouterLink v-if="route?.path !== '/login'" class="util reg-link" to="/login" data-testid="pub-signin">{{ t('account.login.title') }}</RouterLink>
    </nav>
  </header>
</template>
