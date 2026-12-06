import type { RoomIceServer } from '../api/rooms';
import type { PeerEvents, PeerLike } from './audioMesh';

// One browser connection to one other member (AUDIO1): audio only, our microphone tracks out, theirs in. The audio travels between the
// browsers; the server only passes the signalling text (the SDP and the candidates) and never sees the audio.
export const toRtcServers = (servers: readonly RoomIceServer[]): RTCIceServer[] =>
  servers.map((s) => (s.username && s.credential ? { urls: s.urls, username: s.username, credential: s.credential } : { urls: s.urls }));

export function browserPeer(servers: readonly RoomIceServer[], microphone: MediaStream, events: PeerEvents): PeerLike {
  const pc = new RTCPeerConnection({ iceServers: toRtcServers(servers) });
  for (const track of microphone.getAudioTracks()) pc.addTrack(track, microphone);
  pc.onicecandidate = (e) => { if (e.candidate) events.onCandidate(JSON.stringify(e.candidate.toJSON())); };
  pc.ontrack = (e) => events.onStream(e.streams[0] ?? new MediaStream([e.track]));
  pc.oniceconnectionstatechange = () => {
    if (pc.iceConnectionState === 'failed') events.onState('failed');
    else if (pc.iceConnectionState === 'connected' || pc.iceConnectionState === 'completed') events.onState('connected');
  };

  return {
    async createOffer() {
      await pc.setLocalDescription(await pc.createOffer());
      return pc.localDescription?.sdp ?? '';
    },
    async acceptOffer(sdp) {
      await pc.setRemoteDescription({ type: 'offer', sdp });
      await pc.setLocalDescription(await pc.createAnswer());
      return pc.localDescription?.sdp ?? '';
    },
    acceptAnswer: (sdp) => pc.setRemoteDescription({ type: 'answer', sdp }),
    addCandidate: (candidate) => pc.addIceCandidate(JSON.parse(candidate) as RTCIceCandidateInit),
    close: () => {
      pc.onicecandidate = null;
      pc.ontrack = null;
      pc.oniceconnectionstatechange = null;
      pc.close();
    },
  };
}
