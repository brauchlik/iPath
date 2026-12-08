<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import { listCommunities, type AdminCommunity } from '../api/admin';
import { addAsMember, offeredCommunities } from './quickCommunities';

// ADMUSER1: next to the "Pending registration" badge: pick communities, "Add" makes the user a plain Member in each. No search, no role choice;
// the membership grid (Communities tab) is for everything else. The page shows the outcome and reloads the user (the badge goes with the first membership).
const props = defineProps<{ userId: string; memberOf: readonly { communityId: string }[] }>();
const emit = defineEmits<{ result: [ok: boolean, text: string]; added: [] }>();
const { t } = useI18n();

const all = ref<AdminCommunity[]>([]);
const chosen = ref<string[]>([]);
const busy = ref(false);
const offered = computed(() => offeredCommunities(all.value, props.memberOf));
const label = computed(() => (chosen.value.length === 0 ? t('admin.user.quickAdd.pick') : t('admin.user.quickAdd.picked', { n: chosen.value.length })));

onMounted(async () => {
  const list = await listCommunities();
  if (list.ok) all.value = list.data;
});

async function add() {
  if (busy.value || chosen.value.length === 0) return;
  busy.value = true;
  const picked = offered.value.filter((c) => chosen.value.includes(c.id));
  const result = await addAsMember(props.userId, picked);
  busy.value = false;
  const added = result.added.join(', ');
  if (result.failed.length === 0) {
    emit('result', true, t('admin.user.quickAdd.done', { names: added }));
  } else {
    const failed = result.failed.map((f) => `${f.name} (${t(errorMessageKey(f.failure))})`).join(', ');
    emit('result', false, result.added.length === 0 ? t('admin.user.quickAdd.failed', { failed }) : t('admin.user.quickAdd.partial', { names: added, failed }));
  }

  chosen.value = [];
  if (result.added.length > 0) emit('added');
}
</script>

<template>
  <span v-if="offered.length > 0" class="quickadd" data-testid="quick-add">
    <details class="qa-pick">
      <summary class="abtn" data-testid="quick-add-pick">{{ label }}</summary>
      <div class="qa-list" data-testid="quick-add-list">
        <label v-for="c in offered" :key="c.id" class="chk"><input v-model="chosen" type="checkbox" :value="c.id" :data-testid="`quick-add-${c.id}`"> {{ c.name }}</label>
      </div>
    </details>
    <button type="button" class="abtn adm" :disabled="busy || chosen.length === 0" data-testid="quick-add-confirm" @click="add">{{ t('admin.user.quickAdd.add') }}</button>
  </span>
</template>
