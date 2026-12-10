<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { searchUsers, type AdminUser } from '../api/admin';
import { ensureTwoFactor } from '../account/stepUp';
import { createApiToken, listApiScopes, listApiTokens, revokeApiToken, type ApiScope, type ApiTokenRow, type CreatedApiToken } from '../api/apiTokens';
import { errorMessageKey } from '../account/errorMessages';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import CopyButton from '../components/CopyButton.vue';
import ModalDialog from '../components/ModalDialog.vue';
import SystemApiTokenUsage from './SystemApiTokenUsage.vue';
import { formatShortDate, formatShortDateTime } from '../i18n/formatDate';
import type { Locale } from '../i18n/locale';

// TOKEN1, TOKEN2: API tokens (system admins). The list of everyone's tokens with Revoke, the create dialog (name, the account it acts as, scopes as checkboxes, expiry) and the
// show-once dialog. The secret lives only in `created`, in this component's state: it is never put in the route, a store or localStorage, and it is
// dropped when the dialog is closed. The dialog closes only through "I have stored it". The server decides every call.
const { t, locale } = useI18n();
const status = ref<'loading' | 'ready' | 'error'>('loading');
const tokens = ref<ApiTokenRow[]>([]);
const scopes = ref<ApiScope[]>([]);
const includeRevoked = ref(false);
const revoking = ref<ApiTokenRow | null>(null);
const actionErrorKey = ref('');

const creating = ref(false);
const name = ref('');
const chosen = ref(new Set<string>());
const expiry = ref<'30' | '90' | '365' | 'none'>('90');
const actsAs = ref<'me' | 'other'>('me');
const accountText = ref('');
const candidates = ref<AdminUser[]>([]);
const searched = ref(false);
const accountId = ref('');
const submitting = ref(false);
const createErrorKey = ref('');
const created = ref<CreatedApiToken | null>(null);

// The texts of the known scopes and areas, written out so the key check sees every one of them; a scope this page does not know yet shows its name.
const scopeKeys: Readonly<Record<string, string>> = {
  'questionnaires:read': 'admin.apiTokens.scope.questionnaires_read',
  'questionnaires:write': 'admin.apiTokens.scope.questionnaires_write',
  'community-questionnaires:read': 'admin.apiTokens.scope.community-questionnaires_read',
  'community-questionnaires:write': 'admin.apiTokens.scope.community-questionnaires_write',
  'community-value-sets:read': 'admin.apiTokens.scope.community-value-sets_read',
  'community-value-sets:write': 'admin.apiTokens.scope.community-value-sets_write',
  'cases:read': 'admin.apiTokens.scope.cases_read',
  'cases:write': 'admin.apiTokens.scope.cases_write',
  'comments:write': 'admin.apiTokens.scope.comments_write',
};
const areaKeys: Readonly<Record<string, string>> = {
  questionnaires: 'admin.apiTokens.area.questionnaires',
  'community-questionnaires': 'admin.apiTokens.area.community-questionnaires',
  'community-value-sets': 'admin.apiTokens.area.community-value-sets',
  cases: 'admin.apiTokens.area.cases',
  comments: 'admin.apiTokens.area.comments',
};
const stateKeys: Readonly<Record<string, string>> = {
  Active: 'admin.apiTokens.state.Active',
  Expired: 'admin.apiTokens.state.Expired',
  Revoked: 'admin.apiTokens.state.Revoked',
  Dormant: 'admin.apiTokens.state.Dormant',
};
const scopeTitle = (list: readonly string[]) => list.map((scope) => `${scopeLabel(scope)}: ${scopeText(scope)}`).join('\n');
const openScopes = ref(new Set<string>());
function toggleScopes(id: string) {
  const next = new Set(openScopes.value);
  if (!next.delete(id)) next.add(id);
  openScopes.value = next;
}

const scopeText = (scope: string) => {
  const key = scopeKeys[scope];
  return key ? t(key) : scope;
};
const areaText = (area: string) => {
  const key = areaKeys[area];
  return key ? t(key) : area;
};
// A readable chip text: "Cases: Write"; the raw scope stays in the tooltip.
const scopeLabel = (scope: string) => {
  const [area = '', action = ''] = scope.split(':');
  if (action === 'read') return `${areaText(area)}: ${t('admin.apiTokens.action.read')}`;
  return action === 'write' ? `${areaText(area)}: ${t('admin.apiTokens.action.write')}` : scope;
};
const stateText = (state: string) => {
  const key = stateKeys[state];
  return key ? t(key) : state;
};

// The scopes grouped by area, read and write side by side.
interface Area { area: string; read?: ApiScope; write?: ApiScope; other: ApiScope[] }

const areas = computed(() => {
  const byArea = new Map<string, Area>();
  for (const scope of scopes.value) {
    const [area = '', action = ''] = scope.name.split(':');
    const entry: Area = byArea.get(area) ?? { area, other: [] };
    if (action === 'read') entry.read = scope;
    else if (action === 'write') entry.write = scope;
    else entry.other.push(scope);
    byArea.set(area, entry);
  }

  return [...byArea.values()];
});

const canCreate = computed(() => name.value.trim().length > 0 && chosen.value.size > 0 && !submitting.value && (actsAs.value === 'me' || accountId.value !== ''));
const isAdmin = (user: AdminUser) => user.roles.includes('Admin');
const personName = (user: AdminUser) => [user.firstName, user.familyName].filter(Boolean).join(' ') || user.userName;

function lastUsed(iso: string | null): string {
  if (!iso) return t('admin.apiTokens.never');
  const ago = Date.now() - Date.parse(iso);
  if (ago < 5 * 60_000) return t('admin.apiTokens.withinFive');
  const format = new Intl.RelativeTimeFormat(locale.value === 'en' ? 'en-GB' : locale.value, { numeric: 'auto' });
  const minutes = Math.round(ago / 60_000);
  if (minutes < 60) return format.format(-minutes, 'minute');
  const hours = Math.round(minutes / 60);
  if (hours < 24) return format.format(-hours, 'hour');
  return format.format(-Math.round(hours / 24), 'day');
}

const expires = (iso: string | null) => (iso ? formatShortDate(iso, locale.value as Locale) : t('admin.apiTokens.noExpiry'));

async function load() {
  const [list, catalog] = await Promise.all([listApiTokens(includeRevoked.value), listApiScopes()]);
  if (list.ok && catalog.ok) {
    tokens.value = list.data;
    scopes.value = catalog.data;
    status.value = 'ready';
  } else {
    status.value = 'error';
  }
}

async function reload() {
  const list = await listApiTokens(includeRevoked.value);
  if (list.ok) tokens.value = list.data;
}

async function toggleRevoked() {
  includeRevoked.value = !includeRevoked.value;
  await reload();
}

// ADMIN2FA2: creating a token is a sensitive function; the 2FA check is made when the dialog would open.
async function openCreate() {
  if (!(await ensureTwoFactor())) return;
  name.value = '';
  chosen.value = new Set();
  expiry.value = '90';
  actsAs.value = 'me';
  accountText.value = '';
  candidates.value = [];
  searched.value = false;
  accountId.value = '';
  createErrorKey.value = '';
  creating.value = true;
}

// The accounts that can act, the same list as Admin > Users; the server judges the choice again when the token is made.
async function searchAccounts() {
  accountId.value = '';
  const result = await searchUsers({ page: 1, pageSize: 8, sort: 'name', desc: false, search: accountText.value.trim(), filter: 'active', extra: '' });
  candidates.value = result.ok ? result.data.items : [];
  searched.value = true;
}

// Ticking write ticks read next to it (the page's convenience; the server treats them as separate scopes), and both can be unticked again.
function tick(scope: ApiScope, on: boolean) {
  const next = new Set(chosen.value);
  if (on) {
    next.add(scope.name);
    const [area = '', action = ''] = scope.name.split(':');
    if (action === 'write' && scopes.value.some((s) => s.name === `${area}:read`)) next.add(`${area}:read`);
  } else {
    next.delete(scope.name);
  }

  chosen.value = next;
}

async function submit() {
  if (!canCreate.value) return;
  submitting.value = true;
  createErrorKey.value = '';
  const result = await createApiToken({
    name: name.value.trim(),
    scopes: [...chosen.value],
    expiresInDays: expiry.value === 'none' ? null : Number(expiry.value),
    accountId: actsAs.value === 'other' ? accountId.value : null,
  });
  submitting.value = false;
  if (!result.ok) {
    createErrorKey.value = errorMessageKey(result);
    return;
  }

  creating.value = false;
  created.value = result.data;
  await reload();
}

function stored() {
  created.value = null;
}

async function confirmRevoke() {
  const row = revoking.value;
  revoking.value = null;
  if (!row) return;
  actionErrorKey.value = '';
  const result = await revokeApiToken(row.id);
  if (!result.ok && result.status !== 404) {
    actionErrorKey.value = errorMessageKey(result);
    return;
  }

  await reload();
}

onMounted(load);
</script>

<template>
  <section class="gcard" data-testid="system-api-tokens">
    <div class="shead">
      <h2>{{ t('admin.apiTokens.title') }}</h2>
      <label class="check"><input type="checkbox" :checked="includeRevoked" data-testid="tokens-show-revoked" @change="toggleRevoked"> {{ t('admin.apiTokens.showRevoked') }}</label>
      <button type="button" class="sbtn pri" data-testid="tokens-create" @click="openCreate">{{ t('admin.apiTokens.create') }}</button>
    </div>
    <p class="intro">{{ t('admin.apiTokens.intro') }}</p>
    <p v-if="status === 'error'" class="note bad" role="alert">{{ t('common.error.generic') }}</p>
    <p v-else-if="status === 'loading'" class="sub" aria-busy="true">{{ t('common.loading') }}</p>
    <template v-else>
      <p v-if="actionErrorKey" class="note bad" role="alert">{{ t(actionErrorKey) }}</p>
      <p v-if="tokens.length === 0" class="intro" data-testid="tokens-empty">{{ t('admin.apiTokens.empty') }}</p>
      <div v-else class="scrollx">
        <table class="admintable" data-testid="tokens-table">
          <thead>
            <tr>
              <th scope="col">{{ t('admin.apiTokens.col.name') }}</th>
              <th scope="col">{{ t('admin.apiTokens.col.token') }}</th>
              <th scope="col">{{ t('admin.apiTokens.col.scopes') }}</th>
              <th scope="col">{{ t('admin.apiTokens.col.actsAs') }}</th>
              <th scope="col">{{ t('admin.apiTokens.col.createdBy') }}</th>
              <th scope="col">{{ t('admin.apiTokens.col.created') }}</th>
              <th scope="col">{{ t('admin.apiTokens.col.expires') }}</th>
              <th scope="col">{{ t('admin.apiTokens.col.lastUsed') }}</th>
              <th scope="col">{{ t('admin.apiTokens.col.state') }}</th>
              <th scope="col"><span class="sr-only">{{ t('admin.apiTokens.revoke') }}</span></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="row in tokens" :key="row.id" :class="{ dim: row.state === 'Revoked' || row.state === 'Expired' }" :data-token="row.id" data-testid="token-row">
              <td class="tname"><b>{{ row.name }}</b></td>
              <td class="mono nw" data-testid="token-prefix">{{ row.displayPrefix }}…</td>
              <td data-testid="token-scopes">
                <!-- REVIEW2: only the count in the table; the list is the tooltip (mouse) and opens under the count on a tap (touch). -->
                <button type="button" class="linkbtn nw" :title="scopeTitle(row.scopes)" :aria-expanded="openScopes.has(row.id)" data-testid="token-scope-count" @click="toggleScopes(row.id)">{{ t('admin.apiTokens.scopeCount', { count: row.scopes.length }) }}</button>
                <ul v-if="openScopes.has(row.id)" class="scopelist" data-testid="token-scope-list"><li v-for="scope in row.scopes" :key="scope">{{ scopeLabel(scope) }}</li></ul>
              </td>
              <td class="nw" data-testid="token-acts-as">{{ row.actsAs.displayName ?? '–' }}</td>
              <td class="nw">{{ row.createdBy.displayName ?? '–' }}</td>
              <td class="nowrap-date">{{ formatShortDateTime(row.createdOn, locale as Locale) }}</td>
              <td class="nowrap-date">{{ expires(row.expiresOn) }}</td>
              <td class="nw" data-testid="token-last-used">{{ lastUsed(row.lastUsedOn) }}</td>
              <td class="nw" data-testid="token-state" :title="row.state === 'Dormant' ? t('admin.apiTokens.stateDormantHint') : undefined">{{ stateText(row.state) }}</td>
              <td class="nw">
                <button v-if="row.state !== 'Revoked'" type="button" class="sbtn dng sm" data-testid="token-revoke" @click="revoking = row">{{ t('admin.apiTokens.revoke') }}</button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </template>

    <SystemApiTokenUsage />

    <ModalDialog v-if="creating" :title="t('admin.apiTokens.createTitle')" @close="creating = false">
      <form class="tform" data-testid="token-form" @submit.prevent="submit">
        <div class="field">
          <div class="lbl"><label for="token-name">{{ t('admin.apiTokens.name') }}</label><span class="hint">{{ t('admin.apiTokens.nameHint') }}</span></div>
          <input id="token-name" v-model="name" class="inp" type="text" maxlength="60" autocomplete="off" data-testid="token-name">
        </div>
        <fieldset class="field">
          <legend>{{ t('admin.apiTokens.actsAsLabel') }}</legend>
          <div class="inline">
            <label><input v-model="actsAs" type="radio" value="me" data-testid="acts-as-me"> {{ t('admin.apiTokens.actsAsMe') }}</label>
            <label><input v-model="actsAs" type="radio" value="other" data-testid="acts-as-other"> {{ t('admin.apiTokens.actsAsOther') }}</label>
          </div>
          <template v-if="actsAs === 'other'">
            <div class="find">
              <input v-model="accountText" class="inp" type="search" maxlength="100" autocomplete="off" :aria-label="t('admin.apiTokens.accountSearch')" :placeholder="t('admin.apiTokens.accountSearch')" data-testid="acts-as-search" @keydown.enter.prevent="searchAccounts">
              <button type="button" class="sbtn" data-testid="acts-as-find" @click="searchAccounts">{{ t('admin.apiTokens.accountFind') }}</button>
            </div>
            <p v-if="searched && candidates.length === 0" class="hint" data-testid="acts-as-none">{{ t('admin.apiTokens.accountNone') }}</p>
            <label v-for="user in candidates" :key="user.id" class="cand">
              <input v-model="accountId" type="radio" :value="user.id" :disabled="isAdmin(user)" :data-testid="`acts-as-${user.id}`">
              {{ personName(user) }} <span class="hint">{{ user.userName }}<template v-if="isAdmin(user)"> · {{ t('admin.apiTokens.accountIsAdmin') }}</template></span>
            </label>
          </template>
        </fieldset>
        <fieldset class="field">
          <legend>{{ t('admin.apiTokens.scopes') }}</legend>
          <p class="hint">{{ t('admin.apiTokens.scopesHint') }}</p>
          <!-- REVIEW2: one row per area, Read and Write as two columns; what a scope allows is its tooltip, so the dialog stays small. -->
          <div class="scopegrid" data-testid="scope-grid">
            <div class="scoperow scopehead" aria-hidden="true"><span /><span>{{ t('admin.apiTokens.action.read') }}</span><span>{{ t('admin.apiTokens.action.write') }}</span></div>
            <div v-for="area in areas" :key="area.area" class="scoperow">
              <span class="scopearea" :title="[area.read, area.write, ...area.other].filter((x): x is ApiScope => !!x).map((x) => `${scopeLabel(x.name)}: ${scopeText(x.name)}`).join('\n')">{{ areaText(area.area) }}</span>
              <span v-for="(scope, i) in [area.read, area.write]" :key="i" class="sc" :title="scope ? scopeText(scope.name) : undefined">
                <input
                  v-if="scope" type="checkbox" :checked="chosen.has(scope.name)" :aria-label="scopeLabel(scope.name)" :data-testid="`scope-${scope.name}`"
                  @change="tick(scope, ($event.target as HTMLInputElement).checked)"
                >
              </span>
              <label v-for="scope in area.other" :key="scope.name" class="sc other" :title="scopeText(scope.name)">
                <input type="checkbox" :checked="chosen.has(scope.name)" :data-testid="`scope-${scope.name}`" @change="tick(scope, ($event.target as HTMLInputElement).checked)">
                {{ scope.name }}
              </label>
            </div>
          </div>
        </fieldset>
        <div class="field">
          <div class="lbl"><label for="token-expiry">{{ t('admin.apiTokens.expiryLabel') }}</label></div>
          <select id="token-expiry" v-model="expiry" class="inp" data-testid="token-expiry">
            <option value="30">{{ t('admin.apiTokens.expiry.30') }}</option>
            <option value="90">{{ t('admin.apiTokens.expiry.90') }}</option>
            <option value="365">{{ t('admin.apiTokens.expiry.365') }}</option>
            <option value="none">{{ t('admin.apiTokens.expiry.none') }}</option>
          </select>
          <p v-if="expiry === 'none'" class="note warn" role="status" data-testid="expiry-warning">{{ t('admin.apiTokens.noExpiryWarning') }}</p>
        </div>
        <p class="hint">{{ actsAs === 'me' ? t('admin.apiTokens.actsAsYou') : t('admin.apiTokens.actsAsThem') }}</p>
        <p v-if="createErrorKey" class="note bad" role="alert" data-testid="token-error">{{ t(createErrorKey) }}</p>
      </form>
      <template #footer="{ close }">
        <button type="button" class="sbtn" data-testid="token-cancel" @click="close()">{{ t('common.cancel') }}</button>
        <button type="button" class="sbtn pri" :disabled="!canCreate" data-testid="token-submit" @click="submit">{{ t('admin.apiTokens.submit') }}</button>
      </template>
    </ModalDialog>

    <ModalDialog v-if="created" persistent :title="t('admin.apiTokens.secretTitle')" @close="stored">
      <div data-testid="token-secret-dialog">
        <p class="note warn" role="status">{{ t('admin.apiTokens.secretNote') }}</p>
        <div class="field">
          <div class="lbl"><label for="token-secret">{{ t('admin.apiTokens.secretLabel') }}</label></div>
          <textarea id="token-secret" class="inp mono" rows="2" readonly :value="created.token" data-testid="token-secret" @focus="($event.target as HTMLTextAreaElement).select()" />
          <div class="copyrow"><CopyButton :text="created.token" :name="t('admin.apiTokens.copyToken')" data-testid="token-copy" /></div>
        </div>
      </div>
      <template #footer="{ close }">
        <button type="button" class="sbtn pri" data-testid="token-stored" @click="close()">{{ t('admin.apiTokens.stored') }}</button>
      </template>
    </ModalDialog>

    <ConfirmDialog
      v-if="revoking" :title="t('admin.apiTokens.revokeTitle')" :message="t('admin.apiTokens.revokeMessage', { name: revoking.name })"
      :confirm-label="t('admin.apiTokens.revoke')" @confirm="confirmRevoke" @cancel="revoking = null"
    />
  </section>
</template>

<style scoped>
.shead { padding: 10px 14px; border-bottom: 1px solid var(--line); display: flex; align-items: center; gap: 14px; }
.shead h2 { margin: 0; margin-right: auto; font-size: 15px; font-weight: 600; }
.shead .check { font-size: 13px; color: var(--text-2); }
.shead .sbtn { margin: 0; }
.intro { margin: 0; padding: 12px 14px; font-size: 13px; color: var(--text-2); }
.scrollx { position: relative; overflow-x: auto; }
.nw { white-space: nowrap; }
.tname { min-width: 9em; }
.mono { font-family: ui-monospace, Consolas, monospace; font-size: 12.5px; }
.dim { color: var(--text-3); }
.linkbtn { background: none; border: 0; padding: 0; font: inherit; color: var(--accent); cursor: pointer; text-align: left; text-decoration: underline dotted; text-underline-offset: 3px; }
.scopelist { margin: 4px 0 0; padding-left: 16px; font-size: 12.5px; color: var(--text-2); }
.tform { display: flex; flex-direction: column; gap: 12px; min-width: 0; }
.tform fieldset { border: 0; padding: 0; margin: 0; min-width: 0; display: flex; flex-direction: column; gap: 6px; }
.tform legend { font-weight: 600; padding: 0; margin-bottom: 4px; }
.tform .inp { max-width: 100%; box-sizing: border-box; }
.tform select.inp { width: 100%; }
.inline { display: flex; flex-wrap: wrap; gap: 4px 18px; }
.hint { margin: 0; color: var(--text-3); font-size: 12.5px; }
.scopegrid { border: 1px solid var(--line); border-radius: 6px; }
.scoperow { display: grid; grid-template-columns: minmax(0, 1fr) 64px 64px; align-items: center; min-height: 36px; padding: 0 8px; }
.scoperow + .scoperow { border-top: 1px solid var(--line); }
.scoperow.scopehead { min-height: 0; padding-top: 4px; font-size: 12px; font-weight: 600; color: var(--text-3); text-align: center; }
.scopearea { font-size: 13.5px; overflow-wrap: anywhere; padding: 4px 0; }
.sc { display: flex; align-items: center; justify-content: center; margin: 0; }
.sc.other { grid-column: 2 / -1; justify-content: flex-start; gap: 6px; }
.sc input { width: 18px; height: 18px; margin: 0; }
#token-secret { width: 100%; box-sizing: border-box; font-size: 13px; resize: none; overflow-wrap: anywhere; word-break: break-all; }
.copyrow { margin-top: 8px; }
.find { display: flex; gap: 8px; }
.find .inp { flex: 1; }
.cand { display: flex; align-items: baseline; gap: 6px; }
</style>
