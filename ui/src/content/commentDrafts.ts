import { shallowReactive } from 'vue';
import { transport } from '../api/transport';

// What was typed in a comment box and not sent yet (N1b rule table D, mockup 09): kept in this browser per user and case, and per
// user and image, across navigation and reload. Dropped when not changed for 3 days, and all of them on an explicit sign-out or when
// the session has ended. The reactive map holds the signed-in account's drafts; localStorage is the copy that survives a reload.
export const draftMaxAgeMs = 3 * 24 * 60 * 60 * 1000;
const prefix = 'ipath.draft.';
const signOutKey = 'ipath.draft-signout';

interface Draft {
  text: string;
  at: number;
}

const drafts = shallowReactive(new Map<string, Draft>());
let owner: string | null = null;
let now = () => Date.now();

export const draftKey = (caseId: string, documentId: string | null) => `${caseId}.${documentId ?? 'case'}`;

// Tests move the clock.
export function setDraftClock(clock: () => number) {
  now = clock;
}

function storage(): Storage | null {
  // The app keeps no case text in the web view's storage (it is not encrypted): a draft lives in memory there, until M3 puts an encrypted store under it.
  if (transport().bearer) return null;
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

function stored(raw: string | null): Draft | null {
  try {
    const value = JSON.parse(raw ?? '') as Partial<Draft>;
    return typeof value.text === 'string' && typeof value.at === 'number' ? { text: value.text, at: value.at } : null;
  } catch {
    return null;
  }
}

const expired = (draft: Draft) => now() - draft.at > draftMaxAgeMs;

function storedKeys(store: Storage) {
  const keys: string[] = [];
  for (let i = 0; i < store.length; i++) {
    const key = store.key(i);
    if (key?.startsWith(prefix)) keys.push(key);
  }

  return keys;
}

function write(key: string, draft: Draft | null) {
  if (!owner) return;
  try {
    const store = storage();
    if (draft) store?.setItem(`${prefix}${owner}.${key}`, JSON.stringify(draft));
    else store?.removeItem(`${prefix}${owner}.${key}`);
  } catch {
    // Storage full or blocked: the draft lives for this visit only.
  }
}

// The signed-in account (null when signed out): its stored drafts are loaded, and expired ones of any account are dropped.
export function setDraftOwner(userId: string | null) {
  if (owner === userId) return;
  owner = userId;
  drafts.clear();
  const store = storage();
  if (!store) return;
  try {
    const mine = userId ? `${prefix}${userId}.` : null;
    for (const key of storedKeys(store)) {
      const draft = stored(store.getItem(key));
      if (!draft || expired(draft)) store.removeItem(key);
      else if (mine && key.startsWith(mine)) drafts.set(key.slice(mine.length), draft);
    }
  } catch {
    // Unreadable storage: start empty.
  }
}

// An expired draft reads as none; it leaves the storage when the store starts again (read from a render, so nothing changes here).
function current(key: string): Draft | null {
  const draft = drafts.get(key);
  return draft && !expired(draft) ? draft : null;
}

export const getDraft = (key: string) => current(key)?.text ?? '';

// When the draft was last changed (for "Draft kept · hh:mm"); null without one.
export const draftSavedAt = (key: string) => current(key)?.at ?? null;

export function setDraft(key: string, text: string) {
  if (text === '') {
    drafts.delete(key);
    write(key, null);
    return;
  }

  const draft = { text, at: now() };
  drafts.set(key, draft);
  write(key, draft);
}

// Signing out, or a session that has ended: every draft in this browser goes, whoever wrote it (the next person on this browser must
// never see them).
export function clearDrafts() {
  drafts.clear();
  const store = storage();
  if (!store) return;
  try {
    for (const key of storedKeys(store)) store.removeItem(key);
    store.setItem(signOutKey, String(now()));
  } catch {
    // Nothing more to do.
  }
}

// Another tab of this browser signed out: this one stops keeping drafts too, or its next keystroke would store one again (the tab that
// wrote the key gets no storage event of its own).
if (typeof window !== 'undefined') {
  window.addEventListener('storage', (event) => {
    if (event.key !== signOutKey) return;
    drafts.clear();
    owner = null;
  });
}
