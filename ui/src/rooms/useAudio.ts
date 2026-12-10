import { computed, onBeforeUnmount, ref, type Ref } from 'vue';
import { joinRoomAudio, leaveRoomAudio, roomAudioCredentials, sendRoomSignal, type RoomSignal, type RoomSnapshot } from '../api/rooms';
import { createAudioMesh, type AudioMesh } from './audioMesh';
import { browserPeer } from './audioPeer';

// The room's audio on one page (AUDIO1): the microphone, the mesh, the hidden players for the others' voices. No mute, no recording, no video.
// Messages for the page are keys of shell.room.audio.* and the member's name where one is meant; the page translates them.
export type AudioNotice = { key: 'micDenied' | 'noDevice' | 'failed' | 'full' | 'unavailable' | 'lost' | 'off' | 'switchedOff' } | { key: 'peerFailed'; peerId: string };

export function useAudio(roomId: string, snapshot: Ref<RoomSnapshot | null>) {
  const active = ref(false);
  const busy = ref(false);
  const notice = ref<AudioNotice | null>(null);
  let mesh: AudioMesh | null = null;
  let microphone: MediaStream | null = null;
  // The server has shown us in the audio at least once: only then does "not in the audio" in a snapshot mean our audio ended
  // (an older snapshot may still arrive just after we joined).
  let confirmed = false;
  const players = new Map<string, HTMLAudioElement>();
  let generation = 0;

  const myId = computed(() => snapshot.value?.you.memberId ?? null);
  const full = computed(() => snapshot.value?.audioFull === true && !active.value);

  function stopLocal() {
    generation++;
    mesh?.close();
    mesh = null;
    microphone?.getTracks().forEach((t) => t.stop());
    microphone = null;
    for (const player of players.values()) removePlayer(player);
    players.clear();
    active.value = false;
    confirmed = false;
  }

  function removePlayer(player: HTMLAudioElement) {
    player.pause();
    player.srcObject = null;
    player.remove();
  }

  function play(peerId: string, stream: unknown) {
    const old = players.get(peerId);
    if (old) removePlayer(old);
    const player = document.createElement('audio');
    player.autoplay = true;
    player.hidden = true;
    player.srcObject = stream as MediaStream;
    document.body.appendChild(player);
    players.set(peerId, player);
    void player.play().catch(() => undefined);
  }

  async function join() {
    if (active.value || busy.value || !snapshot.value?.audioAvailable || !snapshot.value.audioOn) return;
    busy.value = true;
    notice.value = null;
    // Leaving the page, the room ending or stop() while a step is pending bumps the generation: what the join has made so far is then let go
    // (microphone tracks stopped, connections closed, the server told if it already took us in) and nothing is announced or connected.
    const session = generation;
    const cancelled = () => session !== generation;
    let stream: MediaStream | null = null;
    let made: AudioMesh | null = null;
    try {
      if (!navigator.mediaDevices?.getUserMedia || typeof RTCPeerConnection === 'undefined') {
        notice.value = { key: 'noDevice' };
        return;
      }

      try {
        stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      } catch (e) {
        const name = e instanceof DOMException ? e.name : '';
        if (!cancelled()) notice.value = { key: name === 'NotFoundError' || name === 'OverconstrainedError' ? 'noDevice' : name === 'NotAllowedError' || name === 'SecurityError' ? 'micDenied' : 'failed' };
        return;
      }

      if (cancelled()) return;
      microphone = stream;
      const credentials = await roomAudioCredentials(roomId);
      if (cancelled()) return;
      if (!credentials.ok) {
        notice.value = { key: credentials.code === 'Room.AudioOff' ? 'off' : credentials.status === 409 ? 'unavailable' : 'failed' };
        stopLocal();
        return;
      }

      const mic = stream;
      const iceServers = credentials.data.iceServers;
      made = createAudioMesh({
        newPeer: (_id, events) => browserPeer(iceServers, mic, events),
        send: (to, kind, data) => sendRoomSignal(roomId, to, kind, data),
        onStream: play,
        onPeerClosed: (id) => { const p = players.get(id); if (p) { removePlayer(p); players.delete(id); } },
        onPeerFailed: (id) => { notice.value = { key: 'peerFailed', peerId: id }; },
      });
      mesh = made;
      // The mesh exists before we are announced: the others' offers may arrive before the answer to this call does.
      const joined = await joinRoomAudio(roomId);
      if (cancelled()) {
        if (joined.ok) void leaveRoomAudio(roomId);
        return;
      }

      if (!joined.ok) {
        notice.value = { key: joined.code === 'Room.AudioOff' ? 'off' : joined.code === 'Room.AudioFull' ? 'full' : 'failed' };
        stopLocal();
        return;
      }

      // The owner may have switched the voice room off while the server answered: that snapshot was ignored (we were not active yet),
      // so check it here, or the microphone would stay open in an audio nobody can reach.
      if (snapshot.value?.audioOn !== true) {
        stopLocal();
        notice.value = { key: 'switchedOff' };
        return;
      }

      active.value = true;
      made.connectTo(joined.data.peers);
    } finally {
      if (cancelled()) {
        made?.close();
        stream?.getTracks().forEach((t) => t.stop());
      }

      busy.value = false;
    }
  }

  // Leaving the audio: the server is told (the room goes on); closing the page or the room needs no call.
  async function leave() {
    if (!active.value) return;
    stopLocal();
    await leaveRoomAudio(roomId);
  }

  function onSignal(data: string) {
    try {
      const signal = JSON.parse(data) as RoomSignal;
      if (typeof signal.from === 'string' && typeof signal.data === 'string') mesh?.handleSignal(signal);
    } catch {
      // Not a message of ours: ignored.
    }
  }

  // Every snapshot: who is in the audio. If the server no longer has us in it (the stream was lost for a moment), our audio is over.
  // AUDIO2: the owner switched the voice room off: our audio is over too, and the notice says why.
  function onSnapshot(s: RoomSnapshot) {
    if (!active.value || !mesh) return;
    if (!s.audioOn) {
      stopLocal();
      notice.value = { key: 'switchedOff' };
      return;
    }

    const me = s.participants.find((p) => p.id === s.you.memberId);
    if (me?.inAudio) confirmed = true;
    else if (confirmed) {
      stopLocal();
      notice.value = { key: 'lost' };
      return;
    }

    mesh.syncMembers(s.participants.filter((p) => p.inAudio && p.id !== s.you.memberId).map((p) => p.id));
  }

  onBeforeUnmount(stopLocal);

  return { active, busy, full, notice, myId, join, leave, stop: stopLocal, onSignal, onSnapshot, dismiss: () => { notice.value = null; } };
}
