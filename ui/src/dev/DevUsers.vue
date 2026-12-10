<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ApiResult } from '../api/http';
import { grantRole, lockUser, revokeRole, searchUsers, unlockUser, type UserListItem } from '../api/dev';
import { useSession } from '../session/useSession';
import { devErrorKey } from './devErrors';

const pageSize = 20;
const { t } = useI18n();
const session = useSession();

const text = ref('');
const searched = ref('');
const page = ref(1);
const total = ref(0);
const users = ref<UserListItem[]>([]);
const loading = ref(false);
const busy = ref(false);
const refusal = ref('');
const done = ref('');
const pages = computed(() => Math.max(1, Math.ceil(total.value / pageSize)));

// Listed literally so the key check sees them.
const statusKeys: Record<UserListItem['status'], string> = {
  Active: 'dev.users.state.Active',
  Disabled: 'dev.users.state.Disabled',
  Banned: 'dev.users.state.Banned',
};

async function load(nextPage: number) {
  loading.value = true;
  refusal.value = '';
  const result = await searchUsers(searched.value, nextPage, pageSize);
  loading.value = false;
  if (!result.ok) {
    refusal.value = devErrorKey(result, 'admin');
    return;
  }

  page.value = result.data.page;
  total.value = result.data.totalCount;
  users.value = result.data.items;
}

async function search() {
  done.value = '';
  searched.value = text.value.trim();
  await load(1);
}

// Each command answers 204; the list is read again so the table shows the server's state, not a guess.
async function act(user: UserListItem, actionKey: string, call: () => Promise<ApiResult<void>>) {
  busy.value = true;
  done.value = '';
  refusal.value = '';
  const result = await call();
  busy.value = false;
  if (!result.ok) {
    refusal.value = devErrorKey(result, 'admin');
    return;
  }

  done.value = t('dev.users.done', { action: t(actionKey), user: user.userName });
  if (user.id === session.me.value?.account.id) {
    await session.refresh();
  }
  await load(page.value);
}

const has = (user: UserListItem, role: string) => user.roles.includes(role);

onMounted(() => load(1));
</script>

<template>
  <section aria-labelledby="dev-users" data-testid="dev-users">
    <h2 id="dev-users">{{ t('dev.users.title') }}</h2>
    <form class="tools" @submit.prevent="search">
      <label for="dev-user-search">{{ t('dev.users.search') }}</label>
      <input id="dev-user-search" v-model="text" class="inp" type="search">
      <button type="submit" class="sbtn" :disabled="loading">{{ t('dev.users.searchButton') }}</button>
    </form>
    <p v-if="refusal" class="note bad" role="alert">{{ t(refusal) }}</p>
    <p v-if="done" class="note ok" role="status">{{ done }}</p>
    <p v-if="loading && users.length === 0">{{ t('common.loading') }}</p>
    <p v-else-if="users.length === 0 && !refusal">{{ t('dev.users.empty') }}</p>
    <template v-if="users.length > 0">
      <table class="devtable">
        <thead>
          <tr>
            <th>{{ t('dev.users.userName') }}</th>
            <th>{{ t('dev.users.name') }}</th>
            <th>{{ t('dev.users.email') }}</th>
            <th>{{ t('dev.users.status') }}</th>
            <th>{{ t('dev.users.confirmed') }}</th>
            <th>{{ t('dev.users.locked') }}</th>
            <th>{{ t('dev.users.roles') }}</th>
            <th>{{ t('dev.users.actions') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="user in users" :key="user.id" :data-user="user.userName">
            <td>{{ user.userName }}</td>
            <td>{{ [user.firstName, user.familyName].filter(Boolean).join(' ') }}</td>
            <td>{{ user.email }}</td>
            <td>{{ t(statusKeys[user.status] ?? 'common.error.generic') }}</td>
            <td>{{ user.emailConfirmed ? t('dev.yes') : t('dev.no') }}</td>
            <td>{{ user.lockedByAdmin ? t('dev.yes') : t('dev.no') }}</td>
            <td>{{ user.roles.join(', ') }}</td>
            <td>
              <button
                v-if="has(user, 'Admin')" type="button" class="sbtn sm" :disabled="busy"
                :aria-label="t('dev.actionFor', { action: t('dev.users.takeAdmin'), user: user.userName })"
                @click="act(user, 'dev.users.takeAdmin', () => revokeRole(user.id, 'Admin'))"
              >
                {{ t('dev.users.takeAdmin') }}
              </button>
              <button
                v-else type="button" class="sbtn sm" :disabled="busy"
                :aria-label="t('dev.actionFor', { action: t('dev.users.giveAdmin'), user: user.userName })"
                @click="act(user, 'dev.users.giveAdmin', () => grantRole(user.id, 'Admin'))"
              >
                {{ t('dev.users.giveAdmin') }}
              </button>
              <button
                v-if="has(user, 'Developer')" type="button" class="sbtn sm" :disabled="busy"
                :aria-label="t('dev.actionFor', { action: t('dev.users.takeDeveloper'), user: user.userName })"
                @click="act(user, 'dev.users.takeDeveloper', () => revokeRole(user.id, 'Developer'))"
              >
                {{ t('dev.users.takeDeveloper') }}
              </button>
              <button
                v-else type="button" class="sbtn sm" :disabled="busy"
                :aria-label="t('dev.actionFor', { action: t('dev.users.giveDeveloper'), user: user.userName })"
                @click="act(user, 'dev.users.giveDeveloper', () => grantRole(user.id, 'Developer'))"
              >
                {{ t('dev.users.giveDeveloper') }}
              </button>
              <button
                v-if="user.lockedByAdmin" type="button" class="sbtn sm" :disabled="busy"
                :aria-label="t('dev.actionFor', { action: t('dev.users.unlock'), user: user.userName })"
                @click="act(user, 'dev.users.unlock', () => unlockUser(user.id))"
              >
                {{ t('dev.users.unlock') }}
              </button>
              <button
                v-else type="button" class="sbtn sm" :disabled="busy"
                :aria-label="t('dev.actionFor', { action: t('dev.users.lock'), user: user.userName })"
                @click="act(user, 'dev.users.lock', () => lockUser(user.id))"
              >
                {{ t('dev.users.lock') }}
              </button>
            </td>
          </tr>
        </tbody>
      </table>
      <div class="tools">
        <button type="button" class="sbtn" :disabled="loading || page <= 1" @click="load(page - 1)">{{ t('dev.paging.previous') }}</button>
        <span>{{ t('dev.paging.summary', { page, pages, total }) }}</span>
        <button type="button" class="sbtn" :disabled="loading || page >= pages" @click="load(page + 1)">{{ t('dev.paging.next') }}</button>
      </div>
    </template>
  </section>
</template>
