<script setup lang="ts">
import { nextTick, watch } from 'vue';
import { useRoute } from 'vue-router';
import { useI18n } from 'vue-i18n';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import ChangeEmailBlock from '../components/ChangeEmailBlock.vue';
import ChangePasswordBlock from '../components/ChangePasswordBlock.vue';
import OwnApiTokensBlock from '../components/OwnApiTokensBlock.vue';
import TwoFactorBlock from '../components/TwoFactorBlock.vue';
import { needsTwoFactor } from '../session/adminRoles';

// ACCT1: "Security": the person's own sign-in settings in one place. Change password, (EMAIL3) change email address, two-factor authentication (system admins; the block moved here from
// the profile), the link to "My devices" and the list of the tokens that act as the person. Every call is the server's to judge.
const { t } = useI18n();
const me = useSession().me;
const route = useRoute();

// PROF1: /account/security#change-email (the link on My profile) scrolls to the email form and focuses its first field. The router keeps the hash but does not scroll
// (the form is only there once the session has loaded), so this waits for both.
watch([() => route?.hash, me], async ([hash, who]) => {
  if (hash !== '#change-email' || !who) return;
  await nextTick();
  const form = document.getElementById('change-email');
  if (!form) return;
  form.scrollIntoView?.({ block: 'start' });
  document.getElementById('ce-email')?.focus({ preventScroll: true });
}, { immediate: true });
</script>

<template>
  <AppShell>
    <main class="page-wide">
      <h1 tabindex="-1">{{ t('security.title') }}</h1>
      <p v-if="me" class="sub">{{ me.account.userName }} · {{ me.account.email }}</p>
      <p class="sub">{{ t('security.intro') }}</p>
      <template v-if="me">
        <ChangePasswordBlock v-if="me.account.hasPassword" />
        <section v-else class="grp" data-testid="security-nopassword">
          <h2>{{ t('security.password.title') }}</h2>
          <p class="info">{{ t('security.password.none') }}</p>
        </section>
        <ChangeEmailBlock v-if="me.account.hasPassword" :current-email="me.account.email" />
        <section v-else class="grp" data-testid="security-email-nopassword">
          <h2>{{ t('security.email.title') }}</h2>
          <p class="info">{{ t('security.email.none') }}</p>
        </section>
        <TwoFactorBlock v-if="needsTwoFactor(me)" />
        <section v-else class="grp" data-testid="security-twofactor-info">
          <h2>{{ t('twoFactor.title') }}</h2>
          <p class="info">{{ t('security.twoFactor.adminsOnly') }}</p>
        </section>
        <section class="grp" data-testid="security-devices">
          <h2>{{ t('devices.title') }}</h2>
          <p class="info">{{ t('security.devices.intro') }} <RouterLink to="/account/devices" data-testid="security-devices-link">{{ t('security.devices.open') }}</RouterLink></p>
        </section>
        <OwnApiTokensBlock />
      </template>
    </main>
  </AppShell>
</template>

<style scoped>
.info { margin: 0; padding: 10px 14px 14px; }
</style>
