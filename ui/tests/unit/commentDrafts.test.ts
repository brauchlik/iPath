// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import {
  clearDrafts, draftKey, draftMaxAgeMs, draftSavedAt, getDraft, setDraft, setDraftClock, setDraftOwner,
} from '../../src/content/commentDrafts';

// N1b rule table D: per user + case and per user + image in localStorage, 3 days, gone on sign-out.
let clock = 1_000_000_000_000;
const advance = (ms: number) => {
  clock += ms;
};

beforeEach(() => {
  localStorage.clear();
  setDraftClock(() => clock);
  setDraftOwner(null);
  setDraftOwner('user-a');
});

afterEach(() => {
  setDraftOwner(null);
  localStorage.clear();
});

const storedKeys = () => Object.keys(localStorage).filter((k) => k.startsWith('ipath.draft.')).sort();

describe('commentDrafts', () => {
  it('setDraft_ThenGet_KeepsTheTextPerCaseAndPerImage', () => {
    setDraft(draftKey('c1', null), 'on the case');
    setDraft(draftKey('c1', 'img1'), 'on the image');

    expect(getDraft(draftKey('c1', null))).toBe('on the case');
    expect(getDraft(draftKey('c1', 'img1'))).toBe('on the image');
    expect(getDraft(draftKey('c1', 'img2'))).toBe('');
    expect(storedKeys()).toEqual(['ipath.draft.user-a.c1.case', 'ipath.draft.user-a.c1.img1']);
  });

  it('getDraft_NothingTyped_IsEmpty', () => {
    expect(getDraft(draftKey('case-nothing', null))).toBe('');
    expect(draftSavedAt(draftKey('case-nothing', null))).toBeNull();
  });

  it('setDraft_Empty_RemovesItFromTheStorageToo', () => {
    setDraft(draftKey('c2', null), 'x');
    setDraft(draftKey('c2', null), '');

    expect(getDraft(draftKey('c2', null))).toBe('');
    expect(storedKeys()).toEqual([]);
  });

  it('reload_TheSameUser_FindsTheDraftAndItsTime', () => {
    setDraft(draftKey('c3', null), 'kept over a reload');
    const at = clock;

    setDraftOwner(null);
    setDraftOwner('user-a');

    expect(getDraft(draftKey('c3', null))).toBe('kept over a reload');
    expect(draftSavedAt(draftKey('c3', null))).toBe(at);
  });

  it('anotherUser_OnTheSameBrowser_NeverSeesThem', () => {
    setDraft(draftKey('c4', null), 'mine');

    setDraftOwner('user-b');

    expect(getDraft(draftKey('c4', null))).toBe('');
    setDraft(draftKey('c4', null), 'b writes');
    setDraftOwner('user-a');
    expect(getDraft(draftKey('c4', null))).toBe('mine');
  });

  it('unchangedForThreeDays_IsDropped_OnReadAndFromTheStorage', () => {
    setDraft(draftKey('c5', null), 'old');
    setDraft(draftKey('c5', 'img'), 'newer');
    advance(draftMaxAgeMs - 1000);
    setDraft(draftKey('c5', 'img'), 'newer, changed');
    advance(2000);

    expect(getDraft(draftKey('c5', null))).toBe('');
    expect(getDraft(draftKey('c5', 'img'))).toBe('newer, changed');
    setDraftOwner(null);
    expect(storedKeys()).toEqual(['ipath.draft.user-a.c5.img']);
  });

  it('expiredDraftsOfAnotherUser_AreDroppedWhenTheStoreStarts', () => {
    setDraft(draftKey('c6', null), 'a, old');
    setDraftOwner('user-b');
    advance(draftMaxAgeMs + 1);
    setDraftOwner('user-c');

    expect(storedKeys()).toEqual([]);
  });

  // The brief's break "draft kept after sign-out".
  it('clearDrafts_SignOut_DropsEveryDraftOfEveryUserInThisBrowser', () => {
    setDraft(draftKey('c7', null), 'mine');
    setDraft(draftKey('c7', 'img'), 'mine too');
    setDraftOwner('user-b');
    setDraft(draftKey('c7', null), 'theirs');
    localStorage.setItem('unrelated', 'stays');

    clearDrafts();
    setDraftOwner(null);
    setDraftOwner('user-a');

    expect(getDraft(draftKey('c7', null))).toBe('');
    expect(getDraft(draftKey('c7', 'img'))).toBe('');
    expect(storedKeys()).toEqual([]);
    expect(localStorage.getItem('unrelated')).toBe('stays');
  });

  // Two tabs: the other tab signed out; this one's next keystroke stores nothing, and nothing comes back on the next sign-in.
  it('signOutInAnotherTab_ThisTabStoresNoMoreDrafts', () => {
    setDraft(draftKey('c9', null), 'typed before');

    window.dispatchEvent(new StorageEvent('storage', { key: 'ipath.draft-signout', newValue: '1' }));
    localStorage.clear();
    setDraft(draftKey('c9', null), 'typed after the other tab signed out');

    expect(storedKeys()).toEqual([]);
    setDraftOwner('user-a');
    expect(getDraft(draftKey('c9', null))).toBe('');
  });

  it('brokenStoredValue_IsIgnoredAndRemoved', () => {
    localStorage.setItem('ipath.draft.user-z.c8.case', '{not json');
    setDraftOwner('user-z');

    expect(getDraft(draftKey('c8', null))).toBe('');
    expect(storedKeys()).toEqual([]);
  });
});
