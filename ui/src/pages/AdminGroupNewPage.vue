<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';
import { createGroup, listCommunities, type AdminCommunity } from '../api/admin';
import AdminCrumb from '../admin/AdminCrumb.vue';
import AdminDetailPage from '../admin/AdminDetailPage.vue';
import { failText } from '../admin/failText';

// REVIEW2 (R9): the new-group page. The community comes in the address (?community=<id>) from the community page or from the community filter of
// Admin > Groups and is already chosen; the select still lists every community the signed-in admin may create a group in. The server judges the create.
const { t } = useI18n();
const route = useRoute();
const router = useRouter();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const communities = ref<AdminCommunity[]>([]);
const community = ref('');
const name = ref('');
const mode = ref('Inherit');
const busy = ref(false);
const message = ref('');
const crumbs = computed(() => [{ label: t('admin.title'), to: '/admin' }, { label: t('admin.groups'), to: '/admin/groups' }, { label: t('admin.group.new') }]);
const back = computed(() => (community.value ? `/admin/communities/${community.value}` : '/admin/groups'));

async function create() {
  if (!name.value.trim() || !community.value || busy.value) return;
  busy.value = true;
  message.value = '';
  const result = await createGroup(community.value, name.value.trim(), mode.value);
  busy.value = false;
  if (!result.ok) {
    message.value = failText(t, result);
    return;
  }

  await router.push(`/admin/groups/${result.data.id}`);
}

onMounted(async () => {
  const list = await listCommunities();
  if (!list.ok) {
    status.value = 'error';
    return;
  }

  communities.value = list.data;
  const wanted = String(route.query.community ?? '');
  community.value = list.data.some((c) => c.id === wanted) ? wanted : (list.data[0]?.id ?? '');
  status.value = 'ready';
});
</script>

<template>
  <AdminDetailPage :status="status" :error="t('common.error.generic')" testid="admin-group-new">
    <AdminCrumb :items="crumbs" />
    <section class="gcard">
      <h1 class="nghead" tabindex="-1">{{ t('admin.group.new') }}</h1>
      <p v-if="communities.length === 0" class="pad" data-testid="new-group-none">{{ t('admin.empty') }}</p>
      <form v-else class="adminform plain" data-testid="new-group-form" @submit.prevent="create">
        <div class="fld">
          <label for="ng-community">{{ t('admin.communityLabel') }}</label>
          <select id="ng-community" v-model="community" class="inp" data-testid="new-group-community">
            <option v-for="c in communities" :key="c.id" :value="c.id">{{ c.name }}</option>
          </select>
        </div>
        <div class="fld">
          <label for="ng-name">{{ t('admin.name') }}</label>
          <input id="ng-name" v-model="name" class="inp" required maxlength="100" autocomplete="off" data-testid="new-group-name">
        </div>
        <div class="fld">
          <label for="ng-mode">{{ t('admin.group.mode') }}</label>
          <select id="ng-mode" v-model="mode" class="inp">
            <option value="Inherit">{{ t('admin.group.inherit') }}</option>
            <option value="Own">{{ t('admin.group.own') }}</option>
          </select>
        </div>
        <p v-if="message" class="adminmsg bad" role="alert" data-testid="new-group-error">{{ message }}</p>
        <p class="actions">
          <button type="submit" class="abtn primary" :disabled="!name.trim() || busy" data-testid="new-group-create">{{ t('admin.create') }}</button>
          <RouterLink class="abtn" :to="back" data-testid="new-group-cancel">{{ t('common.cancel') }}</RouterLink>
        </p>
      </form>
    </section>
  </AdminDetailPage>
</template>

<style scoped>
.nghead { margin: 0; padding: 12px 14px; font-size: 17px; border-bottom: 1px solid var(--line); }
.adminform.plain { border: 0; background: none; margin: 0; padding: 14px; max-width: 520px; }
.adminform.plain .inp { width: 100%; box-sizing: border-box; }
.actions { display: flex; gap: 8px; margin: 14px 0 0; }
.pad { padding: 12px 14px; margin: 0; }
</style>
