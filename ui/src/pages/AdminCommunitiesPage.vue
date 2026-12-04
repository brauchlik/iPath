<script setup lang="ts">
import { computed, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';
import { createCommunity, listCommunities, type AdminCommunity, type GridRequest } from '../api/admin';
import AdminListPage from '../admin/AdminListPage.vue';
import { clientPage } from '../admin/clientPage';
import { failText } from '../admin/failText';
import { isSystemAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';

// Communities: one call, the whole (short) list, searched, sorted and paged here with the same grid as the big lists.
const { t } = useI18n();
const router = useRouter();
const me = useSession().me;
const all = ref<AdminCommunity[] | null>(null);
const creating = ref(false);
const form = ref({ name: '', slug: '', description: '' });
const message = ref('');
const columns = computed(() => [
  { key: 'name', label: t('admin.name'), sortable: true },
  { key: 'slug', label: t('admin.community.slug'), sortable: true, hidePhone: true },
  { key: 'memberCount', label: t('admin.members'), sortable: true, hidePhone: true },
  { key: 'groupCount', label: t('admin.groups'), sortable: true, hidePhone: true },
  { key: 'acceptsRegistrations', label: t('admin.community.registrations'), hidePhone: true },
]);

async function load(request: GridRequest) {
  if (all.value === null) {
    const result = await listCommunities();
    if (!result.ok) return { ok: false as const };
    all.value = result.data;
  }

  return clientPage(all.value, request, (c) => `${c.name} ${c.slug}`, {
    name: (c) => c.name,
    slug: (c) => c.slug,
    memberCount: (c) => c.memberCount,
    groupCount: (c) => c.groupCount,
  });
}

async function create() {
  message.value = '';
  const result = await createCommunity({ name: form.value.name.trim(), slug: form.value.slug.trim(), description: form.value.description.trim() || null });
  if (!result.ok) {
    message.value = failText(t, result);
    return;
  }

  await router.push(`/admin/communities/${result.data.id}`);
}
</script>

<template>
  <AdminListPage :title="t('admin.communities')" :columns="columns" :load="load" testid="admin-communities" default-sort="name" :row-link="(c) => `/admin/communities/${c.id}`">
    <template #cell-name="{ row }">{{ row.name }}<small class="pline">{{ t('admin.phone.members', row.memberCount) }} · {{ t('admin.phone.groups', row.groupCount) }}</small></template>
    <template #cell-acceptsRegistrations="{ row }">{{ row.acceptsRegistrations ? t('admin.yes') : t('admin.no') }}</template>
    <template #actions>
      <button v-if="isSystemAdmin(me)" type="button" class="abtn adm" data-testid="new-community" @click="creating = !creating">{{ t('admin.community.new') }}</button>
    </template>
    <template #above>
      <form v-if="creating" class="adminform" data-testid="new-community-form" @submit.prevent="create">
        <div class="fld"><label for="nc-name">{{ t('admin.name') }}</label><input id="nc-name" v-model="form.name" class="inp" required></div>
        <div class="fld"><label for="nc-slug">{{ t('admin.community.slug') }}</label><input id="nc-slug" v-model="form.slug" class="inp" required></div>
        <div class="fld"><label for="nc-desc">{{ t('admin.description') }}</label><input id="nc-desc" v-model="form.description" class="inp"></div>
        <button type="submit" class="abtn primary" :disabled="!form.name.trim() || !form.slug.trim()">{{ t('admin.create') }}</button>
        <p v-if="message" class="adminmsg bad" role="alert">{{ message }}</p>
      </form>
    </template>
  </AdminListPage>
</template>
