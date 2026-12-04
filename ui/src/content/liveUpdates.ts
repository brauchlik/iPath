import { ref } from 'vue';
import type { LiveEvent, StreamState } from '../notifications/liveStream';
import { useGroups } from './useGroups';

// LIVE1: what the client does with the content-free live events. An event only says "something changed here": the numbers are
// refetched from the server (one small request per group, debounced), never added or subtracted locally.
export const livePause = 400;

// The cases that arrived by "case-posted" since the page loaded, newest last, each once. A case list shows the ones of its scope
// that are not in it yet as "N new cases, reload"; nothing here changes a list by itself.
export interface PostedCase {
  seq: number;
  groupId: string;
  caseId: string;
}

const maxKept = 500;
const posted = ref<PostedCase[]>([]);
let seq = 0;

export const postedCases = posted;

export const currentPostedSeq = () => seq;

interface Scheduler {
  set: (handler: () => void, ms: number) => unknown;
  clear: (handle: unknown) => void;
}

export interface LiveCounts {
  handle: (event: LiveEvent) => void;
  reconnected: () => void;
  stop: () => void;
}

// One timer: the groups named while it runs are refetched once each; a reset, a visit (no group in it) or a reconnect takes the whole
// snapshot once instead (it contains every group).
export function createLiveCounts(
  actions: { refreshGroup: (groupId: string) => Promise<unknown> | unknown; refreshAll: () => Promise<unknown> | unknown },
  record: (groupId: string, caseId: string) => void = () => {},
  scheduler: Scheduler = { set: (handler, ms) => setTimeout(handler, ms), clear: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>) },
  pause = livePause,
): LiveCounts {
  const groups = new Set<string>();
  let all = false;
  let timer: unknown = null;

  function arm() {
    timer ??= scheduler.set(() => {
      timer = null;
      const wholeSnapshot = all;
      const named = [...groups];
      all = false;
      groups.clear();
      if (wholeSnapshot) void Promise.resolve(actions.refreshAll()).catch(() => undefined);
      else for (const groupId of named) void Promise.resolve(actions.refreshGroup(groupId)).catch(() => undefined);
    }, pause);
  }

  return {
    handle(event) {
      if (event.type === 'case-files-changed') return; // no number changes with it (UPLOAD2): the open page of the case reacts through `filesChanged`
      if (event.type === 'counts-reset' || event.type === 'case-visited') {
        all = true;
      } else {
        if (event.type === 'case-posted') record(event.groupId, event.caseId);
        groups.add(event.groupId);
      }

      arm();
    },
    reconnected() {
      all = true;
      arm();
    },
    stop() {
      if (timer !== null) scheduler.clear(timer);
      timer = null;
      all = false;
      groups.clear();
    },
  };
}

function recordPosted(groupId: string, caseId: string) {
  if (posted.value.some((p) => p.caseId === caseId)) return;
  seq += 1;
  posted.value = [...posted.value, { seq, groupId, caseId }].slice(-maxKept);
}

// Whether the page's stream (its own, or the holder tab's) is up: while it is, a case visit is told by the stream and nothing
// refetches by itself; while it is not, the callers refetch and the poll takes the snapshot.
let streamState: StreamState = 'open';

export const setStreamState = (state: StreamState) => {
  streamState = state;
};

export const isStreamOpen = () => streamState === 'open';

let live: LiveCounts | null = null;

function counts(): LiveCounts {
  const { refreshGroup, refreshCounts } = useGroups();
  live ??= createLiveCounts({ refreshGroup, refreshAll: refreshCounts }, recordPosted);
  return live;
}

// UPLOAD2: files were stored in or removed from this case (the newest event only: a page that shows the case refetches, each event once). Nothing else is in it.
export interface FilesChange {
  seq: number;
  caseId: string;
}

export const filesChanged = ref<FilesChange | null>(null);

export const handleLiveEvent = (event: LiveEvent) => {
  if (event.type === 'case-files-changed') {
    seq += 1;
    filesChanged.value = { seq, caseId: event.caseId };
  }

  counts().handle(event);
};

export const handleLiveReconnect = () => counts().reconnected();

// Sign-out or another account: nothing of the old one stays.
export function forgetLive() {
  live?.stop();
  live = null;
  streamState = 'open';
  posted.value = [];
  filesChanged.value = null;
}

export async function refreshSnapshot() {
  await useGroups().refreshCounts();
}
