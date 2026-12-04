<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { getUserProfile, putUserProfile, type FullProfile } from '../api/admin';
import CountryField from './CountryField.vue';
import StickySaveBar from './StickySaveBar.vue';

// The one profile form (principle 9): "My profile" and the admin user page both show this panel. The person themself and a system
// admin may read and change the full profile; the server decides (anyone else gets "not found").
const props = defineProps<{ userId: string; version?: string }>();
const emit = defineEmits<{ saved: [profile: FullProfile] }>();
const { t } = useI18n();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const original = ref<FullProfile | null>(null);
const form = ref<FullProfile | null>(null);
const message = ref('');
const bad = ref(false);
const saving = ref(false);
const dirty = computed(() => form.value !== null && JSON.stringify(form.value) !== JSON.stringify(original.value));

async function load() {
  status.value = 'loading';
  const result = await getUserProfile(props.userId);
  if (!result.ok) {
    status.value = 'error';
    return;
  }

  original.value = result.data;
  form.value = { ...result.data };
  status.value = 'ready';
}

async function save() {
  if (!form.value) return;
  saving.value = true;
  message.value = '';
  const result = await putUserProfile(props.userId, form.value);
  saving.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    message.value = result.code === 'Conflict.Concurrency' ? t('error.Conflict.Concurrency') : t('profile.saveFailed');
    return;
  }

  original.value = result.data;
  form.value = { ...result.data };
  message.value = t('profile.saved');
  emit('saved', result.data);
}

function cancel() {
  if (original.value) form.value = { ...original.value };
  message.value = '';
}

onMounted(load);
watch(() => props.userId, load);
// NOTIF1: another block of the page saved something inside the profile (the default notification filter): its new version token replaces ours, the form's own edits stay.
watch(() => props.version, (version) => {
  if (!version || !original.value || !form.value) return;
  original.value = { ...original.value, version };
  form.value = { ...form.value, version };
});
</script>

<template>
  <div class="profilepanel" data-testid="profile-panel">
    <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <p v-else-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <form v-else-if="form" @submit.prevent>
      <div class="pgrid">
        <div class="sub">{{ t('profile.personal') }}</div>
        <div class="fld2 w-m"><label for="pp-first">{{ t('profile.firstName') }}</label><input id="pp-first" v-model="form.firstName" maxlength="100"></div>
        <div class="fld2 w-m"><label for="pp-family">{{ t('profile.familyName') }}</label><input id="pp-family" v-model="form.familyName" maxlength="100"></div>
        <div class="fld2 w-xs"><label for="pp-initials">{{ t('profile.initials') }}</label><input id="pp-initials" v-model="form.initials" maxlength="10"></div>
        <div class="fld2 w-m"><label for="pp-title">{{ t('profile.title') }}</label><input id="pp-title" v-model="form.title" maxlength="100"></div>
        <div class="fld2 w-l"><label for="pp-spec">{{ t('profile.specialisation') }}</label><input id="pp-spec" v-model="form.specialisation" maxlength="200"></div>
        <label class="check"><input v-model="form.isConsultant" type="checkbox" data-testid="profile-consultant"> {{ t('profile.consultant') }}</label>
        <div class="sub">{{ t('profile.contact') }}</div>
        <div class="fld2 w-l"><label for="pp-org">{{ t('profile.organisation') }}</label><input id="pp-org" v-model="form.organisation" maxlength="200"></div>
        <div class="fld2 w-m"><label for="pp-phone">{{ t('profile.phone') }}</label><input id="pp-phone" v-model="form.phone" maxlength="50" data-testid="profile-phone"></div>
        <div class="fld2 w-l"><label for="pp-street">{{ t('profile.street') }}</label><input id="pp-street" v-model="form.street" maxlength="200"></div>
        <div class="fld2 w-s"><label for="pp-postal">{{ t('profile.postalCode') }}</label><input id="pp-postal" v-model="form.postalCode" maxlength="20"></div>
        <div class="fld2 w-m"><label for="pp-city">{{ t('profile.city') }}</label><input id="pp-city" v-model="form.city" maxlength="100"></div>
        <CountryField id="pp-country" v-model="form.country" :label="t('profile.country')" />
        <div class="sub">{{ t('profile.notifications') }}</div>
        <label class="check"><input v-model="form.allowInAppMessages" type="checkbox" data-testid="profile-allow-messages"> {{ t('profile.allowMessages') }}</label>
      </div>
      <StickySaveBar
        :dirty="dirty" :saving="saving" :message="message" :failed="bad" save-testid="profile-save" cancel-testid="profile-cancel" message-testid="profile-message"
        @save="save" @cancel="cancel"
      />
    </form>
  </div>
</template>

<style scoped>
/* ACCT1: the fields are as wide as their content: initials about 6 characters, the postal code about 10, names and cities medium, street, organisation and specialisation wide. */
.pgrid { display: flex; flex-wrap: wrap; gap: 0 14px; padding: 14px; }
.pgrid .sub { flex: 0 0 100%; font-size: 11px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); margin: 4px 0 8px; }
.pgrid .check { display: flex; align-items: center; gap: 6px; margin-top: 22px; }
.pgrid :deep(.w-xs) { flex: 0 0 calc(8ch + 22px); }
.pgrid :deep(.w-s) { flex: 0 0 calc(11ch + 22px); }
.pgrid :deep(.w-m) { flex: 1 1 12em; max-width: 20em; }
.pgrid :deep(.w-l) { flex: 2 1 16em; max-width: 34em; }
</style>
