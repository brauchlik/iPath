# 0006: Text chat in the case room, in memory only

- Status: accepted (ROOMCHAT1, 10 Dec 2026)
- Deciders: The maintainer, the project lead (build decisions)
- The wire contract: `docs/api-for-ui.md` section 7g ("Room chat"). Builds on the room channel of ADR 0005.

## Context

People in a live case room want to write short notes to each other (a question while someone is talking, a link to read later, for those without a microphone). The maintainer decided
that the chat is **not saved**: it belongs to the live room and is gone when the room ends, and everyone in the room may write (members and guests).

## Decision

1. **In memory, in the room.** The room (`RoomStore`) keeps its last **200** messages `{id, memberId, name, guestNo, text, sentAt}`. No database, no file, no log of the text; they go when the
   room ends (closed by the owner, empty, expired) by the same cleanup as everything else in the room. A server restart loses them, like the room itself.
2. **Who writes:** any member of the live room with an open room stream, a guest included (the same caller resolution as the other member routes). A member without a stream is refused
   (`409 Room.NoStream`), anyone else gets the room's one 404. The sender is the caller's member, set by the server; its shown name is the one the room already shows (a guest is "Guest n").
3. **Limits:** plain text, line breaks kept (more than two in a row become two), other control characters and invisible ones removed (bidi embeddings, overrides and isolates, zero-width space, BOM, line and paragraph separators; the zero-width joiner and variation selectors stay for emoji), trimmed, at most **1000 characters** after that, not empty (`400 Room.InvalidChat`); at most **5 messages per
   member in 10 seconds** (`429 Room.ChatRateLimited`). Fixed in code, not settings.
4. **Delivery:** `POST /api/rooms/{id}/chat` answers 204; the message goes out as its own `event: chat` on every open stream of every member of that room, the sender's included. A new stream
   (a late joiner, a reload) starts with its snapshot followed by the room's kept messages, so nobody needs a second route; the page keeps each message once by its id. A stream only ever
   writes the chat of its own room and only while its member is still in it.
5. **Content on the room stream.** ADR 0001's rule (ids and kind only) is about the per-account notification stream; the room stream is a channel of its own and
   always carried what the room shows to its members (names, the shared view), and ADR 0005 added the signalling text. The chat adds the text people type into the room,
   limited the same way: only to the members of that room, memory only, never logged (the message records' `ToString` leave the text out), gone with the room. A new stream
   marks the messages it starts with as `replay: true` (they were in the room before it opened), so a page does not count its first history as unread.
6. **The page shows the text as plain text** (no HTML, links not made clickable).

## Consequences

- What a guest or member wrote is seen by everyone in the room at that moment and by those who join later while the room lives; it is not part of the case, its comments or any export.
- Nobody can read the chat after the room has ended, not even an administrator. Something worth keeping belongs in a case comment.
- Memory: at most `Rooms:MaxRooms` (50) rooms × 200 messages × 1000 characters × 2 bytes, about 20 MB plus object overhead in the worst case. A replay on a new stream can be about 1.2 MB of text at worst (JSON escapes `<`, `>` and `&` as six-character `\u003C` sequences).
- Like the rooms, the chat lives in one process (ADR 0001).
