# Admin 2FA: authenticator-app codes for system admins (ADMIN2FA1)

Status: built (29 Nov 2026). API: `docs/api-for-ui.md` section 7p.

## The threat it answers, and what it does not

"Not for a system admin" in R32 (`PUT /api/admin/users/{id}/password`) only guards against slips: an admin can drop the role, set the password and take the role back.
The threat is a **stolen admin session** (a cookie copied from a browser, a hijacked tab): it must not be enough for the dangerous calls. So the calls that make
someone else's account usable, or widen who may do what, need a **verified session**: the admin has shown a code from an authenticator app in this session.

Not covered, on purpose, in this sprint: there is **no second step at sign-in** (password only, OIDC, Google, the mobile app and device tokens are unchanged), so a
stolen *password* still gives an unverified admin session, which can do everything that is not on the sensitive list. No WebAuthn, no SMS, no 2FA for ordinary users.
A thief who holds a session **after** the admin verified it (a copy of the cookie made later in the same session) shares the mark until the session ends (see "The mark").

## Decision: one code per session (the maintainer, 29 Nov)

Any authenticator app works (RFC 6238: HMAC-SHA1, 6 digits, 30 s steps, one step of tolerance either side). The admin enters a code once per session
(`POST /api/account/two-factor/verify`); the sensitive functions then work until the mark ends.

## Parts

| Part | Decision |
|---|---|
| Secret | 20 random bytes, Base32. Stored **protected with ASP.NET Core data protection** (purpose `iPath.TwoFactor.Secret`, the same key ring as the saved SMTP password), never as shown. The key ring lives in the same database (it is the app's existing arrangement, see the RUNBOOK on dumps), so the protection stops a partial leak of the table or a log, not a full copy of the database with its key ring. |
| Shown once | The set-up answer carries the secret and the `otpauth://` address (issuer `iPath (<environment name>)` when `App:EnvironmentName` is set, else `iPath`; the same text in the label and in the `issuer=` parameter; account = user name); the page draws the QR code in the browser (the existing `qrcode-generator`, MIT, already in `THIRD-PARTY-NOTICES.md`). Nothing reads the secret back. |
| Table | `UserTwoFactors`, one row per admin (the key is the account id): protected secret, a pending secret (set-up not yet confirmed, 15 minutes), `EnabledOn`, `EnrolmentId` (new at each set-up), `LastUsedStep`, recovery code hashes. |
| Single-use codes | A code is accepted for a step later than `LastUsedStep` only (RFC 6238 5.2): the same code, or an earlier one, is refused. The code that confirmed a set-up counts as used. |
| Recovery codes | Ten per set-up, 16 characters (80 random bits) in four groups, shown once, stored as SHA-256 hashes (80 bits make an unsalted hash safe), each usable once instead of a code (verify, switch off, new codes), consumed and audited without its value. |
| Re-authentication | Set up, set up again and switch off need the **current password** and, when 2FA is on, a **fresh code** (not the session mark). A wrong password counts toward Identity's lockout, as a password change does. An account **without a local password** (Google/OIDC only) re-authenticates through a **Google/OIDC sign-in of this cookie session within the last 10 minutes**: the sign-in time and provider are kept in the encrypted ticket, and an older session or a bearer request gets `409 Admin.TwoFactorRecentSignInRequired` (sign out and in again, then retry). |
| Throttle | The wrong-code count is `FailureThrottle` (the class behind `ApiTokenFailureThrottle`, one pattern): 5 wrong codes within 15 minutes for one account pause every code check of that account (`429 Admin.TwoFactorThrottled`) until the oldest of the five leaves the window, at most 15 minutes. Audited once (`TwoFactorBlocked`). In memory (one process, ADR 0001). |
| Mail | "Two-factor authentication was switched on / off for your account" to the account's address, no secret. Also when the CLI switches it off. |
| Audit | `TwoFactorEnabled` (`Replaced`), `TwoFactorDisabled` (with `Via` and `Operator` from the CLI), `RecoveryCodeUsed`, `RecoveryCodesRegenerated`, `TwoFactorBlocked`. No values. |

## The mark (the verified session)

* **Session id.** Every cookie sign-in gets a random id in the **properties of the encrypted cookie ticket** (`ipath.session`, set in the cookie's `OnSigningIn`, kept by every refresh). It is not a claim a client can send or choose. A cookie from before this sprint has none: the first verify call gives it one and re-issues the cookie.
* **Server side.** `ITwoFactorSessions` (in memory, one process): session id -> account, `EnrolmentId`, the account's **security stamp** at that moment, time. A restart of the app asks every admin for one more code (the safe direction).
* **It ends** with: sign-out (the logout endpoint removes the mark, so a copied cookie is no longer verified), session expiry (the cookie cannot be used), a password change or a ban or lock (the security stamp changes, the guard compares it with the database on every check; there is no "sign out everywhere" feature, any stamp change is it), switching 2FA off or setting it up again (`EnrolmentId`, and the account's marks are dropped), losing the Admin role (the marks are dropped at once), and the **absolute maximum age**: `Authentication:TwoFactorVerifiedMaxAge` (default 12 hours, 5 minutes to 7 days), however active the session is. A new sign-in starts unverified.
* **Device tokens and API tokens are never verified sessions.** They have no session id, and the sensitive routes carry no token scope (the endpoint table test keeps that).

## The guard

`IAdminStepUp.RequireAsync(actor)` is the one guard. Every sensitive handler calls it right after its authorizer and before it changes anything. Answers: `403 Admin.TwoFactorRequired`
(2FA not set up), `403 Admin.TwoFactorStepUpRequired` (set up, this session has no code). The routes carry the metadata `SensitiveAdminFunction`; the test
`SensitiveRoutes_AreTheCommittedList_HaveATestRow_AndNoTokenScope` lists them (`test/iPath.Api.Tests/Conventions/SensitiveAdminEndpoints.txt`) and needs a row in the theory
`SensitiveRoutes_NoTwoFactor_UnverifiedSession_VerifiedSession` for each, which fails for a route whose handler forgot the guard.

The guard is a singleton that reads in a scope of its own: Wolverine's generated handler code then takes it as a constructor service, and the test host can stand in a pass-through for the many
tests of the sensitive functions (`EnforceAdminTwoFactor`, off by default in the test host, on for the 2FA classes). There is no such switch in the product.

## Which functions are sensitive

| Function | Route | When |
|---|---|---|
| Set a user's password | `PUT /api/admin/users/{id}/password` | always |
| Grant the `Admin` role | `PUT /api/admin/users/{id}/roles/Admin` | always (the Developer role is free) |
| Revoke the `Admin` role | `DELETE /api/admin/users/{id}/roles/Admin` | always |
| Create an API token | `POST /api/admin/api-tokens` | always (revoking one stays free) |
| Outgoing mail settings (with the password and clear-password path) | `PUT /api/admin/mail/settings` | always (where mail goes decides who receives the reset links); reading stays free |
| System settings | `PUT /api/admin/settings` | only a change that weakens a guard: `adminSetsImportedPasswords` going from off to on (PWSET1), a shorter `eventLogRetentionDays` (the event log is the only trail of an admin's own changes), `allowExternalAi` going from off to on (AI1a: case text may then go to a provider outside the organisation), or `recordSignInAddress` going from off to on (SIGNIN1: the network address of every sign-in is then stored, personal data) |
| Every questionnaire call (QROLE1) | `/api/admin/questionnaires/...` | only for a questionnaire admin who is no system admin (the role needs 2FA, the maintainer, 18 Dec); a system admin is not asked |
| Switch off, set up again, new recovery codes | `/api/account/two-factor/...` | always a **fresh code** (and the password for the first two), not the session mark |

The break-glass CLI (`admin reset-password`, `grant-role`, `create-admin`) is unchanged. `admin reset-2fa <user>` clears the authenticator app and the recovery codes (audited with the operator, the owner is mailed).
