# 0005: Live audio in the case room: signalling over the room channel, WebRTC between the browsers

- Status: accepted (AUDIO1, 6 Dec 2026)
- Deciders: The maintainer, the architect (design), the project lead (build decisions)
- The wire contract: `docs/api-for-ui.md` section 7g. The optional relay server: `deploy/compose.coturn.yml`.

## Context

People in a live case room (ADR 0001's room channel is separate: that one is the per-account stream) want to talk while they look at the same image. The audio must stay between the people: iPath
has no media server and records nothing. Browsers send audio to each other with WebRTC; to set up a call they exchange short text messages (an SDP offer or answer, then ICE candidates), the
**signalling**, which the room's own channel can carry. The room channel already carries the presenter's viewport, so it is the natural place; what is new is the content of the messages.

## Decision

1. **Audio only, a full mesh** of at most 6 members (`Rooms:Audio:MaxMembers`): every member in the audio holds one connection to every other. No recording, no mute, no video, no media server. The
   server never touches the audio; nothing about it is stored.
2. **Audio membership is room state on the server**: `inAudio` per member in the snapshot, `audioAvailable` and `audioFull` for the room. Leaving the room, being removed, the room closing, or the
   member's last stream ending ends the member's audio.
3. **Signalling goes over the room channel, with a queue of its own.** `POST /api/rooms/{id}/audio/signal` takes `{to, kind, data}` (kind `offer`, `answer` or `candidate`, at most 16 K characters of text), only from an
   audio member to another audio member **of the same room**; the sender is the caller's own member id, never a field of the request. The message waits in the receiver's small bounded queue and goes out
   as its own `event: signal` on their stream, in order, never merged with the coalescing snapshot events. A full queue drops the sender's oldest message and counts it (a number, nothing else).
4. **The exception to ADR 0001's rule that live events carry no content:** SDP and ICE candidates contain **network addresses** of the sender (the address in the local network, the public address
   seen by a STUN server, the relay's address). A member in the audio therefore learns the network addresses of the other members they connect to. That is how a direct connection between browsers
   works, and it is the price of the audio; it is limited as follows: the message is addressed to one member of the same room; it is kept in memory only, in that member's queue, until written to
   their stream; it is never stored in a database or a file, and **never logged** (not the SDP, not a candidate, no address: counts at most). The room's invitation and the audio button are the
   consent: nobody is in the audio unless they chose it, and a guest's audio is as visible to the room as a member's.
5. **ICE servers are configuration, never code.** `Rooms:Audio:IceServers` lists the servers the browsers may use: STUN entries (addresses, no credentials) and/or TURN entries (addresses plus the
   shared secret of the administrator's own coturn). The default is an empty list, which means **no audio button anywhere**: iPath names no external server itself. The administrator may list a public
   STUN server; then **that STUN provider sees the participants' public IP addresses** (no audio passes through it). A TURN relay is the administrator's own coturn; it carries the audio of
   participants whose networks block direct connections, which is why it is optional. `POST /api/rooms/{id}/audio/credentials` returns the configured entries for a member of a live room: STUN as listed,
   TURN with short-lived credentials by coturn's REST scheme (`username = "<unix expiry>:<member id>"`, `credential = base64(HMAC-SHA1(secret, username))`), valid for
   `Rooms:Audio:CredentialMinutes` (60); `Cache-Control: no-store`. The secret is never in a response, a log, the snapshot or an error.
6. **The browser's permission:** `Permissions-Policy` says `microphone=(self)` (it was `()`); the browser still asks the person. Camera, geolocation and payment stay off.
7. **coturn may run on another host** than iPath: iPath only needs the TURN address and the shared secret in its configuration.

## Consequences

- Members of a room see each other's network addresses when they are in the audio together. A later switch can hand the browsers `iceTransportPolicy: "relay"`, so that only the relay's address is
  exposed: not built now (it needs a TURN server for everybody, and then every call goes through it).
- A 6-member mesh is 5 upstream audio streams per member (a few tens of kbit/s each): fine for voice. More members need a media server, which is out of scope.
- TURN credentials expire after `CredentialMinutes` (60 by default, not shortened by the room's remaining time, because the room's timeout is inactivity and an active room outlives a shorter credential). A call relayed through TURN that lasts longer may drop and has to be joined again; direct connections are unaffected. Raise the setting for longer sessions.
- A member is in the audio only while they have an open room stream (`audio/join` is refused without one, and the audio ends with the last stream), so "in the audio" always means "can be sent a message".
- The relay is hardened for sharing a host with other services: UDP relays only (`no-tcp-relay`), no peers in private, loopback, link-local or reserved ranges (IPv4 and IPv6) and none at the relay's own address.
- The signalling queues, like the rooms, live in one process (ADR 0001).

## Amendment (AUDIO2): the owner's voice-room switch

- A live room has a voice-room switch, **off when the room opens**. Only the room's owner switches it (`POST /api/rooms/{id}/audio/switch {on}`, the same owner check as switching the case or ending the room); a presenter or a guest cannot.
- While it is off nobody can join the audio, get ICE credentials or send a signalling message (409 `Room.AudioOff`); the snapshot carries `audioOn` so every page shows it.
- Switching it **off ends the audio for everybody at once**, by the same path as each member leaving the audio (flags and queued messages go; the pages release their microphones). Switching it on joins nobody: each person still joins and answers the browser's microphone question.
- The flag lives only in the in-memory room, like the rest of the room; a new room starts off again.
- Switching off ends the audio **for cooperating clients**: the server refuses signalling at once and every iPath page closes its connections and microphone on the next snapshot, but peer-to-peer connections already open are between the browsers, and TURN credentials already handed out end on their own at the latest after `CredentialMinutes`.
- A room whose owner has left keeps the state it was in (on or off) until the room ends by its own timeout; nobody else can switch it.
