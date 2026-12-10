<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import type { ApiResult } from '../api/http';
import {
  createGroup,
  getCommunity,
  getGroup,
  getMyGroups,
  getSettings,
  searchUsers,
  type GroupDetails,
  type GroupListItem,
  type MembershipMode,
  type UserListItem,
} from '../api/dev';
import { saveGroupMembers } from '../api/memberships';
import { ipathUserKey } from '../content/personCard';
import { devErrorKey } from './devErrors';

// Groups of the default community on the P1a API: create one, then manage its members (Own only) and moderators through the
// Save of the member grid (one row, the state loaded as expected). Every change is read back from the server; a refusal shows the
// server's reason in our words.
const { t } = useI18n();
const nameOf = (person: { userName: string | null }) => person.userName ?? t(ipathUserKey);

const community = ref<{ id: string; name: string } | null>(null);
const noDefault = ref(false);
const groups = ref<GroupListItem[]>([]);
const selectedId = ref('');
const group = ref<GroupDetails | null>(null);
const name = ref('');
const mode = ref<MembershipMode>('Own');
const userText = ref('');
const found = ref<UserListItem[]>([]);
const busy = ref(false);
const refusal = ref('');
const done = ref('');

// Listed literally so the key check sees them.
const modeKeys: Record<MembershipMode, string> = {
  Own: 'dev.groups.mode.Own',
  Inherit: 'dev.groups.mode.Inherit',
};
const modes = Object.keys(modeKeys) as MembershipMode[];
const inCommunity = computed(() => groups.value.filter((g) => g.communityId === community.value?.id));

function refuse(result: { ok: false; status: number; code: string | null }) {
  refusal.value = devErrorKey(result, 'admin');
}

async function loadCommunity() {
  const settings = await getSettings();
  if (!settings.ok) {
    refuse(settings);
    return;
  }

  if (!settings.data.defaultCommunityId) {
    noDefault.value = true;
    return;
  }

  const result = await getCommunity(settings.data.defaultCommunityId);
  if (result.ok) {
    community.value = result.data;
  } else {
    refuse(result);
  }
}

async function loadGroups() {
  const result = await getMyGroups();
  if (result.ok) {
    groups.value = result.data;
  } else {
    refuse(result);
  }
}

async function select(id: string) {
  selectedId.value = id;
  found.value = [];
  if (!id) {
    group.value = null;
    return;
  }

  const result = await getGroup(id);
  if (result.ok) {
    group.value = result.data;
  } else {
    group.value = null;
    refuse(result);
  }
}

async function create() {
  if (!community.value) {
    return;
  }

  busy.value = true;
  refusal.value = '';
  done.value = '';
  const result = await createGroup(community.value.id, name.value.trim(), mode.value);
  busy.value = false;
  if (!result.ok) {
    refuse(result);
    return;
  }

  done.value = t('dev.groups.created', { name: result.data.name });
  name.value = '';
  await loadGroups();
  await select(result.data.id);
}

async function findUsers() {
  refusal.value = '';
  const result = await searchUsers(userText.value.trim(), 1, 10);
  if (result.ok) {
    found.value = result.data.items;
  } else {
    refuse(result);
  }
}

const setRole = (userId: string, role: string, expectedRole: string | null) =>
  saveGroupMembers(group.value!.id, [{ userId, role, consultant: false, expectedRole, expectedConsultant: false }]);

// What the page loaded for this person: a moderator's row is a Moderator row even though the person is also listed as a member.
const loadedRole = (userId: string) => {
  if (group.value?.moderators.some((m) => m.userId === userId)) {
    return 'Moderator';
  }

  return group.value?.members?.some((m) => m.userId === userId) ? 'Member' : null;
};

async function act(actionKey: string, userName: string, call: () => Promise<ApiResult<unknown>>) {
  busy.value = true;
  refusal.value = '';
  done.value = '';
  const result = await call();
  busy.value = false;
  if (!result.ok) {
    refuse(result);
    return;
  }

  done.value = t('dev.groups.done', { action: t(actionKey), user: userName });
  await select(selectedId.value);
}

onMounted(async () => {
  await Promise.all([loadCommunity(), loadGroups()]);
});
</script>

<template>
  <section aria-labelledby="dev-groups" data-testid="dev-groups">
    <h2 id="dev-groups">{{ t('dev.groups.title') }}</h2>
    <p v-if="community">{{ t('dev.groups.community', { name: community.name }) }}</p>
    <p v-if="noDefault">{{ t('dev.groups.noDefault') }}</p>
    <p v-if="refusal" class="note bad" role="alert">{{ t(refusal) }}</p>
    <p v-if="done" class="note ok" role="status">{{ done }}</p>
    <form v-if="community" class="tools" @submit.prevent="create">
      <label for="dev-group-name">{{ t('dev.groups.name') }}</label>
      <input id="dev-group-name" v-model="name" class="inp" type="text">
      <label for="dev-group-mode">{{ t('dev.groups.modeLabel') }}</label>
      <select id="dev-group-mode" v-model="mode" class="inp">
        <option v-for="value in modes" :key="value" :value="value">{{ t(modeKeys[value]) }}</option>
      </select>
      <button type="submit" class="sbtn" :disabled="busy">{{ t('dev.groups.create') }}</button>
    </form>
    <p v-if="community && inCommunity.length === 0">{{ t('dev.groups.empty') }}</p>
    <div v-if="inCommunity.length > 0" class="tools">
      <label for="dev-group-select">{{ t('dev.groups.select') }}</label>
      <select id="dev-group-select" class="inp" :value="selectedId" @change="select(($event.target as HTMLSelectElement).value)">
        <option value="" />
        <option v-for="item in inCommunity" :key="item.id" :value="item.id">{{ item.name }} ({{ t(modeKeys[item.membershipMode]) }})</option>
      </select>
    </div>
    <div v-if="group" data-testid="dev-group">
      <h3>{{ group.name }}</h3>
      <h4>{{ t('dev.groups.moderators') }}</h4>
      <p v-if="group.moderators.length === 0">{{ t('dev.groups.none') }}</p>
      <ul v-else data-testid="dev-group-moderators">
        <li v-for="person in group.moderators" :key="person.userId">
          {{ nameOf(person) }}
          <button
            type="button" class="sbtn sm" :disabled="busy"
            :aria-label="t('dev.actionFor', { action: t('dev.groups.unassign'), user: nameOf(person) })"
            @click="act('dev.groups.unassign', nameOf(person), () => setRole(person.userId, group!.members === null ? 'None' : 'Member', 'Moderator'))"
          >
            {{ t('dev.groups.unassign') }}
          </button>
        </li>
      </ul>
      <h4>{{ t('dev.groups.members') }}</h4>
      <p v-if="group.members === null">{{ t('dev.groups.membersInherited') }}</p>
      <p v-else-if="group.members.length === 0">{{ t('dev.groups.none') }}</p>
      <ul v-else data-testid="dev-group-members">
        <li v-for="person in group.members" :key="person.userId">
          {{ nameOf(person) }}
          <button
            type="button" class="sbtn sm" :disabled="busy"
            :aria-label="t('dev.actionFor', { action: t('dev.groups.remove'), user: nameOf(person) })"
            @click="act('dev.groups.remove', nameOf(person), () => setRole(person.userId, 'None', loadedRole(person.userId)))"
          >
            {{ t('dev.groups.remove') }}
          </button>
        </li>
      </ul>
      <form class="tools" @submit.prevent="findUsers">
        <label for="dev-group-user">{{ t('dev.groups.findUser') }}</label>
        <input id="dev-group-user" v-model="userText" class="inp" type="search">
        <button type="submit" class="sbtn" :disabled="busy">{{ t('dev.users.searchButton') }}</button>
      </form>
      <ul v-if="found.length > 0" data-testid="dev-group-found">
        <li v-for="user in found" :key="user.id" :data-user="user.userName">
          {{ user.userName }}
          <button
            v-if="group.members !== null" type="button" class="sbtn sm" :disabled="busy"
            :aria-label="t('dev.actionFor', { action: t('dev.groups.addMember'), user: user.userName })"
            @click="act('dev.groups.addMember', user.userName, () => setRole(user.id, 'Member', null))"
          >
            {{ t('dev.groups.addMember') }}
          </button>
          <button
            type="button" class="sbtn sm" :disabled="busy"
            :aria-label="t('dev.actionFor', { action: t('dev.groups.makeModerator'), user: user.userName })"
            @click="act('dev.groups.makeModerator', user.userName, () => setRole(user.id, 'Moderator', loadedRole(user.id)))"
          >
            {{ t('dev.groups.makeModerator') }}
          </button>
        </li>
      </ul>
    </div>
  </section>
</template>
