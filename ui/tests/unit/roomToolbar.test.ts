import { describe, expect, it } from 'vitest';
import type { RoomYou } from '../../src/api/rooms';
import { panelStillValid, rememberShareNote, roomBand, shareNoteSeen, toolbarFlags, togglePanel, type NoteStore } from '../../src/rooms/roomToolbar';

const you = (over: Partial<RoomYou> = {}): RoomYou => ({ memberId: 'm', isOwner: false, isPresenter: false, isGuest: false, ...over });
const input = (over: Partial<Parameters<typeof toolbarFlags>[0]> = {}) => ({ you: you(), phase: 'live' as const, candidates: 5, comments: 0, ...over });

describe('toolbarFlags', () => {
  it('toolbarFlags_owner_offersSwitchInviteAndClose', () => {
    expect(toolbarFlags(input({ you: you({ isOwner: true, isPresenter: true }) }))).toEqual({
      members: true, switcher: true, take: true, invite: true, close: true, comments: true, audio: false, audioSwitch: false, chat: true,
    });
  });

  it('toolbarFlags_ownerWithoutCandidates_hidesSwitch', () => {
    expect(toolbarFlags(input({ you: you({ isOwner: true }), candidates: 0 })).switcher).toBe(false);
  });

  it('toolbarFlags_memberWhoIsNotPresenting_canTakeButNotSwitchInviteOrClose', () => {
    const flags = toolbarFlags(input());
    expect(flags).toMatchObject({ take: true, switcher: false, invite: false, close: false });
  });

  it('toolbarFlags_presenter_keepsTheHandIcon', () => {
    expect(toolbarFlags(input({ you: you({ isPresenter: true }) })).take).toBe(true);
  });

  it('toolbarFlags_guest_canTakeButNotSwitchInviteOrClose', () => {
    const flags = toolbarFlags(input({ you: you({ isGuest: true }) }));
    expect(flags).toMatchObject({ members: true, take: true, switcher: false, invite: false, close: false });
  });

  it('toolbarFlags_blindCase_hidesComments', () => {
    expect(toolbarFlags(input({ comments: null })).comments).toBe(false);
  });

  it('toolbarFlags_presentationEnded_ownerKeepsSwitchInviteAndClose', () => {
    expect(toolbarFlags(input({ phase: 'ended', you: you({ isOwner: true }), comments: null }))).toMatchObject({ switcher: true, invite: true, close: true, comments: false });
  });

  it.each(['joining', 'closed', 'left'] as const)('toolbarFlags_phase%s_offersNothing', (phase) => {
    expect(Object.values(toolbarFlags(input({ phase, you: you({ isOwner: true }) }))).every((v) => v === false)).toBe(true);
  });
});

describe('toolbarFlags audio', () => {
  it('toolbarFlags_audioConfigured_offersTheAudioButtonToEveryMemberOfALiveRoom', () => {
    expect(toolbarFlags(input({ audioAvailable: true })).audio).toBe(true);
    expect(toolbarFlags(input({ audioAvailable: true, you: you({ isGuest: true }) })).audio).toBe(true);
  });

  it('toolbarFlags_noAudioConfigured_hasNoAudioButton', () => {
    expect(toolbarFlags(input({ audioAvailable: false })).audio).toBe(false);
  });
});

describe('panels', () => {
  it('togglePanel_sameTwice_closes', () => {
    expect(togglePanel(togglePanel(null, 'members'), 'members')).toBeNull();
  });

  it('togglePanel_otherPanel_replacesTheOpenOne', () => {
    expect(togglePanel('members', 'cases')).toBe('cases');
  });

  it('panelStillValid_switchPanelAfterOwnerLost_isInvalid', () => {
    const flags = toolbarFlags(input({ you: you({ isOwner: false }) }));
    expect(panelStillValid('cases', flags)).toBe(false);
    expect(panelStillValid('members', flags)).toBe(true);
    expect(panelStillValid(null, flags)).toBe(true);
  });
});

describe('roomBand', () => {
  it.each([
    ['live', true, false, null],
    ['live', false, false, 'ownerless'],
    ['ended', true, false, 'ended'],
    ['ended', false, false, 'ended'],
    ['live', true, true, 'reconnecting'],
    ['ended', true, true, 'reconnecting'],
    ['closed', true, true, null],
    ['left', false, false, null],
  ] as const)('roomBand_%s_ownerPresent%s_reconnecting%s_is_%s', (phase, owner, reconnecting, expected) => {
    expect(roomBand(phase, owner, reconnecting)).toBe(expected);
  });
});

describe('share note', () => {
  const memory = (): NoteStore & { data: Map<string, string> } => {
    const data = new Map<string, string>();
    return { data, getItem: (k) => data.get(k) ?? null, setItem: (k, v) => { data.set(k, v); } };
  };

  it('shareNoteSeen_afterRemember_isTrue', () => {
    const store = memory();
    expect(shareNoteSeen(store)).toBe(false);
    rememberShareNote(store);
    expect(shareNoteSeen(store)).toBe(true);
  });

  it('shareNote_withThrowingOrMissingStorage_doesNotThrowAndShowsAgain', () => {
    const broken: NoteStore = { getItem: () => { throw new Error('blocked'); }, setItem: () => { throw new Error('blocked'); } };
    expect(() => rememberShareNote(broken)).not.toThrow();
    expect(shareNoteSeen(broken)).toBe(false);
    expect(shareNoteSeen(null)).toBe(false);
  });
});
