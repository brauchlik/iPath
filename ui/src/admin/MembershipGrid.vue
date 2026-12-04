<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { errorMessageKey } from '../account/errorMessages';
import { listCommunities, type AdminCommunity, type GridRequest } from '../api/admin';
import {
  communityCandidates, communityChoices, groupCandidates, groupChoices, saveCommunityMembers, saveGroupMembers, saveUserCommunities, saveUserGroups,
  searchCommunityMembers, searchGroupMembers, searchUserCommunities, searchUserGroups,
  type Candidate, type MemberRole, type MembershipMode, type MembershipPage, type MembershipRow, type MemberSaveItem,
} from '../api/memberships';
import type { ApiFailure, ApiResult } from '../api/http';
import { ipathUserKey } from '../content/personCard';
import { isSystemAdmin } from '../session/adminRoles';
import { useSession } from '../session/useSession';
import StickySaveBar from '../components/StickySaveBar.vue';
import AdminGrid, { type GridChip, type GridColumn } from './AdminGrid.vue';
import type { GridHandle } from './gridHandle';
import MembershipAdd, { type AddOption } from './MembershipAdd.vue';
import MembershipAddDialog from './MembershipAddDialog.vue';
import MembershipReason from './MembershipReason.vue';
import { useUnsavedGuard } from './unsavedChanges';
import Icon from '../components/Icon.vue';
import {
  allows, chooseRole, consultantEditable, effective, missingReasons, noChanges, reasonProblem, removeRow, saveItems,
  settleStale, setBanReason, setConsultant, undoRemove, type Changes, type KeyField,
} from './membershipChanges';

// The one membership grid (mockup 14), on AdminGrid, for four views: user > Groups, group > Members, user > Communities and
// community > Members. A view is three settings (the other side, the role set, load and save). One role per row (a radio per role),
// changes to existing rows stay pending while paging, sorting, searching and filtering, and one Save sends the changed rows only, all or
// nothing. A new membership is not a pending row: picking an entry in the add box opens a short dialog (role, Add, Cancel) and Add saves
// that one item at once, so the list, the search and the add box always agree.
// What a row may be set to comes from the server (allowedRoles); nothing here infers rights.
type View = 'userGroups' | 'groupMembers' | 'userCommunities' | 'communityMembers';
const props = withDefaults(
  defineProps<{ view: View; ownerId: string; scopeName?: string; testid?: string; queryPrefix?: string; address?: boolean }>(),
  { scopeName: '', testid: 'mg', queryPrefix: '', address: true },
);
const emit = defineEmits<{ saved: [] }>();
const { t } = useI18n();
const me = useSession().me;

interface ViewSettings {
  keyField: KeyField;
  roles: MemberRole[];
  consultant: boolean;
  rows: 'groups' | 'people';
  defaultSort: string;
  find: (ownerId: string, request: GridRequest) => Promise<ApiResult<MembershipPage>>;
  save: (ownerId: string, items: MemberSaveItem[]) => Promise<ApiResult<void>>;
}

const settings: Record<View, ViewSettings> = {
  userGroups: { keyField: 'groupId', roles: ['Member', 'Moderator', 'Banned'], consultant: true, rows: 'groups', defaultSort: 'group', find: searchUserGroups, save: saveUserGroups },
  groupMembers: { keyField: 'userId', roles: ['Member', 'Moderator', 'Banned'], consultant: true, rows: 'people', defaultSort: 'name', find: searchGroupMembers, save: saveGroupMembers },
  userCommunities: { keyField: 'communityId', roles: ['Member', 'Admin', 'Banned'], consultant: false, rows: 'groups', defaultSort: 'community', find: searchUserCommunities, save: saveUserCommunities },
  communityMembers: { keyField: 'userId', roles: ['Member', 'Admin', 'Banned'], consultant: false, rows: 'people', defaultSort: 'name', find: searchCommunityMembers, save: saveCommunityMembers },
};
const cfg = computed(() => settings[props.view]);
const isGroupRows = computed(() => props.view === 'userGroups');
const isPeople = computed(() => cfg.value.rows === 'people');
const hasConsultant = computed(() => cfg.value.consultant);

const roleLabel = (role: MemberRole) => {
  if (role === 'Member') return t('membership.role.Member');
  if (role === 'Moderator') return t('membership.role.Moderator');
  if (role === 'Admin') return t('membership.role.Admin');
  return t('membership.role.Banned');
};

const title = computed(() => {
  if (props.view === 'userGroups') return t('admin.groups');
  if (props.view === 'userCommunities') return t('admin.communities');
  return t('admin.members');
});

const columns = computed<GridColumn[]>(() => {
  const side: GridColumn[] =
    props.view === 'userGroups'
      ? [{ key: 'group', label: t('admin.group.one'), sortable: true }, { key: 'community', label: t('admin.communityLabel'), sortable: true }]
      : props.view === 'userCommunities'
        ? [{ key: 'community', label: t('admin.communityLabel'), sortable: true }]
        : [{ key: 'name', label: t('membership.user'), sortable: true }, { key: 'organisation', label: t('admin.user.institution'), sortable: true, hidePhone: true }];
  const roles = cfg.value.roles.map((r) => ({ key: `role-${r}`, label: roleLabel(r), cls: r === 'Banned' ? 'c ban' : 'c' }));
  const consultant = hasConsultant.value ? [{ key: 'consultant', label: t('membership.consultant'), sortable: true, cls: 'c cons' }] : [];
  return [...side, ...roles, ...consultant, { key: 'actions', label: '', cls: 'c act' }];
});

const chips = computed<GridChip[]>(() => {
  const all = { key: 'all', label: t('admin.chip.all') };
  const member = { key: 'member', label: t('membership.chip.member') };
  const banned = { key: 'banned', label: t('admin.chip.banned') };
  if (props.view === 'userGroups' || props.view === 'groupMembers') {
    const group = [all, member, { key: 'moderator', label: t('membership.chip.moderator') }, banned, { key: 'consultant', label: t('membership.chip.consultant') }];
    return props.view === 'groupMembers' ? [...group, { key: 'inherited', label: t('membership.chip.inherited') }] : group;
  }

  return [all, member, { key: 'admin', label: t('admin.chip.admin') }, banned];
});

const grid = ref<(GridHandle & { firstPage: () => void; showOnly: (search: string) => void }) | null>(null);
const changes = ref<Changes>(noChanges);
const mode = ref<MembershipMode | null>(null);
const canAdd = ref(true);
const communities = ref<AdminCommunity[]>([]);
const community = ref('');
const message = ref('');
const failed = ref(false);
const saving = ref(false);
const attempted = ref(false);
const count = computed(() => changes.value.size);
useUnsavedGuard(count);
const canAll = ref(false);

let loaded: MembershipRow[] | null = [];
const names = new Map<string, string>();

async function load(request: GridRequest) {
  const result = await cfg.value.find(props.ownerId, request);
  if (!result.ok) return { ok: false as const };
  mode.value = result.data.membershipMode ?? null;
  canAdd.value = result.data.canAdd ?? true;
  canAll.value = result.data.canSearchAllUsers ?? false;
  const server = result.data.items;
  loaded = server;
  for (const r of server) names.set(r.id, rowName(r));
  return { ok: true as const, items: server, total: result.data.totalCount };
}

const stateOf = (row: MembershipRow) => effective(changes.value, row);
const isChanged = (row: MembershipRow) => changes.value.has(row.id);
const readOnly = (row: MembershipRow) => row.allowedRoles.length === 0;
const inherit = (row: MembershipRow) => (row.membershipMode ?? mode.value) === 'Inherit';
const fullName = (row: MembershipRow) => [row.firstName, row.familyName].filter(Boolean).join(' ');
const rowClass = (row: MembershipRow) =>
  [isChanged(row) ? 'changed' : '', stateOf(row).role === null ? 'none' : '', inherit(row) ? 'inh' : '', readOnly(row) ? 'ro' : ''].filter(Boolean).join(' ') || undefined;
const rowLink = (row: MembershipRow) => {
  if (props.view === 'userGroups') return `/admin/groups/${row.id}`;
  if (props.view === 'userCommunities') return `/admin/communities/${row.id}`;
  return isSystemAdmin(me.value) ? `/admin/users/${row.id}` : null;
};
const rowName = (row: MembershipRow) => row.name ?? row.userName ?? '';
const consultantHint = (row: MembershipRow) => (!row.consultantAvailable || !row.canEditConsultant ? t('membership.consultantUnavailable') : '');
const problem = (row: MembershipRow) => reasonProblem(stateOf(row));

const update = (next: Changes) => {
  changes.value = next;
  message.value = '';
  addedNote.value = '';
};
const choose = (row: MembershipRow, role: MemberRole) => update(chooseRole(changes.value, row, role));
const remove = (row: MembershipRow) => update(removeRow(changes.value, row));
const undo = (row: MembershipRow) => update(undoRemove(changes.value, row));
const toggleConsultant = (row: MembershipRow, on: boolean) => update(setConsultant(changes.value, row, on));
const typeReason = (row: MembershipRow, text: string) => update(setBanReason(changes.value, row, text));

function cancel() {
  changes.value = noChanges;
  message.value = '';
  attempted.value = false;
  void grid.value?.reload();
}

async function settle(failure: ApiFailure) {
  const ext = failure.extensions ?? {};
  const key = props.view === 'userGroups' || props.view === 'userCommunities' ? ext.scopeId : ext.userId;
  const staleId = typeof key === 'string' ? key : null;
  const name = (staleId && names.get(staleId)) || '';
  if (name) message.value = t('membership.staleRow', { name });
  changes.value = settleStale(changes.value, staleId, null);
  loaded = null;
  await grid.value?.reload();
  if (loaded === null) {
    message.value = t('common.error.generic');
    return;
  }

  changes.value = settleStale(changes.value, null, loaded);
}

async function save() {
  attempted.value = true;
  if (missingReasons(changes.value).length > 0) {
    failed.value = true;
    message.value = t('membership.reasonNeeded');
    return;
  }

  saving.value = true;
  const result = await cfg.value.save(props.ownerId, saveItems(changes.value, cfg.value.keyField, hasConsultant.value));
  saving.value = false;
  if (!result.ok) {
    failed.value = true;
    message.value = t(errorMessageKey(result));
    if (result.code === 'Membership.Stale') await settle(result);
    return;
  }

  changes.value = noChanges;
  attempted.value = false;
  failed.value = false;
  message.value = t('membership.saved');
  await grid.value?.reload();
  emit('saved');
}

const person = (c: Candidate): AddOption => ({
  key: c.userId,
  label: [c.firstName, c.familyName].filter(Boolean).join(' ') || c.userName || t(ipathUserKey),
  detail: [c.userName, c.organisation].filter(Boolean).join(' · '),
  state: c.banned ? 'banned' : c.listed ? 'listed' : 'ok',
  data: c,
});

type Found = { ok: true; options: AddOption[] } | ApiFailure;
const pick = <T,>(result: ApiResult<T>, options: (data: T) => AddOption[]): Found => (result.ok ? { ok: true, options: options(result.data) } : result);

async function find(text: string, allUsers: boolean): Promise<Found> {
  if (props.view === 'userGroups') {
    return pick(await groupChoices(props.ownerId, text), (list) =>
      list.map((g) => ({
        key: g.groupId, label: g.name, detail: g.communityName, data: g,
        state: g.banned ? 'banned' : g.listed ? 'listed' : g.membershipMode === 'Inherit' ? 'inherit' : 'ok',
      })));
  }

  if (props.view === 'userCommunities') {
    return pick(await communityChoices(props.ownerId, text), (list) =>
      list.map((c) => ({ key: c.communityId, label: c.name, detail: '', data: c, state: c.banned ? 'banned' : c.listed ? 'listed' : 'ok' })));
  }

  const result = props.view === 'groupMembers' ? await groupCandidates(props.ownerId, text, allUsers) : await communityCandidates(props.ownerId, text);
  return pick(result, (list) => list.map(person));
}

// The entry picked in the add box, waiting in the dialog. What is added and who it is for come from the option; the role is chosen there.
const picked = ref<AddOption | null>(null);
const adding = ref(false);
const addError = ref('');
// "<name> added." above the list; the save bar shows no confirmation while other edits are pending, so this has its own line.
const addedNote = ref('');
const addRoles = computed(() => cfg.value.roles.filter((r) => r !== 'Banned').map((role) => ({ role, label: roleLabel(role) })));
// A group whose members come from its community takes a new entry as Moderator only (today's rule, shown in the dialog).
const inheritAdd = computed(() => props.view === 'groupMembers' && mode.value === 'Inherit');

function openAdd(option: AddOption) {
  addError.value = '';
  picked.value = option;
}

function closeAdd() {
  picked.value = null;
  addError.value = '';
}

// Saves this one item and nothing else: the pending edits of other rows are neither sent nor dropped (they stay in `changes`; a stale
// refusal of this item does not touch them either).
async function addNow(role: MemberRole, consultant: boolean) {
  const option = picked.value;
  if (!option || adding.value) return;
  const item: MemberSaveItem = { [cfg.value.keyField]: option.key, role, banReason: null, expectedRole: null };
  if (hasConsultant.value) {
    item.consultant = consultant;
    item.expectedConsultant = false;
  }

  adding.value = true;
  addError.value = '';
  const result = await cfg.value.save(props.ownerId, [item]);
  adding.value = false;
  if (!result.ok) {
    // Someone else changed this row first (409): say so in the bar and show the list as it is now. Any other refusal stays in the dialog.
    if (result.code === 'Membership.Stale') {
      picked.value = null;
      failed.value = true;
      message.value = t(errorMessageKey(result));
      await grid.value?.reload();
    } else {
      addError.value = t(errorMessageKey(result));
    }

    return;
  }

  picked.value = null;
  failed.value = false;
  addedNote.value = t('membership.add.done', { name: option.label });
  // The one rule for all four views: the list is filtered to the entry just added (search = its name, chip All, no community filter), so it is on the
  // first page whatever filter was set before. The person's own user name is searched first; an address-like name is not searched for everyone, then the family name.
  community.value = '';
  grid.value?.showOnly(listSearchOf(option));
  emit('saved');
}

function listSearchOf(option: AddOption): string {
  if (!isPeople.value) return option.label;
  const c = option.data as Candidate;
  return c.userName && !c.userName.includes('@') ? c.userName : (c.familyName ?? c.firstName ?? c.userName ?? option.label);
}

const addPlaceholder = computed(() => {
  if (props.view === 'userGroups') return t('membership.add.group');
  if (props.view === 'userCommunities') return t('membership.add.community');
  return t('membership.add.user');
});
const minLength = computed(() => (isPeople.value ? 3 : 1));
const allUsersLabel = computed(() => (props.view === 'groupMembers' && canAll.value ? t('membership.add.allUsers', { scope: props.scopeName || t('admin.communityLabel') }) : undefined));
const addable = computed(() => props.view !== 'groupMembers' || canAdd.value);

onMounted(async () => {
  if (!isGroupRows.value) return;
  const list = await listCommunities();
  if (list.ok) communities.value = list.data;
});
</script>

<template>
  <AdminGrid
    ref="grid" :title="title" :columns="columns" :load="load" :testid="testid" :chips="chips" :default-sort="cfg.defaultSort"
    :row-class="rowClass" :endless="false" :address="address" :query-prefix="queryPrefix" heading="h2"
    :search-placeholder="isPeople ? t('membership.searchHint') : t('admin.search')" class="mgrid"
  >
    <template #actions>
      <select
        v-if="isGroupRows" v-model="community" class="mgfilter" :aria-label="t('admin.communityLabel')" :data-testid="`${testid}-community`"
        @change="grid?.setExtra(community)"
      >
        <option value="">{{ t('admin.allCommunities') }}</option>
        <option v-for="c in communities" :key="c.id" :value="c.id">{{ c.name }}</option>
      </select>
      <MembershipAdd
        v-if="addable" :placeholder="addPlaceholder" :min-length="minLength" :find="find" :all-users-label="allUsersLabel" :testid="testid" @pick="openAdd"
      />
    </template>
    <template #above>
      <p v-if="addedNote" class="mgnote" role="status" :data-testid="`${testid}-added`">{{ addedNote }}</p>
      <p v-if="view === 'groupMembers' && mode === 'Inherit'" class="mgnote" data-testid="mg-inherit-note">{{ t('membership.inheritNote') }}</p>
      <p v-else-if="view === 'groupMembers' && mode === 'InheritDelta'" class="mgnote" data-testid="mg-delta-note">{{ t('membership.deltaNote') }}</p>
    </template>

    <template #cell-group="{ row }">
      <RouterLink v-if="rowLink(row)" class="link" :to="rowLink(row)!">{{ rowName(row) }}</RouterLink>
      <template v-else>{{ rowName(row) }}</template>
      <span v-if="row.bannedInCommunity" class="bd ban" data-testid="banned-in-community">{{ t('membership.bannedInCommunity') }}</span>
      <small v-if="inherit(row)" class="mghint">{{ t('membership.inheritRow') }}</small>
      <MembershipReason
        v-if="stateOf(row).role === 'Banned'" :pending="isChanged(row)" :value="stateOf(row).banReason" :stored="row.banReason"
        :invalid="attempted && !!problem(row)" @input="typeReason(row, $event)"
      />
    </template>
    <template #cell-community="{ row }">
      <template v-if="view === 'userCommunities'">
        <RouterLink v-if="rowLink(row)" class="link" :to="rowLink(row)!">{{ rowName(row) }}</RouterLink>
        <template v-else>{{ rowName(row) }}</template>
        <MembershipReason
          v-if="stateOf(row).role === 'Banned'" :pending="isChanged(row)" :value="stateOf(row).banReason" :stored="row.banReason"
          :invalid="attempted && !!problem(row)" @input="typeReason(row, $event)"
        />
      </template>
      <template v-else>{{ row.communityName }}</template>
    </template>
    <template #cell-name="{ row }">
      <RouterLink v-if="rowLink(row)" class="link" :to="rowLink(row)!">{{ fullName(row) || row.userName || t(ipathUserKey) }}</RouterLink>
      <template v-else>{{ fullName(row) || row.userName || t(ipathUserKey) }}</template>
      <small v-if="row.email || (row.userName && row.userName !== fullName(row))">{{ row.userName }}<template v-if="row.email"> · {{ row.email }}</template></small>
      <span v-if="row.inherited" class="bd imp" data-testid="inherited">{{ t('membership.inherited') }}</span>
      <span v-if="row.bannedInCommunity" class="bd ban" data-testid="banned-in-community">{{ t('membership.bannedInCommunity') }}</span>
      <MembershipReason
        v-if="stateOf(row).role === 'Banned'" :pending="isChanged(row)" :value="stateOf(row).banReason" :stored="row.banReason"
        :invalid="attempted && !!problem(row)" @input="typeReason(row, $event)"
      />
    </template>
    <template #cell-organisation="{ row }">{{ row.organisation ?? '' }}</template>

    <template v-for="role in cfg.roles" :key="role" #[`cell-role-${role}`]="{ row }">
      <input
        type="radio" :name="`role-${row.id}`" :checked="stateOf(row).role === role" :disabled="!allows(row, role)"
        :title="inherit(row) && !allows(row, role) ? t('membership.inheritHint') : undefined"
        :aria-label="t('membership.roleOf', { role: roleLabel(role), name: rowName(row) })" :data-testid="`role-${role}`" @change="choose(row, role)"
      >
    </template>
    <template #cell-consultant="{ row }">
      <input
        type="checkbox" class="indep" :checked="stateOf(row).consultant" :disabled="!consultantEditable(row, stateOf(row))" :title="consultantHint(row)"
        :aria-label="t('membership.consultantOf', { name: rowName(row) })" data-testid="consultant" @change="toggleConsultant(row, ($event.target as HTMLInputElement).checked)"
      >
    </template>
    <template #cell-actions="{ row }">
      <button
        v-if="stateOf(row).role === null" type="button" class="icon" :title="t('membership.undo')" :aria-label="t('membership.undoOf', { name: rowName(row) })"
        data-testid="row-undo" @click="undo(row)"
      >
        <Icon name="undo" size="18" />
      </button>
      <button
        v-else-if="!row.inherited" type="button" class="icon" :disabled="!allows(row, 'None')" :title="t('membership.remove')" :aria-label="t('membership.removeOf', { name: rowName(row) })"
        data-testid="row-remove" @click="remove(row)"
      >
        <Icon name="delete" size="18" />
      </button>
    </template>

    <template #footer>
      <MembershipAddDialog
        v-if="picked" :name="picked.label" :detail="picked.detail" :roles="addRoles" :fixed="inheritAdd ? 'Moderator' : undefined" :with-consultant="hasConsultant"
        :note="inheritAdd ? t('membership.add.inheritNote') : undefined" :saving="adding" :error="addError" @add="addNow" @cancel="closeAdd"
      />
      <StickySaveBar
        :dirty="count > 0" :saving="saving" :message="message" :failed="failed && message !== ''" :note="t('membership.changes', count)"
        save-testid="mg-save" cancel-testid="mg-cancel" :message-testid="`${testid}-message`" @save="save" @cancel="cancel"
      />
    </template>
  </AdminGrid>
</template>
