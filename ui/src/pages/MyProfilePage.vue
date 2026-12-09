<script setup lang="ts">
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useSession } from '../session/useSession';
import AppShell from '../components/AppShell.vue';
import NotificationFilterBlock from '../components/NotificationFilterBlock.vue';
import ProfilePanel from '../components/ProfilePanel.vue';

// "My profile" (two-factor authentication and the password are on the Security page, ACCT1): the same ProfilePanel as the admin user page, for the signed-in account. User name and email are the admin's to change.
const { t } = useI18n();
const me = useSession().me;
// NOTIF1: the notification block saves inside the profile's JSON; the profile form takes the new version token.
const version = ref<string | undefined>(undefined);
</script>

<template>
  <AppShell>
    <main class="page-wide">
      <h1 tabindex="-1">{{ t('shell.nav.myProfile') }}</h1>
      <p v-if="me" class="sub ids" data-testid="profile-ids">
        <span class="id"><span class="lbl">{{ t('account.register.userName') }}:</span> {{ me.account.userName }}</span>
        <span class="id"><span class="lbl">{{ t('account.register.email') }}:</span> {{ me.account.email }}
          <RouterLink :to="{ path: '/account/security', hash: '#change-email' }" data-testid="profile-email-change" :title="t('security.email.title')">{{ t('profile.changeEmail') }}</RouterLink></span>
      </p>
      <p class="sub">{{ t('profile.intro') }}</p>
      <section v-if="me" class="grp">
        <ProfilePanel :user-id="me.account.id" :version="version" />
      </section>
      <NotificationFilterBlock v-if="me" @version-changed="(v: string) => (version = v)" />
      <p v-if="me" class="sub" data-testid="profile-security-link">
        {{ t('profile.securityHint') }} <RouterLink to="/account/security">{{ t('security.title') }}</RouterLink>
      </p>
    </main>
  </AppShell>
</template>

<style scoped>
.ids { display: flex; flex-wrap: wrap; gap: 2px 18px; }
.id { overflow-wrap: anywhere; }
.lbl { color: var(--text-3); }
</style>
