import type { RoomYou } from '../api/rooms';
import type { RoomPhase } from './roomState';

// What the room's one-line toolbar offers (CR2). `take` is the hand icon: always there in a live room, the take button for everyone who does
// not hold the pointer and the "you hold it" state for the one who does. The server decides every role; this only hides what would be refused. Leave is
// always there, so it is not a flag.
export interface ToolbarFlags {
  members: boolean;
  switcher: boolean;
  take: boolean;
  invite: boolean;
  close: boolean;
  comments: boolean;
  // AUDIO1: the server has an ICE server configured; without one there is no audio button at all
  audio: boolean;
  // AUDIO2: the owner's voice-room switch (only with audio configured)
  audioSwitch: boolean;
  // ROOMCHAT1: the room's chat, for everyone in a live room (a guest included)
  chat: boolean;
}

export interface ToolbarInput {
  you: RoomYou | null;
  phase: RoomPhase;
  candidates: number;
  comments: number | null;
  audioAvailable?: boolean;
}

export function toolbarFlags({ you, phase, candidates, comments, audioAvailable }: ToolbarInput): ToolbarFlags {
  // An ended presentation leaves the room: the owner may still switch to another case, close, or invite.
  const live = (phase === 'live' || phase === 'ended') && you !== null;
  const owner = live && you.isOwner;
  return {
    members: live,
    switcher: owner && candidates > 0,
    take: live,
    invite: owner,
    close: owner,
    comments: live && comments !== null,
    audio: live && audioAvailable === true,
    audioSwitch: owner && audioAvailable === true,
    chat: live,
  };
}

// AUDIO2: what the audio button shows. 'in': I am in the audio (filled look, live dot, "In audio" text); 'out': I can join; 'off': the owner has not
// switched the voice room on (disabled, the hint says so); 'full': the most members are in (disabled).
export type AudioButtonState = 'in' | 'out' | 'off' | 'full';

export function audioButtonState({ active, audioOn, full }: { active: boolean; audioOn: boolean; full: boolean }): AudioButtonState {
  if (active) return 'in';
  if (!audioOn) return 'off';
  return full ? 'full' : 'out';
}

// The image a step from the shown one lands on, in the order of the strip (the case's images); null at either end or when the shown one is not in the list.
// The strip's thumbnails, the toolbar's two buttons and the arrow keys all go through the one handler that uses this.
export function neighbourImage(images: readonly { id: string }[], shownId: string | null | undefined, step: -1 | 1): string | null {
  const at = images.findIndex((i) => i.id === shownId);
  return at === -1 ? null : images[at + step]?.id ?? null;
}

export type RoomPanel = 'members' | 'cases' | 'comments' | 'info';

export const togglePanel = (current: RoomPanel | null, requested: RoomPanel): RoomPanel | null => (current === requested ? null : requested);

// A panel belongs to a toolbar action; when the action goes (the role changes, the room ends) the panel closes with it.
export function panelStillValid(panel: RoomPanel | null, flags: ToolbarFlags): boolean {
  switch (panel) {
    case null: return true;
    case 'members': return flags.members;
    case 'cases': return flags.switcher;
    case 'comments': return flags.comments;
    case 'info': return flags.members;
  }
}

export type RoomBand = 'reconnecting' | 'ended' | 'ownerless';

// The one slim band over the image; the most urgent state wins.
export function roomBand(phase: RoomPhase, ownerPresent: boolean, reconnecting: boolean): RoomBand | null {
  if (phase === 'closed' || phase === 'left') return null;
  if (reconnecting) return 'reconnecting';
  if (phase === 'ended') return 'ended';
  return ownerPresent ? null : 'ownerless';
}

// The share note is a block only the first time; afterwards the info icon carries it.
const noteKey = 'ipath.room.shareNoteSeen';

export interface NoteStore {
  getItem: (key: string) => string | null;
  setItem: (key: string, value: string) => void;
}

export function shareNoteSeen(store: NoteStore | null): boolean {
  try {
    return store?.getItem(noteKey) === '1';
  } catch {
    return false;
  }
}

export function rememberShareNote(store: NoteStore | null): void {
  try {
    store?.setItem(noteKey, '1');
  } catch {
    // Private window or blocked storage: the note simply shows again next time.
  }
}

export function browserNoteStore(): NoteStore | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}
