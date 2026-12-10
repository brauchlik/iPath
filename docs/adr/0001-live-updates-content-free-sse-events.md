# 0001: Live updates are content-free SSE events, the client refetches

- Status: accepted (LIVE1, 21 Nov 2026)
- Deciders: The maintainer, the architect (architecture)

## Context

The sidebar badges ("New cases", "New comments"), the unread number of each group and the case lists must follow what other people do
(a case is published, a comment is posted) without the browser asking the database all the time. the architect: load some stats once, then update
on the fly over the SSE stream and user actions; the maintainer: something new is harmless, only content would be not good.

What exists: one in-memory `NotificationBroadcaster` with a per-account stream (`GET /api/notifications/stream`), one stream per browser
(a tab holds a Web Lock and passes the events to the other tabs), the counts of NEW1 (`CaseReadState`, one definition of "new"), and the
one client store for groups and counts (`useGroups`).

## Decision

1. **A live update is a content-free event on the existing per-account stream; the client refetches.** The events are `case-posted`
   `{groupId, caseId}`, `comment-posted` `{groupId, caseId}`, `case-visited` `{caseId}` and `counts-reset` (no payload). Ids and kind only:
   no title, name, text or count is ever in an event (the payload is built from the two ids and nothing else, `LiveSignal`).
2. **The client then asks the server:** one small request per group (`GET /api/groups/{id}/counts`: the group's row and the two sidebar
   badges, same access filter as the lists), debounced; the whole snapshot after `counts-reset`, `case-visited` and a reconnect. The
   client never adds or subtracts; NEW1's query stays the only place that decides what is new.
3. **The server decides the recipients, per recipient, with the existing rules,** after the change is committed: only the owners that have
   a stream open are looked at (`ContentAccess.AcrossGroups` for the case, `VisibleComments` for a comment), never the author. A comment in
   a blind case goes only to those it is visible to at that moment. Events are raised by the handlers through `IAppDbContext.RaiseLive` and
   queued by `AppDbContext` after a save that committed and then computed and sent **after the response**, in the dispatcher's own scope with its
   own token (one dispatch after the other, in the order raised); a failed save, a transaction of someone else's, imports and unpublish, draft
   and trash raise nothing.
4. **An open list never changes by an event.** The case list shows "N new cases, reload" (events counted by case id, dedupe, scope of the
   list); the reader decides when the list moves.
5. **Single-server assumption.** The broadcaster is in memory and there is no backplane. With two servers an account's events would only
   come from the server that holds its stream, and an event raised on the other server would not reach it. Nothing in this decision builds
   for more than one server.

## Consequences

- No counter table, no server-side counter cache: the numbers are always computed by the read path, so they cannot drift.
- Cost per published case: one query for the admin flag of the candidates plus one access query per open stream owner (at most
  `Notifications:MaxStreams`, default 500); a comment: the same, with two queries per owner (case, then comment visibility). Each recipient
  stream that wakes also runs its usual `CheckNotificationStream` query before it writes. Nothing for users without a stream (no scope is
  even created). `counts-reset` and `case-visited` cost no query. This work is off the request: it runs after the response, and a log line
  gives the events, the number of recipients and the elapsed milliseconds (counts only). A burst of events costs the client one request per group.
- On shutdown the dispatcher cancels what is still running and waits at most five seconds; a live event that is lost this way only costs a
  stale number until the next refetch.
- A dropped event (a full buffer of a slow stream, 64 live events) is replaced by `counts-reset`; the heartbeat poll of a stream that is
  down or was taken over (`replaced`) also takes the snapshot. A window falls out of "new" with time: a refetch on page load and on
  reconnect is enough, there is no timer.
- A reviewer has one rule to check: nothing but ids and the event name may be written to the stream (`LiveSignal.Payload`).
- With more than one server this has to change: a backplane (for example Postgres `LISTEN/NOTIFY` or Redis) that carries the same
  content-free events to the broadcaster of every server, each server then applying the recipient rule to its own streams.

## Alternatives rejected

- **Counters pushed in the event** (new/unread numbers in the payload): the number depends on the recipient, so it would be computed
  and sent per recipient anyway; it puts derived data on the wire, can disagree with the read path and invites more fields (titles, names)
  over time. Refetching keeps one definition and an event that can be shown to anyone.
- **A server-side counter cache or counter table:** a second source of truth that must be kept in step with membership, blind comments,
  the 30-day window and visits; the NEW1 read path is fast enough for one group at a time.
- **Polling the counts:** the load the sprint wants to remove ("checking new all the time on db is dangerous"), and slower for the reader.
  The existing 60 s poll stays only as the fallback when the stream is not available.

## Addendum (LIVE2, 27 Nov 2026): a new group, and what the app does with `counts-reset`

- **A missing event.** A group created with the community's members (`Inherit`, the form's default, or `InheritDelta`) has members at once without a membership row, so no
  handler raised `counts-reset` and an open "My groups" page kept its old list until a reload. `CreateGroup` now raises it (`LiveEvent.CountsResetForGroup`): the group id only picks
  the recipients (the open streams of the people who are members of it now, `EffectiveMembers.Pairs`) and is not sent; the signal is the same plain `counts-reset`. No new event
  kind: the client's answer to `counts-reset` (take the whole snapshot) is exactly what is needed. A group of its own (`Own`) has no members yet and raises nothing; adding people
  to it raises the event per person as before.
- **The web page asks when it opens.** "My groups" refetches the shared list when it opens (without blanking it), so an event that did not arrive (stream down, buffering proxy,
  reconnecting) leaves the list old only until the next visit to the page, not until a reload.
- **`counts-reset` also means "your read state changed".** The kind is not only about memberships: marking a group read raises it too (`MarkGroupReadHandler`, when at least one case
  was unread), and a dropped event is replaced by it. A client cannot tell the causes apart (the event is content-free on purpose), so it must treat it as "take the whole snapshot",
  never as "a membership changed".
- **The app's copy follows the group list, not every event.** A `counts-reset` makes the app wait (`policy.membershipFollowMs` plus a random 0 to `policy.membershipJitterMs`, so that many phones do not fetch at the same instant; a burst is one run, one run at a time) and fetch the group list (`manager.onCountsReset`). It stores the list and requests a sync only if the list differs from the stored one
  (a group is new or gone, or its name or the person's role changed; the unread and total numbers do not count), so a mark-read leaves the stored list and the sync alone. The syncs it
  starts are at least `policy.membershipSyncMinMs` (60 s) apart, with one more at the end of the interval if events came meanwhile, so the last event is never lost; the first one after an idle period
  follows the wait at once. The cases of a new group arrive by the sync's visible ids (ADR 0003), a group the person left goes with its cases the same way. Not while the copy is locked or
  closed (then the shared logic only refetches the numbers, as on the web). An older answer of the group list never replaces a newer one, in memory or in the stored copy, and a copy that is locked or closed when the answer comes is not written.

## Addendum (UPLOAD2, 4 Dec 2026): `case-files-changed`

- **A new kind.** `case-files-changed` `{groupId, caseId}` is raised when a file or folder is stored in or removed from a case, by any route that goes through the upload, folder and removal handlers: the browser upload, the chunked `complete`, an upload link, an API token, the e-mail import, and the delete. Ids and kind only, as before (`LiveSignal`); the client refetches the case.
- **The actor is not excluded here.** The rule "the author never gets the event" (decision 3) belongs to `case-posted` and `comment-posted`, where the actor knows what they did. A file may be stored by another program for the same user (the slide converter on the owner's upload link has no session of its own), and the owner's open case page must update. The recipients are everyone who sees the case now (`ContentAccess.AcrossGroups`, the case's own state: a draft only its owner) and has a stream open, the actor's own streams included.
- **No per-connection exclusion.** A browser holds one stream for all its tabs (a Web Lock; the holder relays the events), so "the connection that made the change" is not a thing the server can tell from another tab of the same browser, and excluding it would keep a second tab stale. A page that uploaded something itself and then also gets the event refetches twice at worst (the case page and the wizard debounce a burst into one read).
- Imports of legacy data, draft and trash of a whole case, and reordering raise nothing.

## Note (ROOMCHAT1): the case room's own stream

- This decision is about the per-account notification stream. The case room has a stream of its own (`GET /api/rooms/{id}/stream`, CR1) that carries content to the members of that one room only: the room's snapshot, the audio signalling (ADR 0005) and the room chat (ADR 0006), memory only and never logged.
