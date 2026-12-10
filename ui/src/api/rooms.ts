import { request } from './http';

const id = (value: string) => encodeURIComponent(value);

// The case room (CR1, api-for-ui.md section 7g). Every address is a path; the invitation token only ever goes in the body of join.
export interface RoomViewport {
  x: number;
  y: number;
  zoom: number;
}

export interface RoomPointer {
  x: number;
  y: number;
  visible: boolean;
}

export interface RoomParticipant {
  id: string;
  name: string | null;
  guestNo: number | null;
  isOwner: boolean;
  isPresenter: boolean;
  inAudio: boolean;
}

export interface RoomYou {
  memberId: string;
  isOwner: boolean;
  isPresenter: boolean;
  isGuest: boolean;
}

export interface RoomSnapshot {
  roomId: string;
  version: number;
  caseId: string | null;
  imageId: string | null;
  viewport: RoomViewport | null;
  pointer: RoomPointer | null;
  presentationEnded: boolean;
  ownerPresent: boolean;
  timeoutMinutes: number;
  you: RoomYou;
  participants: RoomParticipant[];
  // AUDIO1: an ICE server is configured; the audio of the room already has the most members it may have
  audioAvailable: boolean;
  audioFull: boolean;
  // AUDIO2: the owner has switched the voice room on (off when the room opens; always false without audio)
  audioOn: boolean;
}

export interface RoomImage {
  id: string;
  mode: 'image' | 'dzi' | 'thumbnail';
  title: string | null;
  contentType: string;
  available: boolean;
}

export interface RoomComment {
  id: string;
  author: string | null;
  text: string;
  postedOn: string;
  imageId: string | null;
}

// comments: null for a blind case (never a count).
export interface RoomCaseView {
  caseId: string;
  title: string;
  images: RoomImage[];
  comments: RoomComment[] | null;
}

export interface RoomCandidate {
  id: string;
  title: string;
  publishedOn: string | null;
}

export interface RoomJoined {
  roomId: string;
  memberId: string;
  isOwner: boolean;
}

export interface MyRoom {
  roomId: string;
  caseId: string | null;
  createdOn: string;
}

export interface RoomSyncBody {
  imageId?: string;
  viewport?: RoomViewport;
  pointer?: RoomPointer;
}

// AUDIO1 (api-for-ui.md section 7g): the ICE servers of the room's audio (STUN as they are, TURN with short-lived credentials; expiresAt is null
// when nothing needs any), the members already in the audio when this one joined, and the signalling message a member sends to another.
export interface RoomIceServer {
  urls: string[];
  username: string | null;
  credential: string | null;
}

export interface RoomAudioCredentials {
  iceServers: RoomIceServer[];
  expiresAt: string | null;
}

export type RoomSignalKind = 'offer' | 'answer' | 'candidate';

export interface RoomSignal {
  from: string;
  kind: RoomSignalKind;
  data: string;
}

export const startRoom = (caseId: string) => request<RoomJoined>('POST', '/api/rooms', { caseId });

export const myRooms = () => request<MyRoom[]>('GET', '/api/rooms/mine');

export const joinRoom = (roomId: string, token: string | null) => request<RoomJoined>('POST', `/api/rooms/${id(roomId)}/join`, { token });

export const leaveRoom = (roomId: string) => request<void>('POST', `/api/rooms/${id(roomId)}/leave`);

export const roomStatus = (roomId: string) => request<RoomSnapshot>('GET', `/api/rooms/${id(roomId)}`);

export const roomCaseView = (roomId: string) => request<RoomCaseView>('GET', `/api/rooms/${id(roomId)}/case-view`);

export const syncRoom = (roomId: string, body: RoomSyncBody) => request<void>('POST', `/api/rooms/${id(roomId)}/sync`, body);

export const takePresenter = (roomId: string) => request<void>('POST', `/api/rooms/${id(roomId)}/presenter`, { take: true });

export const handOverPresenter = (roomId: string, to: string) => request<void>('POST', `/api/rooms/${id(roomId)}/presenter`, { to });

export const switchRoomCase = (roomId: string, caseId: string) => request<void>('POST', `/api/rooms/${id(roomId)}/case`, { caseId });

export const roomCandidates = (roomId: string) => request<RoomCandidate[]>('GET', `/api/rooms/${id(roomId)}/cases`);

export const inviteToRoom = (roomId: string) => request<{ link: string; timeoutMinutes: number }>('POST', `/api/rooms/${id(roomId)}/invite`);

export const closeRoom = (roomId: string) => request<void>('POST', `/api/rooms/${id(roomId)}/close`);

export const roomStreamPath = (roomId: string) => `/api/rooms/${id(roomId)}/stream`;

export const roomAudioCredentials = (roomId: string) => request<RoomAudioCredentials>('POST', `/api/rooms/${id(roomId)}/audio/credentials`);

export const joinRoomAudio = (roomId: string) => request<{ peers: string[] }>('POST', `/api/rooms/${id(roomId)}/audio/join`);

// AUDIO2: the owner's voice-room switch (off ends everybody's audio).
export const switchRoomAudio = (roomId: string, on: boolean) => request<void>('POST', `/api/rooms/${id(roomId)}/audio/switch`, { on });

export const leaveRoomAudio = (roomId: string) => request<void>('POST', `/api/rooms/${id(roomId)}/audio/leave`);

export const sendRoomSignal = (roomId: string, to: string, kind: RoomSignalKind, data: string) => request<void>('POST', `/api/rooms/${id(roomId)}/audio/signal`, { to, kind, data });

// ROOMCHAT1: the room's chat (memory only on the server, gone when the room ends). A message arrives on the room stream as `event: chat`
// for every member with an open stream, the sender's own page included; the sender is the caller's member, set by the server.
export interface RoomChatMessage {
  id: string;
  memberId: string;
  name: string | null;
  guestNo: number | null;
  text: string;
  sentAt: string;
  // The message was in the room before this stream opened (the history a new stream starts with).
  replay: boolean;
}

export const sendRoomChat = (roomId: string, text: string) => request<void>('POST', `/api/rooms/${id(roomId)}/chat`, { text });
