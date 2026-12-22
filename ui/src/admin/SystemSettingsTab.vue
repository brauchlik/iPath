<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import { listCommunities, type AdminCommunity } from '../api/admin';
import { ensureTwoFactor } from '../account/stepUp';
import { saveSystemSettings, type SystemSettings } from '../api/system';
import StickySaveBar from '../components/StickySaveBar.vue';
import { failText } from './failText';
import SwitchControl from './SwitchControl.vue';

// Mockup 18, Settings tab ("simple like Chrome options"): a plain list of rows grouped in sections, each with its name and one-line
// explanation on the left and one control on the right. One Save sends the whole object with the version of the read (X12); another
// admin saved first: 409, and the page says so. Read-only mode is enforced by the server, not by this page.
const props = defineProps<{ settings: SystemSettings }>();
const emit = defineEmits<{ saved: [settings: SystemSettings] }>();
const { t } = useI18n();

const communities = ref<AdminCommunity[]>([]);
const form = ref(draftOf(props.settings));
const saving = ref(false);
const message = ref('');
const bad = ref(false);
const dirty = computed(() => JSON.stringify(form.value) !== JSON.stringify(draftOf(props.settings)));

function draftOf(settings: SystemSettings) {
  return {
    defaultCommunityId: settings.defaultCommunityId ?? '',
    contactAddress: settings.contactAddress ?? '',
    draftRetentionDays: settings.draftRetentionDays,
    eventLogRetentionDays: settings.eventLogRetentionDays,
    errorLogRetentionDays: settings.errorLogRetentionDays ?? 30,
    readOnly: settings.readOnly,
    readOnlyMessage: settings.readOnlyMessage ?? '',
    adminSetsImportedPasswords: settings.adminSetsImportedPasswords,
    caseAssistEnabled: settings.caseAssistEnabled ?? false,
    caseAssistModel: settings.caseAssistModel ?? '',
    allowExternalAi: settings.allowExternalAi ?? false,
    openSignUp: settings.openSignUp ?? false,
    recordSignInAddress: settings.recordSignInAddress ?? false,
    mailPerNewCase: settings.mailPerNewCase ?? true,
    summaryTemplate: settings.summaryTemplate ?? '',
    titleTemplate: settings.titleTemplate ?? '',
  };
}

const fieldErrors: Readonly<Record<string, string>> = {
  'Settings.ContactAddress': 'admin.system.error.contact',
  'Settings.DraftRetention': 'admin.system.error.retention',
  'Settings.EventLogRetention': 'admin.system.error.logRetention',
  'Settings.ErrorLogRetention': 'admin.system.error.errorLogRetention',
  'Settings.ReadOnlyMessage': 'admin.system.error.message',
  'Settings.CaseAssistModelUnknown': 'error.Settings.CaseAssistModelUnknown',
  'Settings.CaseTemplateInvalid': 'admin.system.error.templateInvalid',
  'CaseTemplate.Invalid': 'admin.system.error.templateInvalid',
  'Community.NotFound': 'error.Community.NotFound',
  'Conflict.Concurrency': 'error.Conflict.Concurrency',
};

async function save() {
  saving.value = true;
  message.value = '';
  const f = form.value;
  const result = await saveSystemSettings({
    ...props.settings,
    defaultCommunityId: f.defaultCommunityId || null,
    contactAddress: f.contactAddress.trim() || null,
    draftRetentionDays: Number(f.draftRetentionDays),
    eventLogRetentionDays: Number(f.eventLogRetentionDays),
    errorLogRetentionDays: Number(f.errorLogRetentionDays),
    readOnly: f.readOnly,
    readOnlyMessage: f.readOnlyMessage.trim() || null,
    adminSetsImportedPasswords: f.adminSetsImportedPasswords,
    caseAssistEnabled: f.caseAssistEnabled,
    caseAssistModel: f.caseAssistModel,
    allowExternalAi: f.allowExternalAi,
    openSignUp: f.openSignUp,
    recordSignInAddress: f.recordSignInAddress,
    mailPerNewCase: f.mailPerNewCase,
    summaryTemplate: f.summaryTemplate.trim() || null,
    titleTemplate: f.titleTemplate.trim() || null,
  });
  saving.value = false;
  bad.value = !result.ok;
  if (!result.ok) {
    const key = fieldErrors[result.code ?? ''];
    message.value = key ? t(key) : failText(t, result);
    return;
  }

  message.value = t('shell.settings.saved');
  emit('saved', result.data);
}

// ADMIN2FA2: the two settings that weaken a guard (administrators set imported passwords: on; a shorter event log retention) are sensitive
// functions. The check is made when one of them is changed that way; without it the value goes back. The other settings stay free.
async function guardedSwitch(on: boolean) {
  if (on && !(await ensureTwoFactor())) form.value.adminSetsImportedPasswords = props.settings.adminSetsImportedPasswords;
}

// AI1b: one switch lets imported or real case content reach every external AI provider: a sensitive function like the two above (on needs the check, off is free).
async function guardedExternal(on: boolean) {
  if (on && !(await ensureTwoFactor())) form.value.allowExternalAi = props.settings.allowExternalAi ?? false;
}

// SIGNIN1: starting to record the network address of every sign-in (personal data) is a sensitive function too: on needs the check, off is free.
async function guardedAddress(on: boolean) {
  if (on && !(await ensureTwoFactor())) form.value.recordSignInAddress = props.settings.recordSignInAddress ?? false;
}

const providers = computed(() => props.settings.caseAssistProviders ?? []);
const today = computed(() => props.settings.caseAssistToday);
const defaultModel = computed(() => props.settings.caseAssistDefaultModel ?? null);

async function guardedRetention() {
  if (Number(form.value.eventLogRetentionDays) < props.settings.eventLogRetentionDays && !(await ensureTwoFactor())) {
    form.value.eventLogRetentionDays = props.settings.eventLogRetentionDays;
  }
}

function cancel() {
  form.value = draftOf(props.settings);
  message.value = '';
}

watch(() => props.settings, (settings) => {
  form.value = draftOf(settings);
});

onMounted(async () => {
  const result = await listCommunities();
  if (result.ok) communities.value = [...result.data].sort((a, b) => a.name.localeCompare(b.name));
});
</script>

<template>
  <form class="gcard sys" data-testid="system-settings" @submit.prevent>
    <div class="sset">
      <h3>{{ t('admin.system.general') }}</h3>
      <div class="srow" data-setting="defaultCommunity">
        <div class="slab"><b>{{ t('admin.system.defaultCommunity') }}</b><small>{{ t('admin.system.defaultCommunityHint') }}</small></div>
        <div class="ctl">
          <select v-model="form.defaultCommunityId" :aria-label="t('admin.system.defaultCommunity')" data-testid="system-default-community">
            <option value="">{{ t('admin.system.defaultCommunityNone') }}</option>
            <option v-for="c in communities" :key="c.id" :value="c.id">{{ c.name }}</option>
          </select>
        </div>
      </div>
      <div class="srow" data-setting="contactAddress">
        <div class="slab"><b>{{ t('admin.system.contact') }}</b><small>{{ t('admin.system.contactHint') }}</small></div>
        <div class="ctl"><input v-model="form.contactAddress" class="wide" type="email" maxlength="200" :aria-label="t('admin.system.contact')" data-testid="system-contact"></div>
      </div>
    </div>
    <div class="sset">
      <h3>{{ t('admin.system.cleanup') }}</h3>
      <div class="srow" data-setting="draftRetentionDays">
        <div class="slab"><b>{{ t('admin.system.draftDays') }}</b><small>{{ t('admin.system.draftDaysHint') }}</small></div>
        <div class="ctl"><input v-model="form.draftRetentionDays" type="number" min="1" max="3650" :aria-label="t('admin.system.draftDays')" data-testid="system-draft-days"> {{ t('admin.system.days') }}</div>
      </div>
      <div class="srow" data-setting="eventLogRetentionDays">
        <div class="slab"><b>{{ t('admin.system.logDays') }}</b><small>{{ t('admin.system.logDaysHint') }}</small></div>
        <div class="ctl"><input v-model="form.eventLogRetentionDays" type="number" min="90" max="3650" :aria-label="t('admin.system.logDays')" data-testid="system-log-days" @change="guardedRetention"> {{ t('admin.system.days') }}</div>
      </div>
      <div class="srow" data-setting="errorLogRetentionDays">
        <div class="slab"><b>{{ t('admin.system.errorLogDays') }}</b><small>{{ t('admin.system.errorLogDaysHint') }}</small></div>
        <div class="ctl"><input v-model="form.errorLogRetentionDays" type="number" min="7" max="365" :aria-label="t('admin.system.errorLogDays')" data-testid="system-error-log-days"> {{ t('admin.system.days') }}</div>
      </div>
    </div>
    <div class="sset">
      <h3>{{ t('admin.system.accounts') }}</h3>
      <div class="srow swonly" data-setting="adminSetsImportedPasswords">
        <div class="slab"><b>{{ t('admin.system.adminSetsImported') }}</b><small>{{ t('admin.system.adminSetsImportedHint') }}</small></div>
        <div class="ctl"><SwitchControl v-model="form.adminSetsImportedPasswords" :label="t('admin.system.adminSetsImported')" testid="system-admin-sets-imported" @update:model-value="guardedSwitch" /></div>
      </div>
      <div class="srow swonly" data-setting="openSignUp">
        <div class="slab"><b>{{ t('admin.system.openSignUp') }}</b><small>{{ t('admin.system.openSignUpHint') }}</small></div>
        <div class="ctl"><SwitchControl v-model="form.openSignUp" :label="t('admin.system.openSignUp')" testid="system-open-sign-up" /></div>
      </div>
      <div class="srow swonly" data-setting="recordSignInAddress">
        <div class="slab"><b>{{ t('admin.system.recordSignInAddress') }}</b><small>{{ t('admin.system.recordSignInAddressHint') }}</small></div>
        <div class="ctl"><SwitchControl v-model="form.recordSignInAddress" :label="t('admin.system.recordSignInAddress')" testid="system-record-sign-in-address" @update:model-value="guardedAddress" /></div>
      </div>
    </div>
    <div class="sset" data-testid="system-templates">
      <h3>{{ t('admin.system.templates') }}</h3>
      <div class="srow">
        <div class="slab"><b>{{ t('admin.system.summaryTemplate') }}</b><small>{{ t('admin.system.summaryTemplateHint') }}</small></div>
        <div class="ctl"><textarea v-model="form.summaryTemplate" class="inp" rows="2" maxlength="500" data-testid="system-summary-template" /></div>
      </div>
      <div class="srow">
        <div class="slab"><b>{{ t('admin.system.titleTemplate') }}</b><small>{{ t('admin.system.titleTemplateHint') }}</small></div>
        <div class="ctl"><textarea v-model="form.titleTemplate" class="inp" rows="2" maxlength="500" data-testid="system-title-template" /></div>
      </div>
      <p class="hint pad">{{ t('admin.system.templateNote') }}</p>
    </div>
    <div class="sset" data-testid="system-notifications">
      <h3>{{ t('admin.system.notifications') }}</h3>
      <div class="srow swonly" data-setting="mailPerNewCase">
        <div class="slab"><b>{{ t('admin.system.mailPerNewCase') }}</b><small>{{ t('admin.system.mailPerNewCaseHint') }}</small></div>
        <div class="ctl"><SwitchControl v-model="form.mailPerNewCase" :label="t('admin.system.mailPerNewCase')" testid="system-mail-per-new-case" /></div>
      </div>
    </div>
    <div class="sset" data-testid="system-ai">
      <h3>{{ t('admin.system.ai.title') }}</h3>
      <div class="srow swonly" data-setting="caseAssistEnabled">
        <div class="slab"><b>{{ t('admin.system.ai.on') }}</b><small>{{ t('admin.system.ai.onHint') }}</small></div>
        <div class="ctl"><SwitchControl v-model="form.caseAssistEnabled" :label="t('admin.system.ai.on')" testid="system-ai-on" /></div>
      </div>
      <div class="srow swonly" data-setting="allowExternalAi">
        <div class="slab"><b>{{ t('admin.system.ai.external') }}</b><small>{{ t('admin.system.ai.externalHint') }}</small></div>
        <div class="ctl"><SwitchControl v-model="form.allowExternalAi" :label="t('admin.system.ai.external')" testid="system-ai-external" @update:model-value="guardedExternal" /></div>
      </div>
      <div class="srow" data-setting="caseAssistModel">
        <div class="slab"><b>{{ t('admin.system.ai.model') }}</b><small>{{ t('admin.system.ai.modelHint') }}</small></div>
        <div class="ctl">
          <select v-model="form.caseAssistModel" :aria-label="t('admin.system.ai.model')" data-testid="system-ai-model">
            <option value="">{{ defaultModel ? t('admin.system.ai.modelDefault', { name: defaultModel }) : t('admin.system.ai.modelNone') }}</option>
            <option v-for="m in settings.caseAssistModels ?? []" :key="m.name" :value="m.name">{{ m.name }}</option>
          </select>
        </div>
      </div>
      <div v-if="today" class="srow" data-setting="caseAssistCap">
        <div class="slab"><b>{{ t('admin.system.ai.cap') }}</b><small>{{ t('admin.system.ai.capHint') }}</small></div>
        <div class="ctl" data-testid="system-ai-cap">{{ t('admin.system.ai.capToday', { calls: today.calls, maxCalls: today.maxCalls }) }}</div>
      </div>
      <div class="srow plist" data-setting="caseAssistProviders">
        <div class="slab">
          <b>{{ t('admin.system.ai.providers') }}</b><small>{{ t('admin.system.ai.providersHint') }}</small>
          <ul v-if="providers.length > 0" class="provs" data-testid="system-ai-providers">
            <li v-for="p in providers" :key="p.name" :class="{ bad: !p.usable }" :data-provider="p.name">
              <span class="pname">{{ p.name }}</span>
              <span v-if="p.kind" class="muted"> · {{ p.kind }}</span>
              <span v-if="p.model" class="muted"> · {{ p.model }}</span>
              · {{ p.external ? t('admin.system.ai.externalKind') : t('admin.system.ai.local') }}
              <em v-if="p.unencrypted" class="warn" data-testid="system-ai-unencrypted"> · {{ t('admin.system.ai.unencrypted') }}</em>
              <em v-if="p.problem" class="warn" data-testid="system-ai-problem"> · {{ t('admin.system.ai.notUsed', { reason: p.problem }) }}</em>
            </li>
          </ul>
          <small v-else data-testid="system-ai-providers-none">{{ t('admin.system.ai.providersNone') }}</small>
        </div>
      </div>
    </div>
    <div class="sset">
      <h3>{{ t('admin.system.maintenance') }}</h3>
      <div class="srow swonly" data-setting="readOnly">
        <div class="slab"><b>{{ t('admin.system.readOnly') }}</b><small>{{ t('admin.system.readOnlyHint') }}</small></div>
        <div class="ctl"><SwitchControl v-model="form.readOnly" :label="t('admin.system.readOnly')" testid="system-read-only" /></div>
      </div>
      <div class="srow" data-setting="readOnlyMessage">
        <div class="slab"><b>{{ t('admin.system.band') }}</b><small>{{ t('admin.system.bandHint') }}</small></div>
        <div class="ctl"><input v-model="form.readOnlyMessage" class="wide" maxlength="500" :placeholder="t('admin.system.bandPlaceholder')" :aria-label="t('admin.system.band')" data-testid="system-band-message"></div>
      </div>
    </div>
    <StickySaveBar
      :dirty="dirty" :saving="saving" :message="message" :failed="bad" save-testid="system-save" cancel-testid="system-cancel" message-testid="system-message"
      @save="save" @cancel="cancel"
    />
  </form>
</template>

<style scoped>
.sset { padding: 6px 0 4px; }
.sset + .sset { border-top: 1px solid var(--line); }
.sset h3 { margin: 10px 18px 2px; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; color: var(--text-3); }
.sset .srow:last-child { border-bottom: 0; }
.provs { list-style: none; margin: 8px 0 0; padding: 0; font-size: 13px; color: var(--text-2); }
.provs li { padding: 3px 0; }
.provs .warn { font-style: normal; color: var(--warn, #b45309); }
.provs .pname { font-weight: 600; color: var(--text); }
.provs li.bad .pname { color: var(--text-3); }
</style>
