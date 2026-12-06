import type { RoomSignal, RoomSignalKind } from '../api/rooms';

// The mesh logic of the room's audio (AUDIO1), without a browser: who offers whom, how signalling messages are answered, when a connection is
// dropped. The browser's RTCPeerConnection sits behind PeerLike (audioPeer.ts), so this runs under vitest with a fake.
//
// The rule that avoids glare: the NEWCOMER offers to every member already in the audio (the server names them in the answer to audio/join), and
// the members already there only answer. Of two who join at once the server's order decides: only the later one has the earlier in its list.
export interface PeerLike {
  // Sets the local description and returns the offer's SDP.
  createOffer: () => Promise<string>;
  // Sets the remote offer, makes and sets the answer, returns the answer's SDP.
  acceptOffer: (sdp: string) => Promise<string>;
  acceptAnswer: (sdp: string) => Promise<void>;
  addCandidate: (candidate: string) => Promise<void>;
  close: () => void;
}

export interface PeerEvents {
  // One local ICE candidate, as the JSON text that goes to the other member.
  onCandidate: (candidate: string) => void;
  onStream: (stream: unknown) => void;
  // 'failed': ICE gave up (the network blocks it); the mesh closes that one connection and tells the page. The browser's own retries are all there are.
  onState: (state: 'connected' | 'failed') => void;
}

export interface MeshDeps {
  newPeer: (peerId: string, events: PeerEvents) => PeerLike;
  // Sends one signalling message; resolves when the server took it. Called one at a time, in order.
  send: (to: string, kind: RoomSignalKind, data: string) => Promise<unknown>;
  onStream: (peerId: string, stream: unknown) => void;
  onPeerClosed: (peerId: string) => void;
  onPeerFailed: (peerId: string) => void;
}

interface Entry {
  peer: PeerLike;
  // The remote description is set: candidates may be added; before that they wait here.
  remoteSet: boolean;
  incoming: string[];
  // Our own description has gone out: our candidates may follow; before that they wait here (the other side has no connection to put them in).
  sdpSent: boolean;
  outgoing: string[];
}

export interface AudioMesh {
  // The newcomer: an offer to every member already in the audio.
  connectTo: (peerIds: readonly string[]) => void;
  // A signalling message from the room's stream.
  handleSignal: (signal: RoomSignal) => void;
  // The members now in the audio (every snapshot). A connection to a member who was seen in the audio and no longer is, is closed.
  syncMembers: (inAudio: readonly string[]) => void;
  peers: () => string[];
  close: () => void;
}

export function createAudioMesh(deps: MeshDeps): AudioMesh {
  const entries = new Map<string, Entry>();
  const seen = new Set<string>();
  let chain: Promise<unknown> = Promise.resolve();
  let closed = false;

  // Messages leave in the order they were made; one failing does not stop the next (a lost candidate is not the end of the call).
  const send = (to: string, kind: RoomSignalKind, data: string) => {
    chain = chain.then(() => deps.send(to, kind, data)).catch(() => undefined);
    return chain;
  };

  function drop(peerId: string, entry: Entry, notify: boolean) {
    if (entries.get(peerId) === entry) entries.delete(peerId);
    entry.peer.close();
    if (notify) deps.onPeerClosed(peerId);
  }

  function create(peerId: string): Entry {
    const events: PeerEvents = {
      onCandidate: (candidate) => {
        const entry = entries.get(peerId);
        if (!entry || entry.peer !== peer) return;
        if (entry.sdpSent) void send(peerId, 'candidate', candidate);
        else entry.outgoing.push(candidate);
      },
      onStream: (stream) => { if (entries.get(peerId)?.peer === peer) deps.onStream(peerId, stream); },
      onState: (state) => {
        const entry = entries.get(peerId);
        if (state !== 'failed' || !entry || entry.peer !== peer) return;
        drop(peerId, entry, true);
        deps.onPeerFailed(peerId);
      },
    };
    const peer = deps.newPeer(peerId, events);
    const entry: Entry = { peer, remoteSet: false, incoming: [], sdpSent: false, outgoing: [] };
    return entry;
  }

  async function flushIncoming(entry: Entry) {
    entry.remoteSet = true;
    for (const candidate of entry.incoming.splice(0)) await entry.peer.addCandidate(candidate).catch(() => undefined);
  }

  function sdpGone(peerId: string, entry: Entry) {
    entry.sdpSent = true;
    for (const candidate of entry.outgoing.splice(0)) void send(peerId, 'candidate', candidate);
  }

  function offerTo(peerId: string) {
    const old = entries.get(peerId);
    if (old) drop(peerId, old, false);
    const entry = create(peerId);
    entries.set(peerId, entry);
    void entry.peer.createOffer().then(async (sdp) => {
      if (entries.get(peerId) !== entry) return;
      await send(peerId, 'offer', sdp);
      sdpGone(peerId, entry);
    }).catch(() => {
      if (entries.get(peerId) === entry) { drop(peerId, entry, true); deps.onPeerFailed(peerId); }
    });
  }

  async function answerFrom(peerId: string, sdp: string) {
    // An offer from a member we already hold a connection to (they came back after a reload): the old connection is replaced, never two.
    const old = entries.get(peerId);
    if (old) drop(peerId, old, false);
    const entry = create(peerId);
    entries.set(peerId, entry);
    try {
      const answer = await entry.peer.acceptOffer(sdp);
      if (entries.get(peerId) !== entry) return;
      await flushIncoming(entry);
      await send(peerId, 'answer', answer);
      sdpGone(peerId, entry);
    } catch {
      if (entries.get(peerId) === entry) { drop(peerId, entry, true); deps.onPeerFailed(peerId); }
    }
  }

  return {
    connectTo(peerIds) {
      if (closed) return;
      for (const peerId of peerIds) {
        seen.add(peerId);
        offerTo(peerId);
      }
    },

    handleSignal(signal) {
      if (closed) return;
      const entry = entries.get(signal.from);
      if (signal.kind === 'offer') {
        void answerFrom(signal.from, signal.data);
      } else if (signal.kind === 'answer') {
        if (entry && !entry.remoteSet) {
          void entry.peer.acceptAnswer(signal.data).then(() => flushIncoming(entry)).catch(() => {
            if (entries.get(signal.from) === entry) { drop(signal.from, entry, true); deps.onPeerFailed(signal.from); }
          });
        }
      } else if (entry) {
        if (entry.remoteSet) void entry.peer.addCandidate(signal.data).catch(() => undefined);
        else entry.incoming.push(signal.data);
      }
    },

    syncMembers(inAudio) {
      if (closed) return;
      for (const id of inAudio) seen.add(id);
      for (const [peerId, entry] of [...entries]) {
        if (seen.has(peerId) && !inAudio.includes(peerId)) {
          seen.delete(peerId);
          drop(peerId, entry, true);
        }
      }
    },

    peers: () => [...entries.keys()],

    close() {
      closed = true;
      for (const [peerId, entry] of [...entries]) drop(peerId, entry, true);
      seen.clear();
    },
  };
}
