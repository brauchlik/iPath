import { computed, readonly, ref } from 'vue';
import { getGroupCounts, getMyCounts, getMyGroups, getMyHiddenCases } from '../api/content';
import type { GroupSummary } from '../api/types';

// "My groups" for the sidebar: loaded once per signed-in account, shared by every page in the shell.
const groups = ref<GroupSummary[] | null>(null);
const failed = ref(false);
// How many of the caller's own drafts and unpublished cases there are (the sidebar's "My drafts & unpublished").
const hiddenCount = ref(0);
// The two sidebar badges (GET /api/cases/counts).
const counts = ref({ newCases: 0, newComments: 0 });
const loadedFor = ref<string | null>(null);
// The group the current page belongs to (a case list, or the group of the case on view), for the sidebar's highlight.
const activeGroupId = ref<string | null>(null);
let pending: Promise<void> | null = null;
// The app's device token may not read the hidden (draft and unpublished) cases, which only the web sidebar shows.
let readHidden = true;

export function setReadHiddenCases(value: boolean): void {
  readHidden = value;
}

const noHidden = async () => ({ ok: true as const, status: 200, data: [] as never[] });
const hiddenCases = () => (readHidden ? getMyHiddenCases() : noHidden());

// The snapshot is fetched from several places (the first load, the live events, the page that opens, the app's follow-up), and answers may come back in a
// different order than they were asked for. Every fetch takes a number when it starts; an answer is used only if no later fetch has been used already, so an
// older answer (read before a change) can never replace a newer one.
let started = 0;
const used = { groups: 0, hidden: 0, counts: 0 };
function use(part: keyof typeof used, number: number): boolean {
  if (number < used[part]) return false;
  used[part] = number;
  return true;
}

async function load(accountId: string): Promise<void> {
  const mine = ++started;
  const [result, hidden, fresh] = await Promise.all([getMyGroups(), hiddenCases(), getMyCounts()]);
  // Signed out or in as someone else meanwhile: this answer belongs to the old account.
  if (loadedFor.value !== accountId) {
    return;
  }

  if (use('groups', mine)) {
    groups.value = result.ok ? result.data : null;
    failed.value = !result.ok;
  }

  if (use('hidden', mine)) hiddenCount.value = hidden.ok ? hidden.data.length : 0;
  if (fresh.ok && use('counts', mine)) counts.value = fresh.data;
}

// The unread numbers change as cases are opened or marked read: fetch them again without blanking the sidebar.
async function refreshCounts(): Promise<void> {
  const accountId = loadedFor.value;
  if (!accountId) return;
  const mine = ++started;
  const [result, hidden, fresh] = await Promise.all([getMyGroups(), hiddenCases(), getMyCounts()]);
  if (loadedFor.value !== accountId) return;
  if (fresh.ok && use('counts', mine)) counts.value = fresh.data;
  if (result.ok && use('groups', mine)) groups.value = result.data;
  if (hidden.ok && use('hidden', mine)) hiddenCount.value = hidden.data.length;
}

// LIVE1: one group's two numbers and the sidebar badges, as the server counted them (never adjusted here). A group the caller no longer
// sees (404) is not this call's business: the membership change that did it sends "counts-reset", which takes the whole snapshot.
async function refreshGroup(groupId: string): Promise<void> {
  const accountId = loadedFor.value;
  if (!accountId) return;
  const result = await getGroupCounts(groupId);
  if (loadedFor.value !== accountId || !result.ok) return;
  counts.value = result.data.totals;
  const row = groups.value?.find((g) => g.id === groupId);
  if (row) {
    row.unreadCount = result.data.unreadCount;
    row.totalCount = result.data.totalCount;
    row.newCasesCount = result.data.newCasesCount;
    row.newCommentsCount = result.data.newCommentsCount;
  }
}

function ensure(accountId: string, options: { reload: boolean } = { reload: false }): Promise<void> {
  if (!options.reload && loadedFor.value === accountId && (groups.value !== null || pending)) {
    return pending ?? Promise.resolve();
  }

  loadedFor.value = accountId;
  groups.value = null;
  failed.value = false;
  pending = load(accountId).finally(() => {
    pending = null;
  });
  return pending;
}

// The app offline: the last groups and numbers the phone kept stand in for the answers it cannot fetch.
function seed(accountId: string, stored: GroupSummary[], storedCounts: { newCases: number; newComments: number }): void {
  loadedFor.value = accountId;
  groups.value = stored;
  failed.value = false;
  counts.value = storedCounts;
}

function forget(): void {
  groups.value = null;
  failed.value = false;
  hiddenCount.value = 0;
  counts.value = { newCases: 0, newComments: 0 };
  loadedFor.value = null;
  activeGroupId.value = null;
}

// Communities in the API's order (by name), each with its groups.
const byCommunity = computed(() => {
  const sections: { communityId: string; communityName: string; groups: GroupSummary[] }[] = [];
  for (const group of groups.value ?? []) {
    const last = sections.at(-1);
    if (last && last.communityId === group.communityId) {
      last.groups.push(group);
    } else {
      sections.push({ communityId: group.communityId, communityName: group.communityName, groups: [group] });
    }
  }

  return sections;
});

export function useGroups() {
  return {
    groups: readonly(groups),
    failed: readonly(failed),
    hiddenCount: readonly(hiddenCount),
    counts: readonly(counts),
    refreshCounts,
    refreshGroup,
    byCommunity,
    activeGroupId,
    ensure,
    seed,
    forget,
  };
}
