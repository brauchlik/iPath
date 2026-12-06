<script setup lang="ts">
import { computed } from 'vue';
import { useI18n } from 'vue-i18n';
import { initials } from '../content/initials';
import { formatDate } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';
import { isSystemAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';
import AppShell from './AppShell.vue';
import FrontPageBlock from './FrontPageBlock.vue';
import NewsList from './NewsList.vue';
import Icon from './Icon.vue';

const { t, locale } = useI18n();
const { me } = useSession();

const firstName = computed(() => me.value?.profile.firstName?.trim() ?? '');
const date = (iso: string) => formatDate(iso, locale.value as Locale);

// REG1: an account that signed up without a community (or that no admin has placed yet) has nothing to wait for but an administrator; a system admin is not such an account (the same rule as the pending filter).
const waitsForAdministrator = computed(() => !!me.value && !isSystemAdmin(me.value) && me.value.memberships.length === 0 && me.value.pendingApplications.length === 0);

// Memberships and pending applications in one list, by name, each with the user's role there. /me has no "member since"
// date, so only applications show one.
type Role = 'Waiting' | 'Member' | 'Admin';
const roleKeys: Record<Role, string> = { Waiting: 'shell.home.waiting', Member: 'shell.home.member', Admin: 'shell.home.admin' };
const communities = computed(() => {
  if (!me.value) return [];
  const pending = new Set(me.value.pendingApplications.map((a) => a.communityId));
  return [
    ...me.value.memberships
      .filter((m) => !pending.has(m.communityId))
      .map((m) => ({ id: m.communityId, name: m.name, role: m.role as Role, appliedOn: null as string | null })),
    ...me.value.pendingApplications.map((a) => ({ id: a.communityId, name: a.name, role: 'Waiting' as Role, appliedOn: a.appliedOn })),
  ].sort((a, b) => a.name.localeCompare(b.name));
});
</script>

<template>
  <AppShell>
    <main v-if="me" class="home">
      <h1 tabindex="-1">{{ firstName ? t('shell.home.welcome', { firstName }) : t('shell.home.welcomeNoName') }}</h1>
      <div class="hgrid">
        <div>
          <div v-for="application in me.pendingApplications" :key="application.communityId" class="status" data-testid="pending">
            <span class="ic" aria-hidden="true">⏳</span>
            <div>
              <b>{{ t('shell.home.pendingTitle', { name: application.name }) }}</b>
              <p>{{ t('shell.home.pendingText') }}</p>
              <p class="when">{{ t('shell.home.pendingSent', { date: date(application.appliedOn) }) }}</p>
            </div>
          </div>
          <div v-if="waitsForAdministrator" class="status" data-testid="waiting-for-administrator">
            <span class="ic" aria-hidden="true">⏳</span>
            <div><p>{{ t('shell.home.waitingForAdmin') }}</p></div>
          </div>
          <div v-if="!me.profile.completeness.complete" class="note" data-testid="profile-incomplete">
            <Icon name="info" size="20" /><span>{{ t('shell.home.profileIncomplete') }}</span>
          </div>
          <FrontPageBlock />
          <p v-if="isSystemAdmin(me)" class="front-tool"><RouterLink class="mini" to="/admin/content/front" data-testid="edit-front"><Icon name="edit" size="16" /> {{ t('news.editFront') }}</RouterLink></p>
          <NewsList :admin="isSystemAdmin(me)" :limit="5" />
        </div>
        <div>
          <section class="side-card" aria-labelledby="communities-heading" data-testid="communities">
            <h2 id="communities-heading" class="sechead">{{ t('shell.home.communities') }}</h2>
            <ul v-if="communities.length > 0">
              <li v-for="community in communities" :key="community.id">
                <!-- A member's row is the way to the groups of that community (My groups, filtered); a pending application has nothing to open yet. -->
                <RouterLink
                  v-if="community.role !== 'Waiting'" class="comm-row" :to="{ path: '/my/groups', query: { community: community.id } }"
                  :data-community="community.id"
                >
                  <span class="dot" aria-hidden="true">{{ initials(community.name) }}</span>
                  <div>
                    <b>{{ community.name }}</b>
                  </div>
                  <span class="pill ok">{{ t(roleKeys[community.role]) }}</span>
                  <Icon name="chevron_right" size="20" class="chev" />
                </RouterLink>
                <div v-else class="comm-row" :data-community="community.id">
                  <span class="dot" aria-hidden="true">{{ initials(community.name) }}</span>
                  <div>
                    <b>{{ community.name }}</b>
                    <small v-if="community.appliedOn">{{ t('shell.home.applied', { date: date(community.appliedOn) }) }}</small>
                  </div>
                  <span class="pill wait">{{ t(roleKeys[community.role]) }}</span>
                </div>
              </li>
            </ul>
            <p v-else>{{ t('shell.home.noCommunities') }}</p>
          </section>
          <section v-if="me.pendingApplications.length > 0" class="side-card" aria-labelledby="meanwhile-heading">
            <h2 id="meanwhile-heading" class="sechead">{{ t('shell.home.meanwhile') }}</h2>
            <p>{{ t('shell.home.meanwhileText') }}</p>
          </section>
        </div>
      </div>
    </main>
  </AppShell>
</template>
