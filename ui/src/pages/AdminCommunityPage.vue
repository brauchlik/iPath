<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute } from 'vue-router';
import {
  editCommunity, getCommunity, getCommunityTerms, grantApplication, listAdminGroups, listApplications, publishCommunityTerms,
  type AdminGroupRow, type CommunityApplication, type CommunityDetails, type GridRequest, type TermsVersion,
} from '../api/admin';
import type { ApiFailure } from '../api/http';
import AdminDetailPage from '../admin/AdminDetailPage.vue';
import AdminDetailTabs from '../admin/AdminDetailTabs.vue';
import AdminGrid from '../admin/AdminGrid.vue';
import SwitchControl from '../admin/SwitchControl.vue';
import CommunityQuestionnairesTab from '../admin/CommunityQuestionnairesTab.vue';
import CommunityTaskSettings from '../admin/CommunityTaskSettings.vue';
import MembershipGrid from '../admin/MembershipGrid.vue';
import FoldPanel from '../components/FoldPanel.vue';
import StickySaveBar from '../components/StickySaveBar.vue';
import { failText } from '../admin/failText';
import type { ValueSetInfo } from '../api/valueSets';
import { caseCommentTypes, commentTypeKeys } from '../content/commentTypes';
import { loadValueSets, switchOf, valueSetOptions, type Switch } from '../content/valueSets';
import { administers, isSystemAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';

const { t, locale } = useI18n();
const route = useRoute();
const me = useSession().me;
const communityId = String(route.params.id);
const status = ref<'loading' | 'ready' | 'notFound'>('loading');
const community = ref<CommunityDetails | null>(null);
const form = ref({
  name: '', description: '', slug: '', portalText: '', acceptsRegistrations: false, applicationAlertAddress: '', caseDetailsInSubject: true, caseTitleInSubject: true, caseContentInMails: true, summaryTemplate: '', titleTemplate: '', graceValue: '', graceUnit: 'minutes' as 'minutes' | 'hours', storageProfile: '',
  slideScan: false, showCaseType: true, showSubtitle: true, morphologyValueSet: '', topographyValueSet: '', morphology: { Comment: 'inherit', FinalAssessment: 'inherit', FollowUp: 'inherit' } as Record<string, Switch>,
});
// K1c: the value sets the server loaded (none: no folder configured; the selects are then read-only).
const valueSets = ref<ValueSetInfo[]>([]);
const setOptions = (kind: 'morphology' | 'topography') =>
  valueSetOptions(valueSets.value, kind, form.value[`${kind}ValueSet`], t('admin.community.valueSets.default'), (setId) => t('shell.settings.valueSets.gone', { id: setId }));
const terms = ref<TermsVersion[]>([]);
const newTerms = ref('');
const applications = ref<CommunityApplication[]>([]);
const message = ref('');
const bad = ref(false);
// What the settings Save says: shown in its bar (the message above is shared with the other actions of the page).
const saveNote = ref('');
const saveBad = ref(false);
const saving = ref(false);
const sysAdmin = computed(() => isSystemAdmin(me.value));
// The stored profile was removed from the server's configuration: it stays selectable (so a Save keeps it), marked as gone; uploads use the default.
const storageNotConfigured = computed(() => !!community.value?.storageProfile && !community.value.storageProfiles.includes(community.value.storageProfile));
// Mockup 18: the grace time is a number and a unit; whole hours show as hours. Blank: the system default.
const graceOf = (minutes: number | null) => {
  if (minutes === null) return { graceValue: '', graceUnit: 'minutes' as const };
  return minutes >= 60 && minutes % 60 === 0 ? { graceValue: String(minutes / 60), graceUnit: 'hours' as const } : { graceValue: String(minutes), graceUnit: 'minutes' as const };
};
// A number input gives a number, an empty one an empty string.
const formOf = (c: CommunityDetails) => ({
  name: c.name,
  description: c.description ?? '',
  slug: c.slug,
  portalText: c.portalText ?? '',
  acceptsRegistrations: c.acceptsRegistrations,
  applicationAlertAddress: c.applicationAlertAddress ?? '',
  caseDetailsInSubject: c.caseDetailsInMailSubject ?? true,
  caseTitleInSubject: c.caseTitleInMailSubject ?? true,
  caseContentInMails: c.caseContentInMails ?? true,
  summaryTemplate: c.summaryTemplate ?? '',
  titleTemplate: c.titleTemplate ?? '',
  ...graceOf(c.commentGraceMinutes),
  storageProfile: c.storageProfile ?? '',
  slideScan: c.slideScanUpload ?? false,
  showCaseType: c.showCaseType ?? true,
  showSubtitle: c.showSubtitle ?? true,
  morphologyValueSet: c.valueSets?.morphology ?? '',
  topographyValueSet: c.valueSets?.topography ?? '',
  morphology: Object.fromEntries(caseCommentTypes.map((type) => [type, switchOf(c.commentTypes?.find((entry) => entry.type === type)?.ownMorphology)])) as Record<string, Switch>,
});
const dirty = computed(() => community.value !== null && JSON.stringify(form.value) !== JSON.stringify(formOf(community.value)));
// R16: a panel with a changed value opens by itself (a value can only change in an open panel, but a Cancel and a reload of the page's data must not hide it).
const changed = (...fields: (keyof ReturnType<typeof formOf>)[]) => {
  const stored = community.value ? formOf(community.value) : null;
  return stored !== null && fields.some((field) => JSON.stringify(form.value[field]) !== JSON.stringify(stored[field]));
};
const graceMinutes = () => (String(form.value.graceValue).trim() === '' ? null : Number(form.value.graceValue) * (form.value.graceUnit === 'hours' ? 60 : 1));
const tabs = computed(() => [
  { key: 'settings', label: t('shell.groupActions.settings') },
  { key: 'groups', label: t('admin.groups') },
  { key: 'members', label: t('admin.members') },
  { key: 'applications', label: t('admin.community.applications') },
  { key: 'questionnaires', label: t('admin.questionnaires') },
]);

// R17: the groups of this community, a table like the Members tab: name, membership and member count; sortable, searchable, paged by the server (name A to Z first).
const groupColumns = computed(() => [
  { key: 'name', label: t('admin.name'), sortable: true },
  { key: 'mode', label: t('admin.group.mode'), sortable: true },
  { key: 'members', label: t('admin.members'), sortable: true },
]);
async function loadGroups(request: GridRequest) {
  const result = await listAdminGroups({ ...request, extra: communityId });
  return result.ok ? { ok: true as const, items: result.data.items, total: result.data.totalCount } : { ok: false as const };
}

function cancel() {
  if (community.value) form.value = formOf(community.value);
  saveNote.value = '';
}

function say(ok: boolean, text: string) {
  bad.value = !ok;
  message.value = text;
}

async function guarded<T>(call: () => Promise<{ ok: true; data: T } | ApiFailure>, success: string): Promise<T | null> {
  const result = await call();
  if (!result.ok) {
    say(false, failText(t, result));
    return null;
  }

  say(true, success);
  return result.data;
}

async function load() {
  if (!administers(me.value, communityId)) {
    status.value = 'notFound';
    return;
  }

  valueSets.value = await loadValueSets(locale.value);
  const result = await getCommunity(communityId);
  if (!result.ok) {
    status.value = 'notFound';
    return;
  }

  community.value = result.data;
  form.value = formOf(result.data);
  status.value = 'ready';
  const [t1, a] = await Promise.all([getCommunityTerms(communityId), listApplications(communityId)]);
  if (t1.ok) terms.value = t1.data;
  if (a.ok) applications.value = a.data;
}

// One request per Save, with the version the page was loaded with (X12). Someone else saved first: 409, and the page says so.
async function save() {
  if (!community.value) return;
  const body = {
    version: community.value.version,
    name: form.value.name,
    description: form.value.description || null,
    slug: form.value.slug,
    portalText: form.value.portalText || null,
    acceptsRegistrations: form.value.acceptsRegistrations,
    applicationAlertAddress: form.value.applicationAlertAddress.trim(),
    caseDetailsInMailSubject: form.value.caseDetailsInSubject,
    caseTitleInMailSubject: form.value.caseTitleInSubject,
    summaryTemplate: form.value.summaryTemplate.trim() || null,
    titleTemplate: form.value.titleTemplate.trim() || null,
    caseContentInMails: form.value.caseContentInMails,
    commentGraceMinutes: graceMinutes(),
    storageProfile: form.value.storageProfile || null,
    morphologyField: { ...form.value.morphology },
    morphologyValueSet: form.value.morphologyValueSet,
    topographyValueSet: form.value.topographyValueSet,
    slideScanUpload: form.value.slideScan,
    showCaseType: form.value.showCaseType,
    showSubtitle: form.value.showSubtitle,
  };
  saveNote.value = '';
  saving.value = true;
  const result = await editCommunity(communityId, body);
  saving.value = false;
  if (!result.ok) {
    say(false, result.code === 'Conflict.Concurrency' ? t('error.Conflict.Concurrency') : failText(t, result));
    saveBad.value = true;
    saveNote.value = message.value;
    return;
  }

  say(true, t('admin.done'));
  saveBad.value = false;
  saveNote.value = message.value;
  community.value = result.data;
  form.value = formOf(result.data);
}

// The General form is saved on its own tab and moves the community's version: read the community again. When nothing but the version
// moved, what is typed here stays; when someone else changed a field meanwhile, the form shows what is stored now (a Save with the old
// values would otherwise undo their change without a 409).
async function versionMoved() {
  const result = await getCommunity(communityId);
  if (!result.ok || !community.value) return;
  const before = community.value;
  const same = (['name', 'description', 'slug', 'portalText', 'acceptsRegistrations', 'applicationAlertAddress', 'commentGraceMinutes', 'storageProfile'] as const)
    .every((field) => before[field] === result.data[field]);
  community.value = result.data;
  if (!same) form.value = formOf(result.data);
}

async function publish() {
  if (await guarded(() => publishCommunityTerms(communityId, newTerms.value), t('admin.done'))) {
    newTerms.value = '';
    const result = await getCommunityTerms(communityId);
    if (result.ok) terms.value = result.data;
  }
}

async function grant(a: CommunityApplication) {
  if (await guarded(() => grantApplication(communityId, a.id), t('admin.done'))) {
    applications.value = applications.value.filter((x) => x.id !== a.id);
  }
}

onMounted(load);
</script>

<template>
  <AdminDetailPage :status="status">
    <template v-if="community">
      <h1 tabindex="-1" data-testid="admin-community-title">{{ community.name }}</h1>
      <p class="sub"><RouterLink class="link" to="/admin/communities">{{ t('admin.communities') }}</RouterLink> · {{ community.slug }}</p>
      <p v-if="message" class="adminmsg" :class="{ bad }" role="status" data-testid="admin-message">{{ message }}</p>
      <AdminDetailTabs :tabs="tabs" :wide="['settings', 'groups', 'members', 'questionnaires']" testid="admin-community">
        <template #tab-settings>
          <form class="panel" @submit.prevent>
            <FoldPanel :title="t('shell.settings.section.basics')" open :attention="changed('name', 'description', 'slug', 'portalText', 'acceptsRegistrations', 'applicationAlertAddress', 'caseDetailsInSubject', 'caseTitleInSubject', 'caseContentInMails')">
              <div class="fld srow">
                <div class="slab"><label for="c-name">{{ t('admin.name') }}</label></div>
                <div class="sctl"><input id="c-name" v-model="form.name" class="inp"></div>
              </div>
              <div class="fld srow">
                <div class="slab"><label for="c-desc">{{ t('admin.description') }}</label></div>
                <div class="sctl"><input id="c-desc" v-model="form.description" class="inp"></div>
              </div>
              <div class="fld srow">
                <div class="slab">
                  <label for="c-slug">{{ t('admin.community.slug') }}</label>
                  <p v-if="!sysAdmin" class="hint">{{ t('admin.community.slugHint') }}</p>
                </div>
                <div class="sctl"><input id="c-slug" v-model="form.slug" class="inp" :readonly="!sysAdmin"></div>
              </div>
              <div class="fld srow">
                <div class="slab"><label for="c-portal">{{ t('admin.community.portalText') }}</label></div>
                <div class="sctl"><textarea id="c-portal" v-model="form.portalText" class="inp" rows="4" /></div>
              </div>
              <div class="fld srow swrow">
                <div class="slab"><label for="c-registrations">{{ t('admin.community.registrations') }}</label></div>
                <div class="sctl"><SwitchControl id="c-registrations" v-model="form.acceptsRegistrations" :label="t('admin.community.registrations')" testid="community-registrations" /></div>
              </div>
              <div class="fld srow">
                <div class="slab">
                  <label for="c-alert-address">{{ t('admin.community.alertAddress') }}</label>
                  <p class="hint">{{ t('admin.community.alertAddressHint') }}</p>
                </div>
                <div class="sctl"><input id="c-alert-address" v-model="form.applicationAlertAddress" class="inp" type="email" maxlength="200" data-testid="community-alert-address"></div>
              </div>
              <div class="fld srow swrow">
                <div class="slab">
                  <label for="c-case-details">{{ t('admin.community.caseDetails') }}</label>
                  <p class="hint">{{ t('admin.community.caseDetailsHint') }}</p>
                </div>
                <div class="sctl"><SwitchControl id="c-case-details" v-model="form.caseDetailsInSubject" :label="t('admin.community.caseDetails')" testid="community-case-details" /></div>
              </div>
              <div class="fld srow swrow">
                <div class="slab">
                  <label for="c-case-title">{{ t('admin.community.caseTitle') }}</label>
                  <p class="hint">{{ t('admin.community.caseTitleHint') }}</p>
                </div>
                <div class="sctl"><SwitchControl id="c-case-title" v-model="form.caseTitleInSubject" :label="t('admin.community.caseTitle')" testid="community-case-title" /></div>
              </div>
              <div class="fld srow swrow">
                <div class="slab">
                  <label for="c-case-content">{{ t('admin.community.caseContent') }}</label>
                  <p class="hint">{{ t('admin.community.caseContentHint') }}</p>
                </div>
                <div class="sctl"><SwitchControl id="c-case-content" v-model="form.caseContentInMails" :label="t('admin.community.caseContent')" testid="community-case-content" /></div>
              </div>
              <div class="fld srow">
                <div class="slab"><label for="c-summary-template">{{ t('admin.system.summaryTemplate') }}</label><p class="hint">{{ t('admin.community.templateOverrideHint') }}</p></div>
                <div class="sctl"><textarea id="c-summary-template" v-model="form.summaryTemplate" class="inp" rows="2" maxlength="500" data-testid="community-summary-template" /></div>
              </div>
              <div class="fld srow">
                <div class="slab"><label for="c-title-template">{{ t('admin.system.titleTemplate') }}</label><p class="hint">{{ t('admin.community.templateOverrideHint') }}</p></div>
                <div class="sctl"><textarea id="c-title-template" v-model="form.titleTemplate" class="inp" rows="2" maxlength="500" data-testid="community-title-template" /></div>
              </div>
              <p class="hint pad">{{ t('admin.system.templateNote') }}</p>
            </FoldPanel>
            <FoldPanel :title="t('shell.settings.section.cases')" :attention="changed('storageProfile', 'topographyValueSet', 'slideScan', 'showCaseType', 'showSubtitle')">
              <div class="fld srow swrow">
                <div class="slab">
                  <label for="c-slide-scan">{{ t('shell.settings.slideScan.label') }}</label>
                  <p class="hint">{{ t('admin.community.slideScanHint') }}</p>
                </div>
                <div class="sctl">
                  <SwitchControl
                    id="c-slide-scan" v-model="form.slideScan" :label="t('shell.settings.slideScan.label')" :on-text="t('shell.settings.slideScan.on')" :off-text="t('shell.settings.slideScan.off')"
                    testid="community-slide-scan"
                  />
                </div>
              </div>
              <div class="fld srow swrow">
                <div class="slab">
                  <label for="c-show-case-type">{{ t('admin.community.showCaseType') }}</label>
                  <p class="hint">{{ t('admin.community.showCaseTypeHint') }}</p>
                </div>
                <div class="sctl">
                  <SwitchControl id="c-show-case-type" v-model="form.showCaseType" :label="t('admin.community.showCaseType')" testid="community-show-case-type" />
                </div>
              </div>
              <div class="fld srow swrow">
                <div class="slab">
                  <label for="c-show-subtitle">{{ t('admin.community.showSubtitle') }}</label>
                  <p class="hint">{{ t('admin.community.showSubtitleHint') }}</p>
                </div>
                <div class="sctl">
                  <SwitchControl id="c-show-subtitle" v-model="form.showSubtitle" :label="t('admin.community.showSubtitle')" testid="community-show-subtitle" />
                </div>
              </div>
              <div v-if="sysAdmin && (community.storageProfiles.length > 1 || storageNotConfigured)" class="fld srow">
                <div class="slab">
                  <label for="c-storage">{{ t('admin.community.storage') }}</label>
                  <p class="hint">{{ t('admin.community.storageHint') }}</p>
                </div>
                <div class="sctl">
                  <select id="c-storage" v-model="form.storageProfile" class="inp" :disabled="!sysAdmin" data-testid="community-storage">
                    <option value="">{{ t('admin.community.storageDefault') }}</option>
                    <option v-for="profile in community.storageProfiles" :key="profile" :value="profile">{{ profile }}</option>
                    <option v-if="storageNotConfigured" :value="community.storageProfile!">{{ community.storageProfile }} ({{ t('admin.community.storageGone') }})</option>
                  </select>
                </div>
              </div>
              <div class="fld srow">
                <div class="slab">
                  <label for="c-topography-set">{{ t('shell.settings.valueSets.topography') }}</label>
                  <p class="hint">{{ valueSets.length === 0 ? t('shell.settings.valueSets.notLoaded') : t('admin.community.valueSets.topographyHint') }}</p>
                </div>
                <div class="sctl">
                  <select id="c-topography-set" v-model="form.topographyValueSet" class="inp" :disabled="valueSets.length === 0" data-testid="community-topography-set">
                    <option v-for="option in setOptions('topography')" :key="option.value" :value="option.value">{{ option.label }}</option>
                  </select>
                </div>
              </div>
            </FoldPanel>
            <FoldPanel :title="t('shell.settings.section.comments')" :attention="changed('graceValue', 'graceUnit', 'morphologyValueSet', 'morphology')">
              <div class="fld srow">
                <div class="slab">
                  <label for="c-grace">{{ t('admin.community.grace') }}</label>
                  <p class="hint">{{ t('admin.community.graceHint') }}</p>
                </div>
                <div class="sctl">
                  <div class="inl">
                    <input id="c-grace" v-model="form.graceValue" class="inp narrow" type="number" min="0" :readonly="!sysAdmin" data-testid="community-grace">
                    <select v-model="form.graceUnit" class="inp narrow" :disabled="!sysAdmin" :aria-label="t('admin.community.graceUnit')" data-testid="community-grace-unit">
                      <option value="minutes">{{ t('admin.community.minutes') }}</option>
                      <option value="hours">{{ t('admin.community.hours') }}</option>
                    </select>
                  </div>
                </div>
              </div>
              <div class="fld srow">
                <div class="slab">
                  <label for="c-morphology-set">{{ t('shell.settings.valueSets.morphology') }}</label>
                  <p class="hint">{{ valueSets.length === 0 ? t('shell.settings.valueSets.notLoaded') : t('admin.community.valueSets.morphologyHint') }}</p>
                </div>
                <div class="sctl">
                  <select id="c-morphology-set" v-model="form.morphologyValueSet" class="inp" :disabled="valueSets.length === 0" data-testid="community-morphology-set">
                    <option v-for="option in setOptions('morphology')" :key="option.value" :value="option.value">{{ option.label }}</option>
                  </select>
                </div>
              </div>
              <div v-for="type in caseCommentTypes" :key="type" class="fld srow">
                <div class="slab">
                  <label :for="`c-morph-${type}`">{{ t('shell.settings.morphology.label', { type: t(commentTypeKeys[type]) }) }}</label>
                  <p class="hint">{{ t('admin.community.valueSets.fieldHint') }}</p>
                </div>
                <div class="sctl">
                  <select :id="`c-morph-${type}`" v-model="form.morphology[type]" class="inp narrow" :data-testid="`community-morphology-${type}`">
                    <option value="inherit">{{ t('admin.community.valueSets.defaultOff') }}</option>
                    <option value="on">{{ t('shell.settings.morphology.on') }}</option>
                    <option value="off">{{ t('shell.settings.morphology.off') }}</option>
                  </select>
                </div>
              </div>
            </FoldPanel>
            <StickySaveBar
              :dirty="dirty" :saving="saving" :message="saveNote" :failed="saveBad" save-testid="community-save" cancel-testid="community-cancel"
              message-testid="community-save-message" @save="save" @cancel="cancel"
            />
          </form>
          <div class="panel">
            <FoldPanel :title="t('shell.settings.section.tasks')">
              <CommunityTaskSettings :community-id="communityId" :settings="community.tasks" @saved="versionMoved" />
            </FoldPanel>
            <FoldPanel :title="t('admin.community.terms')">
              <p v-if="terms.length === 0" class="sub" data-testid="terms-none">{{ t('admin.community.noTerms') }}</p>
              <p v-else data-testid="terms-current">{{ t('admin.community.termsVersion', { n: terms[0]!.version }) }}: {{ terms[0]!.text.slice(0, 200) }}</p>
              <textarea v-model="newTerms" class="inp" rows="4" :aria-label="t('admin.community.newTerms')" />
              <div class="adminrow"><button type="button" class="sbtn" :disabled="!newTerms.trim()" data-testid="terms-publish" @click="publish">{{ t('admin.community.publishTerms') }}</button></div>
            </FoldPanel>
          </div>
        </template>
        <template #tab-groups="{ active }">
          <!-- R17: built like the Members tab: AdminGrid on the one admin groups list, narrowed to this community (server side search, sort and paging). -->
          <AdminGrid
            v-if="active" :title="t('admin.groups')" :columns="groupColumns" :load="loadGroups" testid="community-groups" default-sort="name" :endless="false"
            query-prefix="g" heading="h2" :row-link="(g: AdminGroupRow) => `/admin/groups/${g.id}`" class="mgrid"
          >
            <template #cell-mode="{ row }">{{ row.membershipMode === 'Own' ? t('admin.group.own') : t('admin.group.inherit') }}</template>
            <template #cell-members="{ row }">{{ row.memberCount }}</template>
            <template #actions>
              <RouterLink class="abtn adm" :to="{ path: '/admin/groups/new', query: { community: communityId } }" data-testid="community-new-group">{{ t('admin.group.new') }}</RouterLink>
            </template>
          </AdminGrid>
        </template>
        <template #tab-members="{ active }">
          <MembershipGrid v-if="active" view="communityMembers" :owner-id="communityId" testid="community-members" />
        </template>
        <template #tab-applications>
          <p v-if="applications.length === 0" class="sub" data-testid="no-applications">{{ t('admin.empty') }}</p>
          <div v-else class="tscroll">
            <table class="admintable" data-testid="community-applications">
              <thead><tr><th scope="col">{{ t('admin.user.userName') }}</th><th scope="col">{{ t('admin.user.name') }}</th><th scope="col">{{ t('admin.community.message') }}</th><th scope="col" /></tr></thead>
              <tbody>
                <tr v-for="a in applications" :key="a.id">
                  <td>{{ a.userName }}</td>
                  <td>{{ [a.firstName, a.familyName].filter(Boolean).join(' ') }}</td>
                  <td>{{ a.message }}</td>
                  <td><button type="button" class="sbtn pri sm" :disabled="!a.canBeGranted" @click="grant(a)">{{ t('admin.community.approve') }}</button></td>
                </tr>
              </tbody>
            </table>
          </div>
        </template>
        <template #tab-questionnaires="{ active }"><CommunityQuestionnairesTab v-if="active" :community-id="communityId" @saved="versionMoved" /></template>
      </AdminDetailTabs>
    </template>
  </AdminDetailPage>
</template>

<style scoped>
.newgroup { margin: 12px 0 0; }
</style>
