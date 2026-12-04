# 0004: API tokens with scopes, a third sign-in path, default deny per endpoint

- Status: accepted (TOKEN1, 28 Nov 2026)
- Deciders: The maintainer, the architect (design), the project lead (build decisions)
- The full design, with the reasons and the test plan: the API tokens design note (project archive). The wire contract: `docs/api-for-ui.md` section 7o.

## Context

Scripts (first the questionnaire upload) must call a few admin endpoints on several servers without a cookie session and without a full-admin password in a file. Later an MCP
server will need the same. The web UI signs in with a cookie and a CSRF rule built on `Origin`; the phone app has a device token (ADR 0002). A script is a third kind of client.

## Decision

1. **A third scheme, `Authorization: Bearer ipt_<43 base64url characters>`**, selected by the rule that already selects the device scheme: no `__Host-iPath` cookie and a bearer header. The prefix picks the kind
   (`BearerRequest.KindOf`); every other bearer value stays a device token, so the phone is untouched. A cookie request is never upgraded by a token header and a token never signs in.
2. **Scopes are strings from a catalog** (`<area>:<action>`, read or write, write does not imply read), and **each endpoint declares exactly one** (`AllowedForTokens`). An endpoint without a declaration is
   not reachable with a token (default deny, a committed list in the tests), whether the token is valid or not. A new scope is a constant, a catalog line, the marked endpoints, the test list and a UI text:
   no change to the storage, the guards or the UI code.
3. **The rights are an intersection**: the token must hold the endpoint's scope and the creator's own rights (the authorizer, read per request) must allow the call. A token adds nothing. In v1 only a
   system admin may hold a token (`ApiTokenPolicy.AccountMayUse`, one method to widen later); losing the Admin role revokes the creator's tokens, and so do the recovery steps. A disabled or locked
   account's tokens are paused, not revoked.
4. **Only the SHA-256 of the 256-bit token is stored**, shown once, with a display prefix, an optional expiry (default 90 days in the dialog), a revocation and a "last used" written at most every 5 minutes.
   No Origin exemption and no CORS entry for tokens; read-only mode blocks token writes; a per-address throttle protects the database from guessing.
5. **Every use is audited** with the token's name, the scope and the route pattern (one `Used` entry per request (TOKEN2: per token, route and status within five minutes), written through a scope of its own so a failed request is recorded too); a change made with a
   token carries the token in its own audit entry; creating a token mails the creator.

## Consequences

- A token is a system-admin-strength credential within its scopes; the mitigations are the scopes, the expiry, the audit and the revocation on demotion and recovery.
- The "Used" entry per request is fine for scripts; an MCP client with many reads would need a coarser rule (one per token, route and five minutes): a change in one place.
- The throttle is in memory, like the pairing codes (ADR 0001, one process).
- The token endpoints are for the web session only; a token cannot create, list or revoke tokens. (ACCT1, 4 Dec 2026: the **subject** of a token may now list and revoke their own tokens on the Security page, `GET`/`DELETE /api/account/api-tokens`, also for web sessions only, never creating; when the subject revokes a token an admin made for them, that admin is mailed.)

## Amendment (TOKEN2, 29 Nov 2026): a token may act as another account

The token has two accounts: the **subject** (`AccountId`, whose rights it uses) and the **creator** (`CreatedById`, a system admin who made it; old rows have both the same). The rights stay an intersection, now of the scopes and the
**subject's** current rights, so a token never adds a right. The subject must be able to act and may not be a system admin other than the creator (a small blast radius). Three scopes open the case workflow (`cases:read`, `cases:write`, `comments:write`);
each handler still asks its own authorizer as the subject, and a token never uses a moderator's power over somebody else's comment. A token ends (revoked in the same save) when its subject is locked, banned or made a system admin, and when its creator
loses the Admin role or is recovered. The tokens remain a way for a script to act as one account, not an account type: iPath is used by people.

## Amendment (UPLINK1, 3 Dec 2026): a fourth sign-in path, the case upload link (`ipu_`), default deny by an allowlist file

The slide converter must add slides to one case on behalf of a lab technician without an admin making a key (gap G1 of the slide converter plan (project archive)), and without the pairing-code idea (the maintainer, 3 Dec). A person who may add files to a case makes a **link** on the case page. Design: the UPLINK1 brief (project archive); the wire contract: `docs/api-for-ui.md` section 7w.

1. **A third bearer kind next to `ipt_` and the device tokens: `Authorization: Bearer ipu_<43 base64url characters>`** (256 random bits), selected by the same rule (`BearerRequest.KindOf`: no `__Host-iPath` cookie and a bearer header; the prefix picks the kind). A cookie request is never upgraded and a link never signs in (no `Set-Cookie`). An `ipu_` value is never a device token or an API token any more, and the scope of an `ipt_` token is not a link's.
2. **A link is not an API token and has no scope catalog.** It carries three things: the link id, **one case id** and the **creator's account id**. It has no rights of its own: every request acts as the creator, whose account (`User.ActRefusal`, the terms gate) and **right to add files to that case** (the check of the upload endpoint: the case is visible, the creator is an editor, the case takes files) are read from the database on every request; the per-user limits are the creator's.
   A creator who left the group, was locked, banned, disabled or recovered, a case that was withdrawn, removed, trashed or deleted, an expired or revoked link: all `401 UploadLink.Refused`, one answer, the audit says which.
3. **Default deny with an allowlist file, like the device list:** an endpoint is reachable with a link only if it is marked `AllowedForUploadLinks`; the marked set is the committed `test/iPath.Api.Tests/Conventions/UploadLinkAllowedEndpoints.txt` (three lines), a conventions test compares both ways, and a second sends a valid link to every unmarked endpoint expecting `403 UploadLink.NotAllowed` from the guard (before the ticket is looked at, so a wrong ticket gets the same answer).
   A second check after authentication (`UploadLinkGuardMiddleware`) works from the principal, so the rule holds whatever produced the principal. The three routes: `POST /api/cases/{id}/images` (only for the link's case: `403 UploadLink.WrongCase`, checked in the guard and again in the upload handler; **only slides**: a file that is not classified `Wsi` is `422 UploadLink.SlidesOnly` and removed again),
   `GET /api/upload-link/self` (case created on, the owner's display name, expiry, the case's short reference `caseRef`, and the case's title and its group's name: see the UPLOAD2 note below; never any other case text) and `GET /api/upload-limits` (G3; the one route an `ipt_` token with `cases:read` may call too, so `ApiTokenEndpoints.txt` has one new line). The `sha256` of the stored file is in the upload answer of every client (G4), so no file read is needed to verify.
4. **The ticket is stored as its SHA-256 only** (table `UploadLinks`, unique index on the hash, constant-time compare after the lookup), shown once in the answer of the create call (`no-store`) and in the link `https://<server>/upload#<ticket>`. The ticket is in the URL **fragment**: a browser sends none of it, so the static `/upload` page (it explains the link, loads nothing from outside) and every access log never see it.
   A wrong ticket is throttled per client address (the numbers of API tokens, a counter of its own); a ticket that exists but is dead is not counted. Lifetime `Uploads:LinkLifetimeHours` (24 by default, at most 168), at most 10 active links per case.
5. **No foreign keys** (the import owner's condition): the case and the creator are checked at use time, and the daily cleanup deletes the links of cases that do not exist, were removed or are trashed and of accounts that do not exist, so a missed delete can never leave a working link; a case's links are deleted with the case, and an account's links with the account. The recovery steps and a lock or ban revoke the creator's links.
5a. **Review fixes (UPLINK1):** a use-time refusal for a creator or case reason revokes the row (never paused), a case that leaves the live set deletes its links in the same save (`AppDbContext`), the check is repeated while an upload streams and before it is stored, a non-TIFF/zip is refused before storing, refused bytes go back to the daily quota, a terms-not-accepted creator answers `UploadLink.Refused`, and the link reads have their own rate-limit bucket.
6. **Audit:** `Created`, `Revoked` and `Refused` (reason) entries of ObjectType `UploadLink`; what a link adds is the creator's own entry with `"via": "upload link"` and `uploadLinkId` in the payload. Never the ticket or its hash. No `Used` entry per request.
7. **Not in a link's reach, by the guards and the committed list:** the case, its comments, groups, other cases, delete, admin, account, the case page's three link endpoints (a link cannot make links), `GET /api/files/{id}`. Read-only mode blocks a link's upload, also when the creator is a system admin. A browser origin is refused as for API tokens (no CORS entry, no exemption).

**Consequences.** A leaked link adds slides to one case until it expires (24 hours by default), is revoked, or the creator or the case stops qualifying; it reads nothing, and it cannot make or revoke links. Every link request costs the link row, the creator's account and roles, and the case-rights reads that an upload makes anyway.
The throttle is in memory, like the others (ADR 0001, one process). An import re-run never writes the table; a case that comes back after one has no link.

## Amendment (UPRES1, 3 Dec 2026): the resumable upload's routes for a link and a token

The resumable chunked upload (`docs/api-for-ui.md` section 7x) adds five routes, all with the **same rules as the normal upload**: `POST /api/cases/{id}/uploads` (case-bound for a link, like `POST .../images`), `GET /api/uploads/{uploadId}`, `PUT /api/uploads/{uploadId}/chunks/{index}`, `POST /api/uploads/{uploadId}/complete`, `DELETE /api/uploads/{uploadId}`. They are on `UploadLinkAllowedEndpoints.txt` (so the list has eight lines) and on `ApiTokenEndpoints.txt` with `cases:write` (reads included: the whole feature is a write); a device token never reaches them.

1. **An upload belongs to (creator, case), not to the credential.** The routes with an upload id have no case in the path, so the case is the upload's own, and the check is made in the handler: the caller must be the upload's creator, and a link must be for the upload's case, else `404 Upload.NotFound` (the answer for an unknown id). A new live link of the same creator for the same case, the creator's cookie session or an `ipt_` token may therefore continue an upload that another link started; a dead link never gets that far (its sign-in refuses first, as for every link request). The upload outlives the link that made it (48 h against 24 h).
2. **The right is asked again at every call**, not only at the start: `UploadLinkAccess` (the check the normal upload makes). A call that finds it gone answers like the normal upload and removes the upload's chunks; the hourly sweep removes what no call ever finds (case removed or trashed, owner gone or unable to act, right lost, expiry).
3. **The slide-only rule** is applied at the first chunk (a first chunk that is neither a TIFF nor a zip is refused, nothing kept) and at `complete` (the normal path's classification; a non-slide is refused and the upload removed), and a refused upload gives its bytes back to the day's quota.
4. **No new credential, no new table.** The upload id is a random GUID and not a secret that opens anything; the chunks and a manifest live in a folder named by the id (`Files:UploadSessionsFolder`).

## Amendment (WSI1, 4 Dec 2026): Slide Scan upload is a use-time switch

It is not a new death condition. Every route that stores a new slide (`POST .../images` for any credential and the e-mail import, a link, `complete` of the chunked upload) reads the effective setting (group value, else community value; default off) at the time of the call. The link's own rules do not change: a link is **not revoked** when the setting is off (it would not come back when the setting is switched on again); it is refused with `403 Slides.NotEnabled` before its body is read, and `GET /api/upload-link/self` carries `slideUploadEnabled`. A chunked session is kept, not dropped, on this refusal (`Slides.NotEnabled` is on the keep side of UPRES1's list). No link is made while the setting is off. See `docs/api-for-ui.md` section 7y.

## Amendment (UPLOAD2, 4 Dec 2026): the title and group name are visible to the link holder

- `GET /api/upload-link/self` returns `caseTitle` (the stored title cut at 200 characters, `null` while the case has none), `groupName` and `caseRef` (the last 8 hex characters of the case id), so the slide converter can show which case a link belongs to.
- **The title and group name are visible to the link holder, by the maintainer's decision of 4 Dec 2026**, reversing the UPLINK1/CONV1 rule that the answer never carries case text.
- **Accepted risk:** a case title can identify a patient in real use, and a link may be passed around. It is bounded: the link is short-lived (24 h by default), revocable, acts for one case only, and a dead link gets nothing (`401 UploadLink.Refused`). The case page's link dialog tells the creator plainly that whoever holds the link can see the title and group name and can add Slide Scans.
- The description and any other case text stay out of the answer. The title and group name are not written to logs or audit entries (the answer record prints no members).
