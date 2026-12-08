export interface LinkParams {
  userId: string;
  token: string;
  // EMAIL3: the new address of a "change e-mail" link; absent on the other links.
  email?: string;
}

// A room invitation (CR1): #room=<id>&token=<token>. The token is exchanged once at join; it is never kept.
export interface RoomLink {
  roomId: string;
  token: string;
}

let taken: LinkParams | null = null;
let takenRoom: RoomLink | null = null;

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

// Runs before the router starts: reads #userId=…&token=… once and removes the fragment from the address bar, so the
// token is neither shown, kept in history, nor handed on. Any fragment carrying a token is removed, on every page.
export function takeLinkFragment(location: Pick<Location, 'hash' | 'pathname' | 'search'>, history: Pick<History, 'replaceState' | 'state'>): void {
  // UPLINK1: the slide converter's upload link is /upload#ipu_<ticket>. The page only explains it and never reads the ticket; it is removed from the address bar
  // here, before the router starts, so it is not shown, kept in the history entry or handed on.
  if (location.hash.startsWith('#ipu_')) {
    history.replaceState(history.state, '', location.pathname + location.search);
    return;
  }

  if (!location.hash.includes('token=')) {
    return;
  }

  const params = new URLSearchParams(location.hash.slice(1));
  history.replaceState(history.state, '', location.pathname + location.search);
  const userId = params.get('userId') ?? '';
  const roomId = params.get('room') ?? '';
  const token = params.get('token') ?? '';
  const email = params.get('email');
  taken = guid.test(userId) && token.length > 0 ? (email ? { userId, token, email } : { userId, token }) : null;
  takenRoom = guid.test(roomId) && token.length > 0 ? { roomId, token } : null;
}

// Hands the room link over once; a reload gets nothing (the address no longer holds it).
export function consumeRoomLink(): RoomLink | null {
  const link = takenRoom;
  takenRoom = null;
  return link;
}

// Hands the link over once; a second call (a reload, going back) gets nothing.
export function consumeLinkParams(): LinkParams | null {
  const params = taken;
  taken = null;
  return params;
}
