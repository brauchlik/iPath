<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getNotificationSettings, putNotificationSettings } from '../api/notifications';
import BodySiteChips from '../questionnaires/BodySiteChips.vue';
import { isLocale, localeNames, supportedLocales } from '../i18n/locale';
import { mailLanguageShown } from '../notifications/caseTypeFilter';
import CaseTypeChecks from './CaseTypeChecks.vue';

// NOTIF1: the default body-site filter ("my organs") of the profile: chips with code and title, "Add body site" opens the picker of the case wizard
// (BodySiteChips), × removes one. Empty means no filter. It has its own save: the list lives in the profile's JSON, so a save moves the profile's
// version token; the new one goes to the profile form above (versionChanged), which needs no reload.
const emit = defineEmits<{ versionChanged: [version: string] }>();
const { t, locale } = useI18n();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const original = ref<string[]>([]);
const codes = ref<string[]>([]);
// TASKMAIL1: "Email me about tasks", saved with the list (one call, one version token).
const originalMail = ref(false);
const emailTaskAlerts = ref(false);
// NOTIF2: the default case-type filter and the language of the new-case mail, saved with the rest. While none is saved (the server then mails in English),
// the select shows the language of the page, so a person who saves gets their own language.
const originalTypes = ref<string[]>([]);
const caseTypes = ref<string[]>([]);
const originalLanguage = ref('en');
const mailLanguage = ref('en');
const saving = ref(false);
const message = ref('');
const failed = ref(false);
const dirty = computed(() =>
  JSON.stringify(codes.value) !== JSON.stringify(original.value)
  || emailTaskAlerts.value !== originalMail.value
  || JSON.stringify(caseTypes.value) !== JSON.stringify(originalTypes.value)
  || mailLanguage.value !== originalLanguage.value);

function take(data: { bodySiteCodes: string[]; emailTaskAlerts: boolean; caseTypes: string[]; mailLanguage: string | null }) {
  original.value = [...data.bodySiteCodes];
  codes.value = [...data.bodySiteCodes];
  originalMail.value = data.emailTaskAlerts;
  emailTaskAlerts.value = data.emailTaskAlerts;
  originalTypes.value = [...data.caseTypes];
  caseTypes.value = [...data.caseTypes];
  originalLanguage.value = data.mailLanguage ?? 'en';
  mailLanguage.value = mailLanguageShown(data.mailLanguage, isLocale(locale.value) ? locale.value : 'en');
}

async function load() {
  const result = await getNotificationSettings();
  if (!result.ok) {
    status.value = 'error';
    return;
  }

  take(result.data);
  status.value = 'ready';
}

async function save() {
  saving.value = true;
  message.value = '';
  const result = await putNotificationSettings(codes.value, emailTaskAlerts.value, caseTypes.value, mailLanguage.value);
  saving.value = false;
  failed.value = !result.ok;
  if (!result.ok) {
    message.value = t('notif.saveFailed');
    return;
  }

  take(result.data);
  message.value = t('profile.saved');
  emit('versionChanged', result.data.profileVersion);
}

function cancel() {
  codes.value = [...original.value];
  emailTaskAlerts.value = originalMail.value;
  caseTypes.value = [...originalTypes.value];
  mailLanguage.value = originalLanguage.value;
  message.value = '';
}

onMounted(load);
</script>

<template>
  <section class="grp notifblock" data-testid="notification-filter">
    <h2>{{ t('profile.notifications') }}</h2>
    <div class="body">
      <p v-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
      <p v-else-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
      <template v-else>
        <label for="notif-sites">{{ t('notif.defaultFilterLabel') }}</label>
        <BodySiteChips v-model="codes" input-id="notif-sites" />
        <p class="hint">{{ t('notif.defaultFilterHint') }}</p>
        <label class="plain">{{ t('notif.defaultCaseTypesLabel') }}</label>
        <CaseTypeChecks v-model="caseTypes" testid="notif-case-types" />
        <p class="hint">{{ t('notif.defaultCaseTypesHint') }}</p>
        <label for="notif-mail-language">{{ t('notif.mailLanguageLabel') }}</label>
        <select id="notif-mail-language" v-model="mailLanguage" class="inp narrow" data-testid="notif-mail-language">
          <option v-for="code in supportedLocales" :key="code" :value="code">{{ localeNames[code] }}</option>
        </select>
        <p class="hint">{{ t('notif.mailLanguageHint') }}</p>
        <label class="check"><input v-model="emailTaskAlerts" type="checkbox" data-testid="notif-email-tasks"> {{ t('notif.emailTasks') }}</label>
        <p class="hint">{{ t('notif.emailTasksHint') }}</p>
        <p class="actions">
          <button type="button" class="sbtn pri" :disabled="!dirty || saving" data-testid="notif-save" @click="save">{{ t('common.save') }}</button>
          <button type="button" class="sbtn" :disabled="!dirty || saving" data-testid="notif-cancel" @click="cancel">{{ t('common.cancel') }}</button>
          <span v-if="message" :class="failed ? 'note bad' : 'sub'" role="status" data-testid="notif-message">{{ message }}</span>
        </p>
        <p><RouterLink class="link" to="/my/notification-settings" data-testid="notif-settings-link">{{ t('notif.page.link') }}</RouterLink></p>
      </template>
    </div>
  </section>
</template>

<style scoped>
.body { padding: 10px 14px 14px; }
label { display: block; font-size: 12px; color: var(--text-3); margin-bottom: 4px; }
label.plain { margin-top: 12px; }
label.check { display: flex; align-items: center; gap: 6px; font-size: 14px; color: var(--text); margin-top: 12px; }
.hint { font-size: 12.5px; color: var(--text-3); margin: 6px 0; }
.actions { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
</style>
