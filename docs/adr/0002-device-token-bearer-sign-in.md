# 0002: A paired phone signs in with a device token (second sign-in path), default deny

- Status: accepted (MOB1, 22 Nov 2026)
- Deciders: The maintainer, the architect (architecture, token scope), the import owner (device table, account check on every use)

## Context

The mobile app (M2) must read cases and comment from a phone. The web UI signs in with a cookie (`__Host-iPath`, 14 days sliding, security stamp
checked every 2 minutes). A phone's web view has its own origin (`https://localhost` in Capacitor on Android), so the cookie, which is `Secure`,
`SameSite=Lax` and `__Host-`, is not a way in, and a password typed on a phone is exactly what the app should not hold. The account must stay the
one place that decides: banned, locked, disabled, not yet taken over, terms, roles, group and community rights are read from the database on every
request, never from what a credential said when it was issued.

## Decision

1. **A second sign-in path, next to the cookie: `Authorization: Bearer <device token>`.** The default authentication scheme is a policy scheme: a
   request **without** the `__Host-iPath` cookie and with a bearer header is a device request; any other request is a cookie request. **A request
   with both counts as a cookie request** (the token is not looked at), so a page that holds a session cannot be made to act as a device and the
   cookie's CSRF rule is not weakened. The device identity carries the account id and the device id, and **no security stamp**: a password
   change of the signed-in person does not end a device; removing it, banning, locking or disabling the account does. **The recovery steps, which exist to throw
   everyone else out, remove the account's devices as well** (Fable review, decided 22 Nov): the reset by link ("forgot password"), an admin setting the password and the
   break-glass reset set `RemovedOn` on every active device in the same save and close their open streams after it; the "password changed" mail says so ("pair them again").
2. **The token is 256 random bits (`ipd_` + base64url), shown once, stored as its SHA-256 hex only** (`Devices.TokenHash`, unique). A hash of a token
   that long needs no slow password hash; a reader of the table (a backup, a SQL tool) cannot use a row. The token lives only in the redeem answer
   (`no-store`), the app's secure storage and the `Authorization` header. Never in a URL, a log, a trace, a mail, an exception or an audit entry:
   failure messages of the handler are fixed texts, request logging and OpenTelemetry capture no headers, and a test drives pairing, use, refusals and
   removal at Verbose log level and asserts that no code and no token (right or wrong) appears in any log event.
3. **Pairing code: 8 symbols from 32 (no `I O 0 1`), single use, 5 minutes, bound to the account that created it, held hashed in memory.** The
   device table is the only schema change, so codes are in an in-memory store (`PairingCodes`, singleton) like the broadcaster (ADR 0001: one
   process). One live code per account (a new one replaces the old; this bounds the store by the number of people pairing), expiry read from `TimeProvider`.
   Wrong, used and expired codes are all "not in the store": one answer (`400 Pairing.CodeInvalid`), one cost. The redeem endpoint is anonymous and limited per
   client address (default 10 a minute, wrong guesses count); at 40 bits with one live code per account and 5 minutes, guessing is not a
   realistic way in. The redeem runs in the creator's `AccountGate` turn (the code names the account), uses the code up first (one of two concurrent
   redeems wins), then checks the creator with `User.ActRefusal()` (a creator banned after the code was shown gives the same uniform answer) and the
   device limit again. A restart loses pending codes; the person makes a new one.
4. **Token scope (the architect): default deny.** A bearer request reaches only endpoints marked `AllowedForDevices`: read groups, case lists, cases with their
   comments, counts, images, thumbnails, slide descriptors and tiles, the live stream, post a comment, the visit and "mark group read" marks (so the "new" counts clear), the read-only identity (`GET /api/account/me`), the device's own row and the version. Everything
   else answers `403 Device.NotAllowed` from one guard (`DeviceScopeMiddleware`, before authentication, so it also covers anonymous endpoints: a
   device token never reaches the sign-out, which ends the browser's streams, or the registration) and **without looking at the token**, so a valid and
   a wrong token get the same answer. Not reachable: admin, account changes, creating codes, listing or removing devices (a device reads only its own row),
   uploads, case create and edit, import, rooms, feedback, messages. **The marked set is a committed list**
   (`test/iPath.Api.Tests/Conventions/DeviceAllowedEndpoints.txt`); a convention test walks the real endpoint table and fails, naming the endpoint, when the marked set and the
   list differ, and a second test sends a valid token to **every** unmarked endpoint and expects the guard's own code (so a 401 or a 403 of the authorizer
   cannot stand in for it). A new endpoint is therefore never reachable by a device unless a person adds it to the list in a reviewed change.
5. **The cookie's account checks on every request.** `DeviceAuthenticator` reads the device (not removed, not unused for `Mobile:TokenUnusedDays`) and the account
   (`User.ActRefusal()`: banned, disabled, not confirmed, locked by an admin, not taken over; a deleted account has no row and its devices are deleted
   with it) on each request; roles, group and community rights are the authorizer's, as for a cookie, and the terms gate runs after authorization as for a cookie.
   Refusals are `401`. A second check after authentication refuses a principal that carries the device claim on any endpoint not marked `AllowedForDevices` (`DevicePrincipalGuardMiddleware`), so the rule holds from the principal and not only from the header. Everything a device does is audited with the account id and `deviceId` in the payload. `Devices.LastUsedOn` is written by one set-based conditional update (`WHERE last_used_on IS NULL OR last_used_on <= now - 5 minutes`)
   outside the request's tracked context, so no save of the request carries it, no audit field is stamped, and the cost is at most one small write per device every 5 minutes.
6. **CSRF and CORS.** The origin check keeps its rule for requests with a cookie. Without a cookie it is skipped for a bearer request from an origin in
   `Mobile:AllowedOrigins`, and for the one pairing call (`POST /api/devices/pair`, no token yet) from such an origin; any other origin and any cookie request
   is judged as before (`Request.CrossOrigin`). CORS answers only those origins (default `https://localhost`; a wildcard or a path stops the host at
   start), methods GET and POST, the headers `Authorization` and `Content-Type`, **no credentials mode** (the token is not a cookie).
   `UseCors` runs before the origin check and authentication, so preflights never reach the fallback policy.
7. **The live stream works with the token, one stream per device.** The account's check at every heartbeat (`CheckNotificationStream`) looks at the device row
   instead of the security stamp, so a removed or expired device and an account that can no longer act end the stream within one heartbeat; removing a device ends its stream at once.
   `NotificationBroadcaster` keeps its limits (5 streams per account, `Notifications:MaxStreams`) and the oldest-first eviction, with one addition: a subscription carries
   a **source key** (the device id for a bearer stream, none for the cookie), and a new stream whose key equals an open one replaces it. Without it a phone on a flaky
   link reopens its stream while the server still holds the half-dead old ones until the next heartbeat write fails, and five of those evict the browser's stream. A browser sign-out
   ends the browser's streams only. The opens per minute are counted per device for a device, per account for a browser.
8. **Lifetime and cap (the maintainer, 22 Nov).** A device unused for `Mobile:TokenUnusedDays` (default 90; from `LastUsedOn`, else `PairedOn`, boundary: refused from exactly that
   time) is refused and shown as expired; no extra column is needed. At most `Mobile:MaxDevicesPerAccount` (default 5) active devices per account, checked when a code is
   created and again when it is redeemed. Every pairing mails the account (device name, time, link to "My devices", never the token or the code) and is an audit entry
   (`Device` `Paired` / `Removed`, device id and name).
9. **"My devices" (web).** The pairing text `ipath://pair?server=<App:PublicBaseUrl>&code=<code>` is drawn as a QR code by **qrcode-generator 2.0.4** (Kazuhiko Arase,
   MIT, no dependencies, no network access), as one SVG path built from the module matrix: no markup of the library is ever inserted into the page. The code, the server address and a
   countdown are in plain view; the code lives in the page's component only and is never put into an address or stored, and the answers that hold a code or a token are `no-store`.
   The licence notice is in `THIRD-PARTY-NOTICES.md`.

## Consequences

- A leaked token is a read-and-comment credential for one account until it is removed, the account is blocked or has its password reset by a recovery step, or it is unused for 90 days. It cannot change the account, pair
  more devices, upload or administer. The person (or an admin, by locking the account) ends it at once.
- Every bearer request costs two small reads (device, account) plus the authorizer's own reads; the tile and image endpoints are the busy ones, and their per-user limit applies per account.
- The pending codes are lost on restart and are not shared between servers. With more than one server the store would have to move into the database (a table) or a shared cache, as ADR 0001's broadcaster would.
- A clean import into a fresh database starts with no paired devices (users pair again); a re-import leaves `Devices` alone, and an account the import blocks stops its devices at the next request.
- Removing a device is allowed while the site is read-only (a security action that ends access); creating a code and pairing are writes and stay blocked.
- Anything the app needs beyond the list (notification list, comment forms, neighbours, file downloads, communities) is one marked endpoint and one line in the list, reviewed.

## Alternatives rejected

- **A ticket in the stream URL** (a short-lived token in `?ticket=`, because `EventSource` cannot set headers): URLs end up in nginx access logs, proxy logs, browser history and span names; a ticket needs
  its own store, expiry and single-use rule; and it is a second credential kind to review. The app reads the stream with `fetch` and the `Authorization` header, which also keeps the token out of every URL.
- **A cookie for the app:** the web view's origin, `__Host-` and `SameSite` make it unreliable, and it would put the session under the cookie's wider reach (everything the web UI may do).
- **A JWT or a refresh/access token pair:** a self-contained token carries claims that go stale (a ban, a role change, a lock) and needs a revocation list to be safe; an opaque token that is looked up on every request is simpler and exactly as revocable as the cookie's account checks require.
- **A `PairingCodes` table:** a second schema change nobody had agreed, for rows that live five minutes; the in-memory store fits the single-process decision of ADR 0001 and keeps the codes out of every backup.
- **Slow hashing of the token (Argon2, PBKDF2):** the token has 256 bits of entropy; a slow hash would only cost every request.
- **Allow the bearer scheme everywhere the cookie works, deny a list:** a new endpoint would be device-reachable by default. Default deny with a committed list makes the reachable set a reviewed fact.

## Addendum (MOB2, 22 Nov 2026): the app's own removal, and what the version-1 screens call

- **`DELETE /api/devices/self`** is the one removal a token may make: the id comes from the token's device claim (`ICurrentUser.DeviceId`), so no request can name another device; `DELETE /api/devices/{id}` and `GET /api/devices` stay unmarked. It is marked `AllowedForDevices` and `AllowedWhileReadOnly`, closes the device's stream, and the CORS policy of the app's origin now allows DELETE (it allowed GET and POST). The committed list has 21 endpoints.
- **`GET /api/files/{id}`** (the stored file, range requests) was added: the viewer reads a pyramid TIFF / SVS slide from it, so a version-1 screen needs it. It is the same read right as the case's images and slides (the caller must see the case), shares the per-account `files` limit, and the app shows no download or "open original" link (a link cannot carry the header).
- A refused device token answers `401` with a problem code (`Device.Removed`, `Device.Expired`, `Device.Refused`) so the app can show the right screen; a wrong token and a blocked account share `Device.Refused`.
- **CORS** now also allows the request header `Range` and exposes `Content-Range`, `Accept-Ranges` and `Retry-After` (a cross-origin page sees no other response header): the pyramid TIFF is read by byte range and the stream's back-off reads `Retry-After`. Methods: GET, POST, DELETE. Still no credentials mode, still only the configured origins.
- Nothing else was added to the list. The version-1 screens call only marked endpoints (the app's data layer, shared components switched off where they would call others: comment forms, edit/lock/delete of comments, hidden cases, case responses). Neighbours, `/files/{id}`, notification list, comment forms and comment edit stay unmarked.

### Review fixes (MOB2 security review, 22 Nov)

- **Media is never cached on the phone.** For a bearer request the image, thumbnail, file, descriptor and tile endpoints answer `Cache-Control: private, no-store` and no ETag (one endpoint filter on the two route groups; a cookie request keeps `private, no-cache` and `private, max-age=86400`). The web view's disk cache is unencrypted, survives an unpair and would answer a tile for a day without the access check. The viewer keeps what it shows in memory.
- **`GET /api/files/{id}` for a device reads slides only** (`VisibleImages.Slides`: the pyramid TIFF / SVS and .dzi.zip by range), not the case's other attachments or the originals; the cookie's download is unchanged. A case outside the account's groups is 404 as before. Bearer tests: a 206 range read with `Content-Range`, an attachment is 404, a foreign slide is 404.
- **`DELETE /api/devices/self` is `AllowedBeforeTerms`** (it only ends access), so an account that must accept the terms can still end the device from the phone; the gate still refuses everything else (pinned list updated).
- **App side:** tiles of a DZI slide are addressed by the app from the file's own address, never from the descriptor's root-relative `Url`; the tile cache key never holds the request headers; no token-carrying request follows a redirect (`redirect: 'error'`); Capacitor logging is `none` and the web view is not inspectable (the default writes the stored pairing, token included, to logcat in a debuggable build); the Android project has no FileProvider, excludes everything from backup and device transfer, and has no template tests; only `Device.Removed` and `Device.Expired` end the pairing (the stored token is deleted at once), `Device.Refused` and a 401 without a reason show a "cannot be used right now" screen and keep it; every status screen offers "remove from this phone" (the server is told when it can be reached); a `Retry-After` is capped at 5 minutes.
- **Follow-up, not done:** a Content-Security-Policy meta tag for the app's page (review 7). It needs a test on a phone (Capacitor's bridge script, OpenSeadragon and the GeoTIFF worker); the suggested policy is in the review.

## Addendum (MOB3, 22 Nov 2026): the sync endpoint is on the list

- **`POST /api/sync`** is marked `AllowedForDevices` and `AllowedWhileReadOnly` (it only reads; POST because the request carries id lists), so the committed list has 22 endpoints. It answers case content, not ids only, so ADR 0001's content-free rule does not apply to it; the rule that does: the same access filter as the case page on every call, `Cache-Control: private, no-store`, rate-limited per account. Design and reasons: ADR 0003.
- `POST /api/cases/{id}/comments` (already on the list) takes an optional client-chosen `id`; the same id returns the existing comment only to its author on the same case, every other match is an unknown comment (`404 Comment.NotFound`).
- The sync answer of a bearer request is the one response that is compressed (gzip); nothing else is, and the proxy template switches gzip off for `/api/`. A device token never reaches a compressed answer that holds a token.

## Addendum (MOB8, 2 Dec 2026): tasks and the bell on the phone

- Eight endpoints are marked `AllowedForDevices` (the committed list has 30 entries; `GET /api/notifications/unread-count` and the stream were already on it): `GET /api/tasks/mine`, `GET /api/tasks/waiting-count`, `POST /api/tasks/{id}/accept`, `POST /api/tasks/{id}/decline`, `POST /api/tasks/{id}/return`, `GET /api/notifications`, `POST /api/notifications/{id}/read` and `POST /api/notifications/read-all`.
- The rule is the cookie's: the handlers are the same, ask the authorizer for the account (`Permission.UseContent`, so a banned, locked or not-yet-taken-over account is refused as for a cookie) and read the task or row by the account id. The device acts as its account: another account's task is `403`, another account's notification row is `404`, a case the account may not view is named by id only (the title is left out). None of them touches 2FA, a role change or an admin function. Accept, decline and return only change the task of the signed-in assignee and its notification rows.
- Stays refused for a device (`403 Device.NotAllowed`, pinned by a test): `complete`, `cancel`, assigning, taking, requesting a follow-up, the group's task desk, deleting a message, sending a message and the notification settings.
- **Message texts are readable by a device.** The bell list `GET /api/notifications` carries the plain text of the account's own in-app messages (`NotificationDto.Text`), so a paired phone reads them, read-only (the notification screen shows them). This widens what ADR 0002 item 4 listed as not reachable ("messages"); sending, replying to and deleting messages stay refused. A message is addressed to the account, the same read right as in the browser.
- The app shows a local system notification for a new bell row. The live stream gives the id and the kind of the row (ADR 0001); the notification says only the kind and a count ("New task", "3 new comments"), never a case title, a name, a body site or a message text, so a locked screen holds nothing about a patient.

## Addendum (PUSH1, 3 Dec 2026): the push token of a device (optional push with the app closed)

- **A new device field**, `Devices.PushToken` (nullable text, at most 512 characters, no backfill, null for every device): the phone's Firebase registration token. Agreed with the import owner (2 Dec): the import never writes it, a re-import leaves `Devices` alone.
  It is cleared with the device (`Device.Remove`, so every path that removes a device), by an expiry the sender notices, and when Firebase calls the token unregistered; the row's removal with the account takes it along. It is never returned by any endpoint, never in an audit
  payload, a log line, a trace, `case.json` or an export.
- **Two new device-allowed endpoints** (the committed list has 32 entries): `PUT /api/devices/self/push-token {token}` and `DELETE /api/devices/self/push-token`. Both act on the caller's own device only: the id is the token's device claim, there is no id in the route (a device
  cannot set another device's token). They need nothing else of the account: no role, no 2FA. The PUT answers `409 Push.Off` and stores nothing while push is off; the DELETE is always allowed. Both are rate limited per device (default 10 a minute).
- `GET /api/devices/self` answers one more field, `pushOn` (does this server use push now), so the app asks Firebase for a token only when the server would use it. Still the device's own row only.
- What the token lets the server do: send the device a content-free data message (kind and bell row id). It does not widen what the device may read or do.


## Addendum (UPLINK1, 3 Dec 2026): a third bearer kind, `ipu_`, and what it does not change for devices

- **The prefix picks the kind**, as for API tokens: `ipt_` an API token (ADR 0004), `ipu_` an upload link (ADR 0004 amendment UPLINK1), every other bearer value stays a device token. The cookie rule is unchanged: a request with the `__Host-iPath` cookie is a cookie request and no bearer value is looked at.
- **Devices are untouched.** No device endpoint is marked for links, no link endpoint is marked for devices: a device token sent to `GET /api/upload-link/self` or `GET /api/upload-limits` answers `403 Device.NotAllowed`, and the committed device list (`DeviceAllowedEndpoints.txt`) did not change (it still has 32 entries). A device cannot make or use an upload link: the case page's three link endpoints carry no device mark.
- **The recovery steps now also revoke the account's upload links** (the same three steps this ADR names: the reset by link, an admin setting the password, the break-glass reset), next to the devices and the API tokens.
