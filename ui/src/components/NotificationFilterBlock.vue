<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { getNotificationSettings, putNotificationSettings } from '../api/notifications';
import BodySiteChips from '../questionnaires/BodySiteChips.vue';
import SwitchControl from '../admin/SwitchControl.vue';
import CaseTypeChecks from './CaseTypeChecks.vue';

// NOTIF1: the default body-site filter ("my organs") of the profile: chips with code and title, "Add body site" opens the picker of the case wizard
// (BodySiteChips), × removes one. Empty means no filter. It has its own save: the list lives in the profile's JSON, so a save moves the profile's
// version token; the new one goes to the profile form above (versionChanged), which needs no reload.
const emit = defineEmits<{ versionChanged: [version: string] }>();
const { t } = useI18n();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const original = ref<string[]>([]);
const codes = ref<string[]>([]);
// TASKMAIL1: "Email me about tasks", saved with the list (one call, one version token).
const originalMail = ref(false);
const emailTaskAlerts = ref(false);
// NOTIF3: the opt-in mail switches (all off by default): every new case of all my groups, and the unread-messages digest.
const originalNewCases = ref(false);
const emailNewCases = ref(false);
const originalUnread = ref(false);
const emailUnread = ref(false);
// NOTIF4: the case description in the new-case mail (on by default, saved with the rest).
const originalContent = ref(true);
const emailContent = ref(true);
// NOTIF2: the default case-type filter, saved with the rest. (UIMOB2: the language of the new-case mail is the account language, set in the profile above.)
const originalTypes = ref<string[]>([]);
const caseTypes = ref<string[]>([]);
const saving = ref(false);
const message = ref('');
const failed = ref(false);
const dirty = computed(() =>
  JSON.stringify(codes.value) !== JSON.stringify(original.value)
  || emailTaskAlerts.value !== originalMail.value
  || emailNewCases.value !== originalNewCases.value
  || emailUnread.value !== originalUnread.value
  || emailContent.value !== originalContent.value
  || JSON.stringify(caseTypes.value) !== JSON.stringify(originalTypes.value));

function take(data: { bodySiteCodes: string[]; emailTaskAlerts: boolean; caseTypes: string[]; emailNewCases: boolean; emailUnreadMessages: boolean; emailIncludesCaseContent: boolean }) {
  originalContent.value = data.emailIncludesCaseContent;
  emailContent.value = data.emailIncludesCaseContent;
  originalNewCases.value = data.emailNewCases;
  emailNewCases.value = data.emailNewCases;
  originalUnread.value = data.emailUnreadMessages;
  emailUnread.value = data.emailUnreadMessages;
  original.value = [...data.bodySiteCodes];
  codes.value = [...data.bodySiteCodes];
  originalMail.value = data.emailTaskAlerts;
  emailTaskAlerts.value = data.emailTaskAlerts;
  originalTypes.value = [...data.caseTypes];
  caseTypes.value = [...data.caseTypes];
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
  const result = await putNotificationSettings(codes.value, emailTaskAlerts.value, caseTypes.value, emailNewCases.value, emailUnread.value, emailContent.value);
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
  emailNewCases.value = originalNewCases.value;
  emailUnread.value = originalUnread.value;
  emailContent.value = originalContent.value;
  caseTypes.value = [...originalTypes.value];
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
        <p class="hint" data-testid="notif-mail-language-hint">{{ t('notif.mailLanguageHint') }}</p>
        <h3 class="mailhead">{{ t('notif.mail.title') }}</h3>
        <p class="hint">{{ t('notif.mail.intro') }}</p>
        <div class="mrow">
          <div class="mlab"><span class="mt">{{ t('notif.emailNewCases') }}</span><span class="hint">{{ t('notif.emailNewCasesHint') }}</span></div>
          <SwitchControl v-model="emailNewCases" :label="t('notif.emailNewCases')" :on-text="t('notif.yes')" :off-text="t('notif.no')" testid="notif-email-new-cases" />
        </div>
        <div class="mrow">
          <div class="mlab"><span class="mt">{{ t('notif.emailContent') }}</span><span class="hint">{{ t('notif.emailContentHint') }}</span></div>
          <SwitchControl v-model="emailContent" :label="t('notif.emailContent')" :on-text="t('notif.yes')" :off-text="t('notif.no')" testid="notif-email-content" />
        </div>
        <div class="mrow">
          <div class="mlab"><span class="mt">{{ t('notif.emailUnread') }}</span><span class="hint">{{ t('notif.emailUnreadHint') }}</span></div>
          <SwitchControl v-model="emailUnread" :label="t('notif.emailUnread')" :on-text="t('notif.yes')" :off-text="t('notif.no')" testid="notif-email-unread" />
        </div>
        <div class="mrow">
          <div class="mlab"><span class="mt">{{ t('notif.emailTasks') }}</span><span class="hint">{{ t('notif.emailTasksHint') }}</span></div>
          <SwitchControl v-model="emailTaskAlerts" :label="t('notif.emailTasks')" :on-text="t('notif.yes')" :off-text="t('notif.no')" testid="notif-email-tasks" />
        </div>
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
.hint { font-size: 12.5px; color: var(--text-3); margin: 6px 0; }
.mailhead { font-size: 14px; margin: 18px 0 2px; }
.mrow { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 8px 0; border-top: 1px solid var(--line); }
.mlab { display: flex; flex-direction: column; min-width: 0; }
.mlab .hint { margin: 2px 0 0; }
.mt { font-size: 14px; color: var(--text); }
.actions { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
</style>
