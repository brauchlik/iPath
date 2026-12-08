<script setup lang="ts">
import { useI18n } from 'vue-i18n';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import ChangeEmailBlock from '../components/ChangeEmailBlock.vue';
import ChangePasswordBlock from '../components/ChangePasswordBlock.vue';
import OwnApiTokensBlock from '../components/OwnApiTokensBlock.vue';
import TwoFactorBlock from '../components/TwoFactorBlock.vue';

// ACCT1: "Security": the person's own sign-in settings in one place. Change password, (EMAIL3) change email address, two-factor authentication (system admins; the block moved here from
// the profile), the link to "My devices" and the list of the tokens that act as the person. Every call is the server's to judge.
const { t } = useI18n();
const me = useSession().me;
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
        <TwoFactorBlock v-if="me.account.roles.includes('Admin')" />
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
