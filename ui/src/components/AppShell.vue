<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { startLocale } from '../i18n';
import { badgeText, badgeTitle } from '../content/badgeCount';
import { useGroups } from '../content/useGroups';
import { useNotifications } from '../notifications/useNotifications';
import { useNewFeedback } from '../feedback/useNewFeedback';
import { adminNav, seesFeedback } from '../session/adminRoles';
import { isDeveloper } from '../session/roles';
import { useSession } from '../session/useSession';
import { useSystemStatus } from '../session/useSystemStatus';
import { adminFoldable, adminSectionOpen, isAdminPath, narrowQuery, phoneQuery, readAdminOpen, readFolded, storeAdminOpen, storeFolded, wideQuery } from './drawerAdmin';
import BrandWordmark from './BrandWordmark.vue';
import EnvLine from './EnvLine.vue';
import FeedbackDialog from './FeedbackDialog.vue';
import Icon from './Icon.vue';
import LanguageSwitcher from './LanguageSwitcher.vue';
import NoticeBox from './NoticeBox.vue';
import NotificationBell from './NotificationBell.vue';
import PersonCardDialog from './PersonCardDialog.vue';

const { t } = useI18n();
const router = useRouter();
const route = useRoute();
const session = useSession();
const me = session.me;
// QROLE1: one list decides the Administration entries (a questionnaire admin sees only Questionnaires).
const adminItems = computed(() => adminNav(me.value));
const { hiddenCount, counts, ensure, forget } = useGroups();
const { unread: bellCounts } = useNotifications();
const { count: newFeedback, refresh: refreshNewFeedback, forget: forgetNewFeedback } = useNewFeedback();
const feedbackOpen = ref(false);
const devOpen = ref(false);
// MANLINK1: the address of the user manual (App:ManualUrl); no address, no menu entry.
const manualUrl = computed(() => useSystemStatus().value.manualUrl ?? null);
const mailpitUrl = import.meta.env.VITE_MAILPIT_URL ?? 'http://127.0.0.1:8025';

const drawerOpen = ref(false);
const drawerButton = ref<HTMLButtonElement | null>(null);
const nav = ref<HTMLElement | null>(null);

watch(
  () => me.value?.account.id,
  (accountId) => {
    if (accountId) {
      void ensure(accountId);
    }

    if (accountId && seesFeedback(me.value)) void refreshNewFeedback();
    else forgetNewFeedback();
  },
  { immediate: true },
);
// UIMOB2: the language chosen in a switcher could not be saved to the account (the browser keeps the choice).
const languageFailed = ref(false);
watch(() => route.fullPath, () => {
  drawerOpen.value = false;
  languageFailed.value = false;
});

// UIMOB2: under 760 px the ADMINISTRATION section folds: closed by default, open on an admin page, the choice kept in the browser. Wider, it is always open and has no toggle.
const storage = () => (typeof localStorage === 'undefined' ? undefined : localStorage);
const media = (query: string) => (typeof window !== 'undefined' && typeof window.matchMedia === 'function' ? window.matchMedia(query) : null);
const narrowMedia = media(narrowQuery);
const phoneMedia = media(phoneQuery);
const wideMedia = media(wideQuery);
const narrow = ref(narrowMedia?.matches ?? false);
const phone = ref(phoneMedia?.matches ?? false);
const onNarrowChange = (event: MediaQueryListEvent) => { narrow.value = event.matches; };
const onPhoneChange = (event: MediaQueryListEvent) => { phone.value = event.matches; };
// NAVRAIL1: over 960 px ☰ folds the sidebar to the icon rail and back (kept in the browser, every page); at 960 px and below it opens the drawer as before.
const wide = ref(wideMedia?.matches ?? true);
const folded = ref(readFolded(storage));
const onWideChange = (event: MediaQueryListEvent) => {
  wide.value = event.matches;
  if (event.matches) drawerOpen.value = false;
};
const navExpanded = computed(() => (wide.value ? !folded.value : drawerOpen.value));
// The heading is a toggle only where the sidebar is the full drawer (not in the icon rail between a phone and 760 px).
const foldable = computed(() => adminFoldable(narrow.value, phone.value, drawerOpen.value));
// The state is the phone's: wide, the section is open whatever it holds (the template).
const adminOpen = ref(adminSectionOpen(true, isAdminPath(route.path), readAdminOpen(storage)));
watch(() => route.path, (path) => {
  if (isAdminPath(path)) adminOpen.value = true;
});
function toggleAdmin() {
  adminOpen.value = !adminOpen.value;
  storeAdminOpen(storage, adminOpen.value);
}

async function toggleNav() {
  if (wide.value) {
    folded.value = !folded.value;
    storeFolded(storage, folded.value);
    return;
  }
  await toggleDrawer();
}

async function toggleDrawer() {
  drawerOpen.value = !drawerOpen.value;
  if (drawerOpen.value) {
    await nextTick();
    nav.value?.querySelector<HTMLElement>('a')?.focus();
  }
}

// UIMOB1: a menu entry that opens a dialog instead of navigating closes the menus first, as a navigation does (the route watch above): neither the account menu nor the side drawer stays open behind the dialog.
function openFeedback() {
  menuOpen.value = false;
  drawerOpen.value = false;
  feedbackOpen.value = true;
}

async function closeDrawer() {
  drawerOpen.value = false;
  await nextTick();
  drawerButton.value?.focus();
}

const menuOpen = ref(false);
const signOutFailed = ref(false);
const meBox = ref<HTMLElement | null>(null);
const avatarButton = ref<HTMLButtonElement | null>(null);

const fullName = computed(() =>
  [me.value?.profile.firstName, me.value?.profile.familyName].filter((n) => n && n.trim()).join(' '),
);
const initials = computed(() => {
  const own = me.value?.profile.initials?.trim();
  if (own) return own.slice(0, 3).toUpperCase();
  const fromNames = [me.value?.profile.firstName, me.value?.profile.familyName]
    .map((n) => n?.trim().charAt(0) ?? '')
    .join('');
  return (fromNames || me.value?.account.userName.charAt(0) || '?').toUpperCase();
});

async function signOut() {
  signOutFailed.value = false;
  if (await session.signOut()) {
    menuOpen.value = false;
    forget();
    forgetNewFeedback();
    // Signed-out pages use the browser's choice again, not the account's language.
    await startLocale();
    await router.push('/');
  } else {
    signOutFailed.value = true;
  }
}

function closeOnOutside(event: MouseEvent) {
  if (menuOpen.value && meBox.value && !meBox.value.contains(event.target as Node)) {
    menuOpen.value = false;
  }
}

async function closeOnEscape(event: KeyboardEvent) {
  if (drawerOpen.value && event.key === 'Escape') {
    // Handled: the page's own Escape (Up, UI P2) must not fire as well.
    event.preventDefault();
    await closeDrawer();
    return;
  }

  if (menuOpen.value && event.key === 'Escape') {
    event.preventDefault();
    menuOpen.value = false;
    await nextTick();
    avatarButton.value?.focus();
  }
}

onMounted(() => {
  document.addEventListener('click', closeOnOutside);
  document.addEventListener('keydown', closeOnEscape);
  narrowMedia?.addEventListener('change', onNarrowChange);
  phoneMedia?.addEventListener('change', onPhoneChange);
  wideMedia?.addEventListener('change', onWideChange);
});
onBeforeUnmount(() => {
  document.removeEventListener('click', closeOnOutside);
  document.removeEventListener('keydown', closeOnEscape);
  narrowMedia?.removeEventListener('change', onNarrowChange);
  phoneMedia?.removeEventListener('change', onPhoneChange);
  wideMedia?.removeEventListener('change', onWideChange);
});
</script>

<template>
  <div v-if="me" class="shell" :class="{ folded: wide && folded }">
    <header class="appbar">
      <button
        ref="drawerButton" type="button" class="ib hamb" :aria-expanded="navExpanded ? 'true' : 'false'"
        aria-controls="shell-nav" :aria-label="t('shell.nav.toggle')" @click="toggleNav"
      >
        <Icon name="menu" />
      </button>
      <RouterLink to="/" class="brand"><BrandWordmark /></RouterLink>
      <nav class="util-nav shell-util" :aria-label="t('common.siteLinks')" data-testid="util-tab">
        <span class="util"><Icon name="language" size="16" /><LanguageSwitcher @failed="languageFailed = true" /></span>
        <RouterLink class="util" to="/about" data-testid="util-about">{{ t('shell.util.about') }}</RouterLink>
        <RouterLink class="util" to="/help" data-testid="util-help">{{ t('shell.util.help') }}</RouterLink>
        <button type="button" class="util utilbtn" data-testid="util-signout" @click="signOut">{{ t('shell.signOut') }}</button>
      </nav>
      <NotificationBell :account-id="me.account.id" />
      <div ref="meBox" class="me">
        <button
          ref="avatarButton" type="button" class="avatar" :aria-expanded="menuOpen" aria-controls="account-menu"
          :aria-label="t('shell.accountMenu')" @click="menuOpen = !menuOpen"
        >
          {{ initials }}
        </button>
        <div v-show="menuOpen" id="account-menu" class="menu">
          <div class="who">
            <b>{{ fullName || me.account.userName }}</b>
            <small>{{ me.account.userName }}</small>
          </div>
          <!-- UIMOB2: the language lives here, reachable from every page on a phone and on the desktop (the drawer has no copy of it). -->
          <div class="mrow langmenu" data-testid="menu-language-row">
            <LanguageSwitcher labelled testid="menu-language" @failed="languageFailed = true" />
          </div>
          <RouterLink class="mitem" to="/profile" @click="menuOpen = false">{{ t('shell.nav.myProfile') }}</RouterLink>
          <RouterLink class="mitem" to="/my/notification-settings" data-testid="menu-notification-settings" @click="menuOpen = false">{{ t('notif.page.title') }}</RouterLink>
          <RouterLink class="mitem" to="/account/security" data-testid="menu-security" @click="menuOpen = false">{{ t('security.menu') }}</RouterLink>
          <RouterLink class="mitem" to="/account/devices" data-testid="menu-devices" @click="menuOpen = false">{{ t('devices.menu') }}</RouterLink>
          <button type="button" class="mitem" data-testid="give-feedback" @click="openFeedback">{{ t('feedback.menu') }}</button>
          <button type="button" class="mitem" @click="signOut">{{ t('shell.signOut') }}</button>
        </div>
      </div>
    </header>
    <NoticeBox :visible="signOutFailed">
      <span>{{ t('common.error.generic') }}</span>
    </NoticeBox>
    <NoticeBox :visible="languageFailed">
      <span data-testid="language-save-failed">{{ t('shell.languageSaveFailed') }}</span>
    </NoticeBox>
    <div class="shell-body" :class="{ drawer: drawerOpen }">
      <nav id="shell-nav" ref="nav" class="side" :aria-label="t('shell.nav.label')" data-testid="sidebar">
        <div class="side-in">
          <RouterLink class="nav" active-class="" exact-active-class="on" to="/" data-testid="nav-home">
            <Icon class="ic" name="home" /><span class="lab">{{ t('shell.nav.home') }}</span>
          </RouterLink>

          <p class="sec" data-testid="nav-heading-me">{{ t('shell.nav.me') }}</p>
          <RouterLink class="nav" active-class="on" to="/my/groups" data-testid="nav-groups">
            <Icon class="ic" name="group" /><span class="lab">{{ t('shell.nav.myGroups') }}</span>
          </RouterLink>
          <RouterLink class="nav" active-class="on" to="/my/new-cases" data-testid="nav-new-cases">
            <Icon class="ic" name="new_releases" /><span class="lab">{{ t('shell.nav.newCases') }}</span>
            <span v-if="counts.newCases > 0" class="n" data-testid="new-cases-count" :title="badgeTitle(counts.newCases)">{{ badgeText(counts.newCases) }}</span>
          </RouterLink>
          <RouterLink class="nav" active-class="on" to="/my/new-comments" data-testid="nav-new-comments">
            <Icon class="ic" name="comment" /><span class="lab">{{ t('shell.nav.newComments') }}</span>
            <span v-if="counts.newComments > 0" class="n" data-testid="new-comments-count" :title="badgeTitle(counts.newComments)">{{ badgeText(counts.newComments) }}</span>
          </RouterLink>
          <RouterLink class="nav" active-class="on" to="/my/cases" data-testid="nav-my-cases">
            <Icon class="ic" name="folder" /><span class="lab">{{ t('shell.nav.myCases') }}</span>
          </RouterLink>
          <RouterLink class="nav" active-class="on" to="/my/tasks" data-testid="nav-my-tasks">
            <Icon class="ic" name="person_add" /><span class="lab">{{ t('shell.tasks.myTasks') }}</span>
            <span v-if="(bellCounts.tasksWaiting ?? 0) > 0" class="n" data-testid="tasks-waiting-count" :title="badgeTitle(bellCounts.tasksWaiting ?? 0)">{{ badgeText(bellCounts.tasksWaiting ?? 0) }}</span>
          </RouterLink>
          <RouterLink class="nav" active-class="on" to="/drafts" :title="t('shell.nav.draftsTip')" :aria-describedby="hiddenCount > 0 ? 'drafts-desc' : undefined" data-testid="nav-drafts">
            <Icon class="ic" name="edit_note" /><span class="lab">{{ t('shell.nav.drafts') }}</span>
            <span v-if="hiddenCount > 0" class="n quiet" aria-hidden="true" data-testid="drafts-count">{{ badgeText(hiddenCount) }}</span>
          </RouterLink>
          <span v-if="hiddenCount > 0" id="drafts-desc" class="sr-only">{{ hiddenCount }} {{ t('shell.nav.draftsCount') }}</span>
          <RouterLink class="nav" active-class="on" to="/profile" data-testid="nav-profile">
            <Icon class="ic" name="person" /><span class="lab">{{ t('shell.nav.myProfile') }}</span>
          </RouterLink>
          <!-- MANLINK1: the user manual, when the installation has set its address (App:ManualUrl); it opens in a new tab. -->
          <a
            v-if="manualUrl" class="nav" :href="manualUrl" target="_blank" rel="noopener" :title="t('shell.nav.manualTip')"
            data-testid="nav-manual"
          >
            <Icon class="ic" name="description" /><span class="lab">{{ t('shell.nav.manual') }}</span>
          </a>

          <template v-if="adminItems.length > 0">
            <button
              v-if="foldable" type="button" class="sec admhead" :aria-expanded="adminOpen" aria-controls="drawer-admin"
              data-testid="nav-heading-admin" @click="toggleAdmin"
            >
              {{ t('admin.title') }}
              <span class="admtail">
                <!-- The unread-feedback count, shown here while the section is folded, so an admin on a phone still gets the signal. -->
                <span v-if="!adminOpen && seesFeedback(me) && newFeedback > 0" class="n" data-testid="new-feedback-folded" :title="badgeTitle(newFeedback)">{{ badgeText(newFeedback) }}</span>
                <Icon :name="adminOpen ? 'expand_more' : 'chevron_right'" size="16" />
              </span>
            </button>
            <p v-else class="sec adm" data-testid="nav-heading-admin">{{ t('admin.title') }}</p>
            <div id="drawer-admin" class="adm-group" :class="{ closed: foldable && !adminOpen }">
              <RouterLink v-if="adminItems.includes('users')" class="nav adm" active-class="on" to="/admin/users" data-testid="nav-admin-users">
                <Icon class="ic" name="person" /><span class="lab">{{ t('admin.users') }}</span>
              </RouterLink>
              <RouterLink v-if="adminItems.includes('groups')" class="nav adm" active-class="on" to="/admin/groups" data-testid="nav-admin-groups">
                <Icon class="ic" name="group" /><span class="lab">{{ t('admin.groups') }}</span>
              </RouterLink>
              <RouterLink v-if="adminItems.includes('communities')" class="nav adm" active-class="on" to="/admin/communities" data-testid="nav-admin-communities">
                <Icon class="ic" name="corporate_fare" /><span class="lab">{{ t('admin.communities') }}</span>
              </RouterLink>
              <RouterLink v-if="adminItems.includes('questionnaires')" class="nav adm" active-class="on" to="/admin/questionnaires" data-testid="nav-admin-questionnaires">
                <Icon class="ic" name="quiz" /><span class="lab">{{ t('admin.questionnaires') }}</span>
              </RouterLink>
              <RouterLink v-if="adminItems.includes('content')" class="nav adm" active-class="on" to="/admin/content" data-testid="nav-admin-content">
                <Icon class="ic" name="newspaper" /><span class="lab">{{ t('content.title') }}</span>
              </RouterLink>
              <RouterLink v-if="adminItems.includes('email')" class="nav adm" active-class="on" to="/admin/email" data-testid="nav-admin-email">
                <Icon class="ic" name="mail" /><span class="lab">{{ t('admin.email.title') }}</span>
              </RouterLink>
              <RouterLink v-if="adminItems.includes('system')" class="nav adm" active-class="on" to="/admin/system" data-testid="nav-admin-system">
                <Icon class="ic" name="settings" /><span class="lab">{{ t('admin.system.title') }}</span>
              </RouterLink>
              <RouterLink v-if="adminItems.includes('feedback')" class="nav adm" active-class="on" to="/admin/feedback" data-testid="nav-admin-feedback">
                <Icon class="ic" name="lightbulb" /><span class="lab">{{ t('feedback.nav') }}</span>
                <span v-if="newFeedback > 0" class="n" data-testid="new-feedback-count" :title="badgeTitle(newFeedback)">{{ badgeText(newFeedback) }}</span>
              </RouterLink>
            </div>
          </template>

          <template v-if="isDeveloper(me)">
            <button type="button" class="sec devhead" :aria-expanded="devOpen" data-testid="nav-heading-dev" @click="devOpen = !devOpen">
              {{ t('shell.nav.developers') }} <Icon :name="devOpen ? 'expand_more' : 'chevron_right'" size="16" />
            </button>
            <template v-if="devOpen">
              <RouterLink class="nav" active-class="on" to="/dev" data-testid="nav-dev">
                <Icon class="ic" name="build" /><span class="lab">{{ t('shell.devTools') }}</span>
              </RouterLink>
              <RouterLink class="nav" active-class="on" to="/dev/errors" data-testid="nav-dev-errors">
                <Icon class="ic" name="list" /><span class="lab">{{ t('shell.nav.errors') }}</span>
              </RouterLink>
              <a class="nav" :href="mailpitUrl" target="_blank" rel="noopener" data-testid="nav-mailbox">
                <Icon class="ic" name="mail" /><span class="lab">{{ t('shell.nav.mailbox') }}</span>
              </a>
              <a class="nav" href="/openapi/v1.json" target="_blank" rel="noopener" data-testid="nav-api">
                <Icon class="ic" name="data_object" /><span class="lab">{{ t('shell.nav.api') }}</span>
              </a>
            </template>
          </template>

          <!-- MOBILE-UI3: under 760 px the header's util links are hidden; the drawer carries them (the sign-out is in the account menu). -->
          <div class="side-util" data-testid="drawer-util">
            <RouterLink class="nav" active-class="on" to="/about" data-testid="drawer-about">
              <Icon class="ic" name="info" /><span class="lab">{{ t('shell.util.about') }}</span>
            </RouterLink>
            <RouterLink class="nav" active-class="on" to="/help" data-testid="drawer-help">
              <Icon class="ic" name="newspaper" /><span class="lab">{{ t('shell.util.help') }}</span>
            </RouterLink>
          </div>
          <!-- UIMOB3 (R36): the environment and version line at the end of the open sidebar (always open on a wide page, open while the drawer is open elsewhere); it scrolls with the drawer. The page's own line is hidden meanwhile (styles/main.css), so one screen never shows it twice. -->
          <div class="side-env" data-testid="side-env"><EnvLine /></div>
        </div>
      </nav>
      <div v-if="drawerOpen" class="scrim" aria-hidden="true" @click="closeDrawer" />
      <div class="shell-content">
        <div class="shell-page"><slot /></div>
        <!-- ENV1: the installation's name and version, one small muted line at the very bottom of every signed-in page: after a short page at the bottom edge of the window, after a long one at the end of the content (R33; in the flow, never fixed). -->
        <div class="shell-env" data-testid="shell-env"><EnvLine /></div>
      </div>
    </div>
    <PersonCardDialog />
    <FeedbackDialog v-if="feedbackOpen" :user-id="me.account.id" :name="fullName || me.account.userName" @close="feedbackOpen = false" />
  </div>
</template>
