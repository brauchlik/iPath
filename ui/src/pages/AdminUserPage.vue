<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { changeUserEmail, changeUserName, getUser, sendPasswordReset, setUserRole, userCommand, type UserDetail } from '../api/admin';
import { ensureTwoFactor } from '../account/stepUp';
import type { ApiFailure } from '../api/http';
import AdminDetailPage from '../admin/AdminDetailPage.vue';
import AdminDetailTabs from '../admin/AdminDetailTabs.vue';
import AdminSetPassword from '../admin/AdminSetPassword.vue';
import MembershipGrid from '../admin/MembershipGrid.vue';
import QuickAddCommunities from '../admin/QuickAddCommunities.vue';
import NotBuilt from '../admin/NotBuilt.vue';
import SwitchControl from '../admin/SwitchControl.vue';
import { failText } from '../admin/failText';
import { formatDateTime } from '../i18n/formatDate';
import { useSession } from '../session/useSession';
import type { Locale } from '../i18n/locale';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import ProfilePanel from '../components/ProfilePanel.vue';
import Icon from '../components/Icon.vue';

// One page for one user, after the Blazor admin (UserProfileAdmin): Account, Profile (the shared ProfilePanel), then the memberships.
const { t, locale } = useI18n();
const me = useSession().me;
const route = useRoute();
const router = useRouter();
const userId = String(route.params.id);
const status = ref<'loading' | 'ready' | 'notFound'>('loading');
const detail = ref<UserDetail | null>(null);
const message = ref('');
const bad = ref(false);
const confirming = ref<'lock' | 'ban' | null>(null);
const editing = ref<'userName' | 'email' | null>(null);
const draft = ref('');
const user = computed(() => detail.value?.user);
// EMAIL3: an admin's own address is not changed here (the server refuses it); it goes through the Security page.
const isOwnAccount = computed(() => me.value?.account.id.toLowerCase() === userId.toLowerCase());
// The tab is in the address (/admin/users/{id}/{tab}), as the Blazor page has {panel}; the default is the first.
const tabs = computed(() => [
  { key: 'account', label: t('admin.user.tab.accountProfile') },
  { key: 'communities', label: t('admin.user.tab.communities') },
  { key: 'groups', label: t('admin.user.tab.groups') },
  { key: 'notifications', label: t('admin.user.tab.notifications') },
]);
const activeTab = computed(() => String(route.params.tab ?? 'account'));
const goTab = (key: string) => router.push(`/admin/users/${userId}/${key}`);
const fullName = computed(() => [user.value?.firstName, user.value?.familyName].filter(Boolean).join(' '));
const date = (value: string | null) => (value ? new Date(value).toLocaleDateString() : '-');
// The latest SignedIn audit entry; none means it is not recorded (older sign-ins are not in the log), not that the user never signed in.
const lastSignIn = computed(() => (detail.value?.lastSignInOn ? formatDateTime(detail.value.lastSignInOn, locale.value as Locale) : t('admin.user.notRecorded')));

async function load() {
  const result = await getUser(userId);
  if (!result.ok) {
    status.value = 'notFound';
    return;
  }

  detail.value = result.data;
  status.value = 'ready';
}

function done(ok: boolean, text: string) {
  bad.value = !ok;
  message.value = text;
}

async function run(action: () => Promise<{ ok: true } | ApiFailure>, success: string) {
  const result = await action();
  if (result.ok) {
    done(true, success);
    await load();
  } else {
    done(false, failText(t, result));
  }
}

const toggle = (action: 'lock' | 'unlock' | 'ban' | 'unban') => run(() => userCommand(userId, action), t('admin.done'));

async function confirmed() {
  const action = confirming.value;
  confirming.value = null;
  if (action) await toggle(action);
}

function edit(field: 'userName' | 'email') {
  if (editing.value === field) {
    const value = draft.value.trim();
    const call = field === 'userName' ? () => changeUserName(userId, value) : () => changeUserEmail(userId, value);
    editing.value = null;
    void run(call, field === 'userName' ? t('admin.done') : t('admin.user.emailChanged'));
    return;
  }

  editing.value = field;
  draft.value = field === 'userName' ? user.value!.userName : user.value!.email;
}

const hasRole = (role: string) => user.value?.roles.includes(role) ?? false;
// ADMIN2FA2: granting or revoking Admin is a sensitive function: the 2FA check comes first, the call is not made without it.
async function toggleRole(role: string) {
  if (role === 'Admin' && !(await ensureTwoFactor())) return;
  await run(() => setUserRole(userId, role, !hasRole(role)), t('admin.done'));
}

onMounted(load);
</script>

<template>
  <AdminDetailPage :status="status" desktop-only>
    <template v-if="user && detail">
      <div class="gcrumb"><RouterLink to="/admin/users">{{ t('admin.users') }}</RouterLink> › <span data-testid="admin-user-title">{{ fullName || user.userName }}</span></div>
      <p v-if="message" class="adminmsg" :class="{ bad }" role="status" data-testid="admin-message">{{ message }}</p>

      <AdminDetailTabs :tabs="tabs" :active="activeTab" :wide="['account', 'communities', 'groups']" testid="admin-user" @change="goTab">
        <template #tab-account>
          <section class="grp" data-testid="group-account">
            <h2>{{ t('admin.user.account') }} <span>{{ t('admin.user.importedTaken', { imported: date(detail.importedOn), taken: date(detail.takenOverOn) }) }}</span></h2>
            <div class="g2">
              <div>
                <div class="cols2">
                  <div class="fld2">
                    <label for="au-name">{{ t('admin.user.userName') }}</label>
                    <div class="row">
                      <input id="au-name" :value="editing === 'userName' ? draft : user.userName" :disabled="editing !== 'userName'" @input="draft = ($event.target as HTMLInputElement).value">
                      <button type="button" class="ib2" :title="t(editing === 'userName' ? 'common.save' : 'admin.user.edit')" data-testid="edit-userName" @click="edit('userName')"><Icon :name="editing === 'userName' ? 'check' : 'edit'" size="18" /></button>
                      <button v-if="editing === 'userName'" type="button" class="ib2" :title="t('common.cancel')" @click="editing = null"><Icon name="close" size="18" /></button>
                    </div>
                  </div>
                  <div class="fld2">
                    <label for="au-email">{{ t('admin.user.email') }}</label>
                    <div class="row">
                      <input id="au-email" type="email" :value="editing === 'email' ? draft : user.email" :disabled="editing !== 'email'" @input="draft = ($event.target as HTMLInputElement).value">
                      <button v-if="!isOwnAccount" type="button" class="ib2" :title="t(editing === 'email' ? 'common.save' : 'admin.user.edit')" data-testid="edit-email" @click="edit('email')"><Icon :name="editing === 'email' ? 'check' : 'edit'" size="18" /></button>
                      <button v-if="editing === 'email'" type="button" class="ib2" :title="t('common.cancel')" @click="editing = null"><Icon name="close" size="18" /></button>
                    </div>
                    <p v-if="isOwnAccount" class="sub" data-testid="own-email-hint">{{ t('admin.user.ownEmail') }} <RouterLink :to="{ path: '/account/security', hash: '#change-email' }">{{ t('security.title') }}</RouterLink></p>
                  </div>
                </div>
                <div class="fld2">
                  <label>{{ t('admin.user.status') }}</label>
                  <div class="row statusrow">
                    <span class="bd" :class="user.status === 'Banned' ? 'ban' : user.lockedByAdmin ? 'lock' : 'ok'" data-testid="user-status">
                      {{ user.status === 'Banned' ? t('admin.user.banned') : user.lockedByAdmin ? t('admin.user.locked') : t('admin.user.active') }}
                    </span>
                    <span v-if="user.emailConfirmed" class="bd imp">{{ t('admin.user.confirmed') }}</span>
                    <span v-else class="bd lock">{{ t('admin.user.unconfirmed') }}</span>
                    <span v-if="user.pendingRegistration" class="bd lock" data-testid="user-pending-registration">{{ t('admin.user.pendingRegistration') }}</span>
                    <QuickAddCommunities v-if="user.pendingRegistration" :user-id="userId" :member-of="detail.memberships" @result="done" @added="load" />
                    <span class="sub" data-testid="user-last-sign-in">{{ t('admin.user.lastSignIn') }}: {{ lastSignIn }}</span>
                  </div>
                  <p v-if="detail.banReason" class="sub">{{ t('admin.user.banReason') }}: {{ detail.banReason }}</p>
                </div>
                <AdminSetPassword :user-id="userId" :name="fullName || user.userName" :target="user" @result="done">
                  <button v-if="!user.lockedByAdmin" type="button" class="abtn adm" data-testid="user-lock" @click="confirming = 'lock'">{{ t('admin.user.lock') }}</button>
                  <button v-else type="button" class="abtn adm" data-testid="user-unlock" @click="toggle('unlock')">{{ t('admin.user.unlock') }}</button>
                  <button v-if="user.status !== 'Banned'" type="button" class="abtn adm" data-testid="user-ban" @click="confirming = 'ban'">{{ t('admin.user.ban') }}</button>
                  <button v-else type="button" class="abtn adm" data-testid="user-unban" @click="toggle('unban')">{{ t('admin.user.unban') }}</button>
                  <button type="button" class="abtn adm" data-testid="user-reset" @click="run(() => sendPasswordReset(user!.email), t('admin.user.resetSent'))">{{ t('admin.user.sendReset') }}</button>
                </AdminSetPassword>
              </div>
              <div class="roles">
                <span>{{ t('admin.user.roles') }}</span>
                <label class="rrow">Admin <SwitchControl :model-value="hasRole('Admin')" label="Admin" testid="role-Admin" @update:model-value="toggleRole('Admin')" /></label>
                <label class="rrow">Developer <SwitchControl :model-value="hasRole('Developer')" label="Developer" testid="role-Developer" @update:model-value="toggleRole('Developer')" /></label>
                <label class="rrow">{{ t('admin.user.role.questionnaireAdmin') }} <SwitchControl :model-value="hasRole('QuestionnaireAdmin')" :label="t('admin.user.role.questionnaireAdmin')" testid="role-QuestionnaireAdmin" @update:model-value="toggleRole('QuestionnaireAdmin')" /></label>
                <label class="rrow">User <SwitchControl :model-value="true" locked label="User" /></label>
              </div>
            </div>
          </section>

          <section class="grp" data-testid="group-profile">
            <h2>{{ t('admin.user.profile') }} <span>{{ t('admin.user.profileHint') }}</span></h2>
            <ProfilePanel :user-id="userId" @saved="load" />
          </section>
        </template>
        <template #tab-communities="{ active }">
          <MembershipGrid v-if="active" view="userCommunities" :owner-id="userId" testid="user-communities" @saved="load" />
        </template>
        <template #tab-groups="{ active }">
          <MembershipGrid v-if="active" view="userGroups" :owner-id="userId" testid="user-groups" @saved="load" />
        </template>
        <template #tab-notifications><NotBuilt /></template>
      </AdminDetailTabs>

      <ConfirmDialog
        v-if="confirming" :title="t(confirming === 'lock' ? 'admin.user.lock' : 'admin.user.ban')"
        :message="t('admin.user.confirm', { name: user.userName })" :confirm-label="t('admin.confirm')" @confirm="confirmed" @cancel="confirming = null"
      />
    </template>
  </AdminDetailPage>
</template>
