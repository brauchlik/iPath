<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { getUserProfile, putUserProfile, type FullProfile } from '../api/admin';
import { setLocale } from '../i18n';
import { isLocale, localeNames, supportedLocales } from '../i18n/locale';
import { useSession } from '../session/useSession';
import { offeredLocales, useSystemStatus } from '../session/useSystemStatus';
import { adoptSavedProfile, languageToSave } from './profileLanguage';
import CountryField from './CountryField.vue';
import StickySaveBar from './StickySaveBar.vue';

// The one profile form (principle 9): "My profile" and the admin user page both show this panel. The person themself and a system
// admin may read and change the full profile; the server decides (anyone else gets "not found").
const props = defineProps<{ userId: string; version?: string }>();
const emit = defineEmits<{ saved: [profile: FullProfile] }>();
const { t, locale } = useI18n();
const session = useSession();
const systemStatus = useSystemStatus();
// UIMOB2: the account language, on the person's own profile only. While none is saved the select shows the language of the page; that is shown, not saved, until Save.
const own = computed(() => session.me.value?.account.id === props.userId);
const languageShown = computed(() => form.value?.language ?? locale.value);
const languages = computed(() => offeredLocales(supportedLocales, systemStatus.value.activeLanguages, languageShown.value));
// Choosing it changes the UI at once; it is saved with the rest.
async function chooseLanguage(event: Event) {
  const value = (event.target as HTMLSelectElement).value;
  if (!form.value || !isLocale(value)) return;
  form.value = { ...form.value, language: value };
  await setLocale(value);
}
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
  const result = await putUserProfile(props.userId, { ...form.value, language: languageToSave(own.value, form.value.language, locale.value) });
  saving.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    message.value = result.code === 'Conflict.Concurrency' ? t('error.Conflict.Concurrency') : t('profile.saveFailed');
    return;
  }

  original.value = result.data;
  form.value = { ...result.data };
  message.value = t('profile.saved');
  if (own.value) await session.refresh();
  emit('saved', result.data);
}

function cancel() {
  if (original.value) form.value = { ...original.value };
  message.value = '';
}

// UIMOB2: the language was saved from the menu or the header while this form is open: its new version token (and language) are taken, the typed edits stay.
watch(() => [session.me.value?.profile.version, session.me.value?.profile.language] as const, ([version, language]) => {
  if (!own.value || !version || !original.value || !form.value || version === original.value.version) return;
  const adopted = adoptSavedProfile(original.value, form.value, { version, language: language ?? null });
  original.value = adopted.original;
  form.value = adopted.form;
});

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
        <div class="fld2"><label for="pp-first">{{ t('profile.firstName') }}</label><input id="pp-first" v-model="form.firstName" maxlength="100"></div>
        <div class="fld2"><label for="pp-family">{{ t('profile.familyName') }}</label><input id="pp-family" v-model="form.familyName" maxlength="100"></div>
        <div class="fld2"><label for="pp-initials">{{ t('profile.initials') }}</label><input id="pp-initials" v-model="form.initials" maxlength="10"></div>
        <div class="fld2"><label for="pp-title">{{ t('profile.title') }}</label><input id="pp-title" v-model="form.title" maxlength="100"></div>
        <div class="fld2"><label for="pp-spec">{{ t('profile.specialisation') }}</label><input id="pp-spec" v-model="form.specialisation" maxlength="200"></div>
        <label class="check"><input v-model="form.isConsultant" type="checkbox" data-testid="profile-consultant"> {{ t('profile.consultant') }}</label>
        <div v-if="own" class="fld2">
          <label for="pp-language">{{ t('profile.language') }}</label>
          <select id="pp-language" :value="languageShown" data-testid="profile-language" @change="chooseLanguage">
            <option v-for="code in languages" :key="code" :value="code" :lang="code">{{ localeNames[code] }}</option>
          </select>
        </div>
        <div class="sub">{{ t('profile.contact') }}</div>
        <div class="fld2"><label for="pp-org">{{ t('profile.organisation') }}</label><input id="pp-org" v-model="form.organisation" maxlength="200"></div>
        <div class="fld2"><label for="pp-phone">{{ t('profile.phone') }}</label><input id="pp-phone" v-model="form.phone" maxlength="50" data-testid="profile-phone"></div>
        <div class="fld2 newline"><label for="pp-street">{{ t('profile.street') }}</label><input id="pp-street" v-model="form.street" maxlength="200"></div>
        <div class="fld2"><label for="pp-postal">{{ t('profile.postalCode') }}</label><input id="pp-postal" v-model="form.postalCode" maxlength="20"></div>
        <div class="fld2"><label for="pp-city">{{ t('profile.city') }}</label><input id="pp-city" v-model="form.city" maxlength="100"></div>
        <CountryField id="pp-country" v-model="form.country" :label="t('profile.country')" class="newline" />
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
/* R31: not more than three fields per line on a desktop. Name, family name, initials; title, specialisation, consultant; organisation, phone;
   street, postal code, city; country. Below the shell's breakpoint the fields stack, one per line. */
.pgrid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 0 14px; padding: 14px; max-width: 60em; }
.pgrid .sub { grid-column: 1 / -1; font-size: 11px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); margin: 4px 0 8px; }
.pgrid .check { display: flex; align-items: center; gap: 6px; margin-top: 22px; }
.pgrid .newline { grid-column-start: 1; }
@media (max-width: 760px) {
  .pgrid { grid-template-columns: minmax(0, 1fr); }
  .pgrid .check { margin-top: 4px; margin-bottom: 8px; }
}
</style>
