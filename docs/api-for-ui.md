# The iPath API as the UI sees it

This document is for UI and app developers. It describes **what the backend offers and what is decided for later**.
The source of truth for request and response shapes is the running API's OpenAPI document (`/openapi/v1.json`, Development only).
Error codes are listed with each flow.

Status: slice A is complete (sprints A1–A6: identity, Google, legacy takeover, mail, communities, admin API, community registration,
applications, approval, terms). P1a adds groups, the case read side, comments and images (§7). Decisions that are still open are marked *(to confirm)*.

## 1. Basics

- **Same site.** The UI is served from the same origin as the API, which lives under **`/api`**. The public address is configured in
  `App:PublicBaseUrl`, e.g. `https://ipath.example.org/`.
- **Cookie authentication.** After login the browser holds an HttpOnly `__Host-` cookie (Secure, SameSite=Lax). The UI never sees a
  token; calls are plain same-origin `fetch`.
- **Requests that change data** (POST/PUT/DELETE) must come from the public origin: the `Origin` header is checked, and a same-origin
  `fetch` sends it automatically.
- **Not signed in → `401`**, never a redirect. The plain 401 is ProblemDetails without a `code`; only a vanished account gives
  `Account.NotSignedIn`.
- **Errors** are RFC 9457 ProblemDetails (`application/problem+json`) with a stable **`code`** extension. Switch on `code`, never on the
  text. A 400 lists the invalid fields.
- **Not allowed → `403 Authorization.Forbidden`.** The caller's own account being blocked answers `403` with `Account.Banned`,
  `Account.Disabled`, `Account.EmailNotConfirmed` or `Account.LockedByAdmin`. An account that must still accept the general terms
  (imported, or created through Google) gets **`403 Account.TermsRequired`** on every signed-in call except the four in §6.4.
- **How roles are checked:** endpoints only require login; each handler decides from the database. The UI may hide screens using `/me`:
  - `account.roles` contains `Admin`, `Developer` or `QuestionnaireAdmin` (QROLE1) for those global roles;
  - `memberships[].role == "Admin"` for a community admin.

  The UI must still handle a 403 everywhere.
- **Anonymous endpoints** (everything else needs login):
  - account: register, confirm-email, confirm-email/resend, `email/confirm`, login, logout, password/forgot, password/reset, password/legacy,
    `GET /api/account/password-rules` (A7);
  - external sign-in, per provider (§3): `/api/account/{google|oidc}/`, `/api/account/{google|oidc}/callback`,
    `/api/account/{google|oidc}/pending`, `/api/account/{google|oidc}/complete`, and `GET /api/account/external-providers` (the providers the sign-in page offers);
  - `GET /api/c/{slug}` (community entry page), `GET /api/registration` (front-page registration), `GET /api/terms/current`;
  - outside `/api`: `/health` (anonymous; `{"status":"Healthy","version":"X.Y.Z"}` and nothing else: no check names, durations or error text; `status` is `Healthy`, `Degraded` or `Unhealthy`, with HTTP 200, 200 and 503 respectively; `version` is the same as `apiVersion` of `GET /api/version`), and `/openapi/v1.json` in Development only.

  The terms gate never applies to these, so a browser holding a gated session can still log in as someone else or use a reset link.
- **Rate limits:** 10 requests per minute per client address and route, by default. A 429 is ProblemDetails without a `code`; show
  "too many attempts, wait a minute". Limited are:
  - register, confirm-email, confirm-email/resend, email/confirm (per route), email/change (own budget: `RateLimiting:OwnEmail`, 5 per hour per signed-in account);
  - login, password/legacy, password/forgot, password/reset, password/change;
  - `{google|oidc}/complete`, `{google|oidc}/pending`;
  - apply to join (`POST /api/communities/{id}/applications`).

  Also limited: add-member by email (per actor), and with a generous anonymous limit (120 per minute per client) the entry page,
  `GET /api/registration`, `GET /api/terms/current` and `GET /api/account/password-rules`.
- **Sessions and changes:**
  - **Lifetime:** 14 days sliding with "remember me", otherwise a browser-session cookie.
  - **Role grant or revoke** takes effect on the **next call**; sessions continue. Refetch `/me` after admin actions on yourself.
  - **Ban or admin lock:** `403` at once on every endpoint, including `/me`, profile and password change. The session
    ends (401) at the next revalidation, after about 2 minutes.
  - **Admin email change (of another person):** sessions end at revalidation. Login answers `403 Account.EmailNotConfirmed` until the link sent to the new
    address is used. An admin's **own** address does not change this way (`409 Account.OwnEmailViaProfile`); see "Change email (signed in)" in §2.
  - **Own email change (EMAIL3):** asking for it ends the other sessions at revalidation (new security stamp) and replaces any earlier link; this browser stays signed in. The address changes only when the link is used; then the sessions end again.
  - **Username change:** sessions continue.
  - **Own password change:** the current session stays; other sessions end.

## 2. Account flows (built: A3, A4, A7)

All paths are relative to `/api/account`.

| Flow | Call | Answer and UI behaviour |
|---|---|---|
| Register | `POST /register` `{email, password, userName, firstName, familyName, community?, message?, generalTermsVersion?, communityTermsVersion?}` | **Always `202`**, also for an address that already has an account (that owner gets a mail instead). Show "check your mail". The form **cannot** say "email already taken". `409 Account.UserNameTaken` *can* happen, because usernames are public. A user name with "@" gives `400 Account.UserNameContainsAt` (A7; also Google sign-up and the admin rename). An email equal to an existing user name gives `409 Account.EmailIsUserName` (A7; also Google sign-up, the admin email change and reactivation; user names are public, so this reveals nothing). A weak password gives `400 Account.WeakPassword` with the rules. The community, terms and message fields are explained in §6.1. |
| Confirm email | the mail links to the UI page `account/confirm-email#userId=…&token=…`, which calls `POST /confirm-email` `{userId, token}` | `204` → "confirmed, please log in". The first confirmation also sends the "application received" mail and alerts the community's admins (§6.5). The token is in the URL **fragment**, so it never reaches server logs; read it in the browser. The same page handles the link sent after an **admin email change**. |
| Resend confirmation | `POST /confirm-email/resend` `{email}` | always `202` |
| Log in | `POST /login` `{identifier, password, rememberMe}`; `identifier` is the **email or the user name** (A7; the field was `email` before A7, no alias) | `204` = signed in. A wrong identifier or password, or a locked account, gives `401 Account.InvalidCredentials`, always the same. After a **correct** password: `403` with `Account.EmailNotConfirmed`, `Account.Disabled`, `Account.Banned`, or **`Account.PasswordChangeRequired`** (next row). D1: **`429 SignIn.AddressBlocked`** when too many sign-ins failed from the caller's network address (below); the same answer whatever the request names. |
| Weak legacy password (A4), or a password an administrator set (D1) | the 403 `Account.PasswordChangeRequired` answer contains `userId`, `proof`, `passwordRules` (the rules the new password must meet: the same list as `GET /password-rules`, A7) and `reason` (D1: `LegacyPassword` or `PasswordReset`, for the wording) → show "please choose a new password" → `POST /password/legacy` `{userId, proof, newPassword, rememberMe}` | `204` = signed in. The proof is short-lived and single-use: an expired or used one gives `400 Account.InvalidToken`; start again from login. A weak new password gives `400 Account.WeakPassword` and the proof stays valid. After a reset by an administrator the same password again gives `400 Account.PasswordUnchanged`. UI (A7): page `/account/new-password`, the proof in memory only. |
| Password rules (A7) | `GET /password-rules` (anonymous) | `200 [ {rule, min} ]`, e.g. `[{"rule":"length","min":10},{"rule":"upper","min":null},{"rule":"lower","min":null},{"rule":"digit","min":null},{"rule":"symbol","min":null}]`. `length`: at least `min` characters; `upper` / `lower` / `digit`: one ASCII character of that kind; `symbol`: one character that is none of these; `uniqueChars`: at least `min` different characters (listed only above 1). Show an unknown rule without checking it. The server stays the judge. |
| Log out | `POST /logout` | `204` |
| Accept the general terms | `POST /terms` `{version}` (the `generalTerms.version` from `GET /api/terms/current`) | `204`; the terms gate lifts at once (refetch `/me`). `409 Terms.Outdated`: not the current version (or no terms published); reload and show again. |
| Forgot password | `POST /password/forgot` `{email}` | `202` with an empty body for every well-formed address, whether or not a mail went out (R31: no account enumeration; a malformed address is `400 Account.InvalidEmail`); every answer takes at least `Account:ForgotPasswordMinimumResponse` (400 ms). A mail is queued for an account with a local password, for an imported account without one (sets a password) and for a disabled account (**reactivates** it); not for an unknown, banned, admin-locked or Google-only address, within 5 minutes of the last reset mail to the address, or past three reset mails an hour. A duplicate request for the same address waits behind the first for at most the floor, then answers 202. Own rate limit `RateLimiting:PasswordForgot` (5 per 10 minutes per client address): `429`. Read-only mode: `503 System.ReadOnly`. UI: the link "Forgot password?" under the password field of the sign-in form, page `/account/forgot-password`. |
| Reset password | the mail links to the UI page `account/reset-password#userId=…&token=…`, which calls `POST /password/reset` `{userId, token, newPassword}` (page `/account/reset-password`, R31; the link is read once from the fragment and kept in memory) | `204`. An expired or used link gives `400 Account.InvalidToken`. The admin's "reactivate with new email" mail also uses this page. |
| Change password (signed in) | `POST /password/change` `{currentPassword, newPassword}` | `204`. A wrong current password counts towards the lockout (`400 Account.PasswordMismatch`, `403 Account.LockedOut` once locked). An account **without a stored password** (it signs in with Google) gets `409 Account.NoPassword` and **no failed attempt is counted**; the UI shows a sentence about "forgot password" instead of the form (`me.account.hasPassword`). The account's security stamp changes: this browser gets a fresh cookie and stays signed in, the other cookie sessions end within about two minutes; paired devices and API tokens are not touched. A "password changed" mail goes out. The UI page is `/account/security` (ACCT1). |
| Who am I | `GET /me` | see below |
| Change email (signed in) | `POST /email/change` `{newEmail, currentPassword}` (EMAIL3). The UI form is on `/account/security` | `202` with an empty body **whether or not the address can be used**. The **old** address always gets a notice "someone asked to change the address of your account; nothing has changed yet" (no new address, no link), taken or free, so it tells nothing; it is not under the per-address cap. A link goes to the new address: a link goes to the new address only when it is free (and under the per-address mail cap of three an hour, spellings of one address counted together); for an address another account uses nothing is sent and nothing says so, so the form shows "if the address can be used, a link is on its way". **Nothing changes yet**: the account keeps its old address (sign-in and mail) until the link is used. The call needs the current password (`400 Account.PasswordMismatch` counts towards the lockout like a wrong sign-in, `403 Account.LockedOut` once locked; an account **without a stored password** gets `409 Account.NoPassword` and no failure is counted: "set a password first"). A **system admin** also needs a verified session: `403 Admin.TwoFactorRequired` / `Admin.TwoFactorStepUpRequired`, the same gate as the sensitive admin functions (the UI opens the code dialog and repeats the call once). Other refusals: `400 Account.InvalidEmail`, `400 Account.EmailUnchanged` (the account's own address, in any spelling), `409 Account.EmailIsUserName` (user names are public). The account's security stamp changes: every earlier change link (and password link) dies, the other cookie sessions end within about two minutes, this browser gets a fresh cookie and stays signed in (a system admin's verified-code mark ends with the stamp: the next sensitive call asks for a code again). Not for a device or API token. Audit `EmailChangeRequested` (no address). |
| Confirm the new email | the mail links to the UI page `account/confirm-email#userId=…&email=…&token=…` (the same page as the first confirmation; the extra `email` tells it to call the other route), which calls `POST /email/confirm` `{userId, email, token}` (anonymous) | `204` → "your new address is confirmed, sign in with it". Works signed in or signed out, **never signs anyone in**. The token is an ASP.NET Identity change-email token bound to the new address and the account's security stamp; nothing is stored as pending. It has the lifetime of the other account links (Identity's default, one day). **One answer for every failure**: `400 Account.InvalidToken` (expired, used, replaced by a newer request, from before a password change or a sign-out, another address or account, an address taken meanwhile, unknown or banned account). On success the address is set and confirmed, the security stamp changes (**all** sessions of the account end within about two minutes, the browser that opened the link included), the old address gets the "your address was changed" notice (it does not name the new address), audit `EmailChanged` `{Old, New}`. |
| Profile | `GET /profile`, `PUT /profile` | fields as in `/me.profile` (UI P3: `title`, a short free text such as "Resident", max 100 characters, shown on the person card; `PUT` replaces every field, an omitted one is cleared). **The profile does not carry username or email**: the user name is changed by an admin only; the person changes their own email with the two calls above (Security page), an admin changes another person's (§5). `completeness` lists the missing required fields → show a "please complete your profile" hint; it never blocks. **UIMOB2: `language`** (`en`, `de`, `fr` or `null`) is the **account language**, one setting for the UI and for the mails that exist in more than English (the new-case mail; every other mail is English). It is stored as the profile's `mailLanguage` property (no new field, existing rows keep working), so `GET/PUT /api/users/me/notification-settings` `mailLanguage` reads and writes the same value. `PUT`: **`language` left out keeps it**, `""` clears it (no language: the UI uses the browser's choice, mails are English), a code is trimmed and lower-cased, an unsupported one is 400 `Profile.LanguageInvalid` (field `language`) and nothing is saved. The UI follows it when signed in (after sign-in and at app start, if the language is still offered by `activeLanguages`; a stored language that is no longer offered is not applied and not overwritten); the avatar menu's language choice saves it with a small `PUT` (the other fields as loaded). **Only the owner sets it:** `PUT /api/users/{id}/profile` by a system admin for another person leaves the stored language as it is (whatever `language` carries, no error); the other fields save as before. |

`GET /api/account/me` (enums are strings, `roles` always includes `User`):

```
{ account:  { id, userName, email, roles, hasPassword, externalLogins, termsRequired },
  profile:  { firstName, familyName, initials, specialisation, organisation,
              phone, street, postalCode, city, country, title,
              completeness: { complete, missing } },
  memberships: [ { communityId, name, slug, role: "Member" | "Admin" } ],
  pendingApplications: [ { communityId, name, slug, appliedOn } ]   // sorted by slug
}
```

**Sign in with email or user name (A7).** The identifier is trimmed and matched case-insensitively (as Identity normalises it)
against the email first, then the user name. **The collision rule: an email match always wins.** An account whose user name equals
another account's email cannot sign in with that user name (the attempt counts as a wrong password for the email's account); it
signs in with its own email. Such a pair can only come from the legacy import, which reports it (117 legacy names contain "@"; none
equals another user's email in the trial data): new user names may not contain "@", and no new or changed email may equal an existing
user name (`409 Account.EmailIsUserName`, on registration, Google sign-up, the admin email change and reactivation).

A failure stays the uniform `401 Account.InvalidCredentials`, whichever way matched or none. Every path runs the same two lookups and
exactly one password-hash check, and that work happens **outside** any per-account turn. Only a known account then takes its turn,
briefly, to decide and update the failed-attempt count; an unknown identifier ends without it. What remains different is that short
database step (a read and, after a wrong password, a write), the same difference as before A7 between a known and an unknown
address; it is not measured.

**Lockout (accepted for now, to confirm):** five wrong passwords lock an account for 15 minutes, counted per account for both
ways in. Since user names are public, anyone who knows a user name can lock that account for 15 minutes, as anyone could with a known
email before. A locked attempt still pays its hash outside the turn, so it does not hold up the owner's sign-in. The login rate limit
is per client and endpoint, never per identifier.

**Per-address limit (D1).** Failed sign-ins (wrong password, unknown identifier, locked account; never the right password) are
counted per network address in a window: from `SignIn:AddressLimit:SlowAfter` failures (default 10 in 15 minutes) every sign-in from
that address waits 1 s per failure over the limit (at most 5 s), and the failure that reaches `BlockAfter` (default 50) blocks the
address for `BlockDuration` (15 minutes): every sign-in from it then gets `429 SignIn.AddressBlocked` before any account is looked up.
An IPv4-mapped IPv6 address counts as its IPv4 address, any other IPv6 address under its /64 prefix (fix round); a request without
a remote address is not counted at all. The account lockout stays as second line; a **password reset by mail lifts it** (and resets the count). The address is the remote end
as ASP.NET sees it; behind nginx set `Hosting:TrustedProxies` (§9), otherwise every user shares nginx's address (in Production the
host logs a warning at startup when no trusted proxy is configured). UI: "Too many failed
sign-ins from your network. Please wait a few minutes." The failure rows are kept in the database (the break-glass CLI clears them)
and swept daily.

**Ban (D1).** A banned account gets `403 Account.Banned` after the **right** password (a wrong one stays the uniform 401), on every
sign-in path (password, Google). A ban renews the security stamp, so running sessions end at the next cookie check (at most
`Authentication:SecurityStampValidationInterval`, 2 minutes), and the authorizer refuses every request of a banned account at once
(also `403 Account.Banned`).

**Password rules (A7)** come from the server's configuration (`Identity:Password`; defaults: 10 characters, upper and lower case, a
digit, a symbol). Every rule is configurable in any environment (length 8 or more, each character type on or off, unique-character
count); only a length below 8 is refused at startup, except in Development with a loopback `App:PublicBaseUrl`. A rule weaker than the
default makes the host log one warning at start. The UI reads the effective rules from `GET /password-rules` (anonymous; rule names and
numbers only; also in the PasswordChangeRequired answer), lists them in its own three locales and keeps no copy of the defaults.

`account.termsRequired: true` → show the general terms before anything else (§6.4). "Waiting for approval" is an entry in
`pendingApplications` and no membership of that community; it is no account state, and the account works normally.

**Mail links** point to UI pages the UI must provide: `{PublicBaseUrl}account/confirm-email` and
`{PublicBaseUrl}account/reset-password` (both with `#userId=…&token=…`; the confirm link of an own email change also carries `&email=…`), `{PublicBaseUrl}c/{slug}` (the "approved" mail) and
`{PublicBaseUrl}c/{slug}/applications` (the admins' queue, from the admin alert).

## 3. External sign-in (built: A3; generic OpenID Connect: OIDC1)

One flow per provider: **Google** and the **generic OpenID Connect** provider, each under `/api/account/{google|oidc}/`. The sign-in
page lists the providers the server offers: `GET /api/account/external-providers` (anonymous) answers
`[{ id: "google" | "oidc", displayName }]` — Google is "Google", the OpenID Connect one the name saved in the admin area (section 7q) or
`Authentication:Oidc:DisplayName` (default "SSO") — one "continue with {displayName}" button per entry; an empty list offers no buttons. The list
follows the settings at once (no restart): a provider that is switched off or not set up is not in it and its start answers 404.

1. **Start:** a full-page navigation (not `fetch`) to `/api/account/{provider}/?returnUrl=/somewhere&rememberMe=true`. If the
   provider isn't configured on the server: `404 Account.ExternalProviderUnavailable` (the providers list never offers it).
2. The provider returns to the API's callback (`/api/account/google/signin` for Google, `/api/account/oidc/signin` for the OpenID
   Connect one). The API continues to `/api/account/{provider}/callback`, signs in, and redirects to `returnUrl`. Only local paths
   are allowed; anything else becomes `/`.
3. **Existing account** (verified email matches): linked automatically, and a "new login linked" mail is sent (it names the provider,
   the OpenID Connect one by its `DisplayName`). See "Account linking by verified email" below.
4. **New user:** the API redirects to the UI page **`/account/register/{provider}?returnUrl=…`**, **but only when a normal registration
   would be open** (the same rule: the system switch "Open sign-up", or a default community that accepts registrations). Otherwise the
   callback creates no pending sign-in and redirects to `/login?error=Community.RegistrationClosed`. Known accounts (linked, or found by
   the verified address) are not asked and sign in as before.
   - `GET /api/account/{provider}/pending` (GOOG2) answers, for the browser that holds the pending external sign-in only,
     `{email, givenName, familyName, providerDisplayName}` (`Cache-Control: no-store`; rate limited) and nothing else (never the
     provider's subject id or tokens); `401 Account.ExternalLoginMissing` for anyone else. The page shows `email` read-only ("Verified by
     {providerDisplayName}") and prefills the names; the e-mail is for display only.
   The UI posts `POST /api/account/{provider}/complete` with `{userName, firstName, familyName}` (the registered address is
   always the provider's verified one) and, **when a default community that accepts registrations applies** (GOOG3: the same resolution as the
   front-page registration; `GET /api/registration` answers its name and terms, which the page shows with the acceptance box),
   `generalTermsVersion` and `communityTermsVersion` (the versions shown, `null` where there are none). Such a person **files the application
   to that community exactly as the normal registration does**: the terms accepted are recorded, the application is pending (no membership),
   the "application received" mail goes at once (the provider has proven the address) and the community's admins (or its contact address)
   get the new-application alert (same hourly cap); the system admins get no "pending registration" alert for this person. Stale or missing
   versions are `409 Terms.Outdated` and nothing is created. With no usable default community (the switch "Open sign-up" is on) the account is made
   without an application, no terms are asked and the versions are ignored. A community link does not exist on this path: only the default community counts. Answers:
   - `204`: signed in; the UI navigates to `returnUrl` itself.
   - `400`: validation errors.
   - `409 Account.UserNameTaken`.
   - `409 Terms.Outdated`: the terms versions are missing or are no longer the current ones (a default community applies).
   - `409 Community.RegistrationClosed`: sign-up was closed in the meantime (same code and text as the normal registration).
   - `401 Account.ExternalLoginMissing`: the temporary external cookie expired, or it belongs to another provider than the route (a
     Google identity at `/api/account/oidc/complete`); start again.
5. **Refusals** redirect to **`/login?error=<code>`** with `Account.Banned`, `Account.Disabled`, `Account.EmailNotConfirmed`,
   `Account.EmailNotVerified`, `Account.LockedByAdmin` or `Account.ExternalLoginMissing`; the sign-in page shows the message for the
   code it finds in the address. A person who cancels at the provider (`error=access_denied`), and a broken round trip (a tampered
   state, a missing correlation cookie), also land on `/login?error=Account.ExternalLoginMissing`, for both providers.
6. An account **created** through an external sign-in has not accepted the general terms: after `complete` (and on later sign-ins until
   accepted) `/me.account.termsRequired` is `true` and signed-in calls answer `403 Account.TermsRequired` (§6.4). Linking an external
   sign-in to an existing password account does not do this.

The OpenID Connect provider is configured with `Authentication:Oidc:Authority`, `ClientId` and `ClientSecret` (the scheme exists when
all three are set) plus the optional `RequireHttpsMetadata` (default true) and `DisplayName` (default "SSO"). It signs in with the
authorization-code flow and PKCE, the scopes `openid`, `profile` and `email`, and trusts the email address only when the provider
says it is verified (`email_verified`).

**Account linking by verified email.** When no login of the provider is known yet, the sign-in links the provider's identity to the
existing account that has the same address, as soon as the provider's `email_verified` is true: the provider's word is trusted, for
**every** account with that address, including admins and legacy accounts still waiting for their takeover (the provider's login
then takes the account over). Use the generic provider only with an identity provider whose administrators control `email_verified`:
no self-service change of the email address without a verification, and no user federation or brokered identity providers set to
"trust email". `email_verified` must be in the **id_token**: a claim that only the userinfo endpoint carries is not mapped, and the
sign-in is then refused with `Account.EmailNotVerified`.

## 4. Legacy users (built: A4)

- Imported users log in with **email or their old user name, and their old password**, once (user name: A7). A strong one becomes the new password; a weak one triggers the
  `PasswordChangeRequired` step.
- **Username = the old username**, shown as author; it may contain "@" (new names may not). **Google first** also works.
- **6 months after go-live**, unused legacy accounts are **disabled** (`403 Account.Disabled`). The UI then offers "reactivate via
  email", which is the forgot-password flow.
- Imported accounts accept the general terms once, after their first sign-in (§6.4). They are not asked for community terms
  *(to confirm)*.

## 5. Communities and admin (built: A5)

**Entry page** (anonymous): `GET /api/c/{slug}` (the slug is case-insensitive; unknown → `404 Community.NotFound`):

```
{ id, name, description, portalText, acceptsRegistrations,
  generalTerms:   { version, text } | null,
  communityTerms: { version, text } | null }
```

A community's admins also set which questionnaires it and its groups offer: `GET|PUT /api/communities/{id}/questionnaire-links` (QL1, §7l); a community with no links offers no forms.

`portalText` is Markdown, rendered by the UI. The UI route is `/c/{slug}`. `acceptsRegistrations` decides whether "register" /
"apply to join" is offered; `id` is what apply to join (§6.2) needs.

REG1: the community the admins read (`GET /api/communities/{id}`, only for those who may edit it) also holds `applicationAlertAddress` (one optional address, in the
community's settings json). With it set, the "new application" notice (a link to the Applications tab, no name, no message) goes to that address instead of
the community's admins; empty: the admins as before. The PUT leaves it untouched when the field is left out; `""` clears it. Error `400 Community.ApplicationAlertAddress`.
The audit trail says that it changed, never the address.

NOTIF2: the same read also holds `caseDetailsInMailSubject` (true or false; **on** when the setting was never stored). It decides whether the mail about a new case names the case's body
site and case type in its subject ("New case: Lung · Biopsy"); off, the subject is "New case in <group>". The PUT leaves it untouched when the field is left out. The audit trail says
that it changed. `null` for those who may not edit the community.

NOTIF4: the same read and the `PUT` also hold two more community switches, both `true` or `false`, **on** when never stored (the defaults live in one place, `MailContentDefaults` in the domain), `null` for those who may not
edit the community, left untouched by a `PUT` that leaves them out, audited like the first: **`caseTitleInMailSubject`** ("Case title in the subject": the subject of the new-case mail starts with the case title) and
**`caseContentInMails`** ("Case content in mails": the mail may carry the case description, see the NOTIF4 paragraph in §7e). `caseDetailsInMailSubject` stays the master for everything in the subject: off, the subject is only "New case in <group>".

New-case mails now include the case description and the title by default; switch it off per community (description also per user in the notification settings).

**NOTIF5: e-mail for new comments.** The two comment events ("a new comment on any case of this group", "a new comment on my case") have an e-mail switch per group, beside the bell, like "a new case": `sources.commentOnAnyCaseMail` and `sources.commentOnMyCaseMail`. Opt-in, **no profile default** (`false` means off; `mailUsesProfile` concerns new cases only); stored as two more bit pairs of the existing `Sources` integer (no migration), so a row written before NOTIF5 reads as off. **The omitted-field rule applies to each of the two on its own:** a `PUT` whose `sources` leaves a field out (or sends `null`) keeps the stored choice; a body without `sources`, the reset, and `DELETE` clear them. An answer always carries both as `true`/`false`.
**Recipients:** exactly the rules of the bell row for that comment, with the e-mail switch in place of the bell switch: the case's owner ("my case", not filtered) when the owner may be told (can act, not banned, sees the case); for "any case" the group's effective members who can act, only for a published case, through the body-site filter (no case-type filter, as for the bell); never the comment's author; nobody for a blind case; nothing while the comment is a draft in its grace time (the mail is queued when the comment is published, in the same save as the bell rows; a rolled-back publication sends nothing). A person who is both the owner and an "any case" person gets **one** mail. On top: not a person whose daily summary for the group is on and who got the bell row; alerts not suspended; an address; no mail row while sending is paused or no sender is set up; at most 30 comment mails per person and hour (own count, template `NewComment`). The system switch "Mail per new case" does **not** cover comment mails. The mail is in the person's mail (account) language.
**Content:** the subject "New comment: <title> · <body region name> (<ICD-O code>) · <material>" under the same community switches as the new-case subject (`caseDetailsInMailSubject` master, title only with `caseTitleInMailSubject`; nothing left: "New comment in <group>"). The body says who commented (the shown name, as the bell row shows it to a reader who sees the case; else "A colleague"), the group and community, the one "Open the case" link and the settings link. The **comment's text** only when the community's `caseContentInMails` is on, the person's "Include the case description and the comment text in the mail" is on (`sources.newCaseContent`: the group's choice, else the profile's `emailIncludesCaseContent`), and the person is right now an effective member of the group and the case is published. Plain text, line breaks kept, control and invisible characters removed, at most 1,500 characters (cut with "…"), escaped in the HTML part, never in the subject. Never the case description, the comment's form answers, other comments, images or files.

**Admin API.** System admin unless noted. Commands answer `204` unless noted.

- **User search:** `POST /api/admin/users/search` `{text?, communityId?, page=1, pageSize=50 (≤200)}`, answering
  `{items, page, pageSize, totalCount}`. Each item:
  `{id, userName, email, firstName, familyName, status, emailConfirmed, lockedByAdmin, imported, roles, organisation, groups, pendingRegistration, createdOn}`.
  REG1: `filter: "pending"` lists the pending registrations: an active account with a confirmed address that was made by sign-up (not imported) and belongs to no community
  (any role, a ban counts), no group, and has no pending application. It is derived, not stored; `pendingRegistration` is the same test for one row. `sort: "created"` orders by the day the
  account was made.
- **User chip counts:** `POST /api/admin/users/counts` `{text?, communityId?}`, answering `{all, active, locked, banned, notConfirmed, imported, admin, pending}`: the hits of each chip for the same search text and community as the list (so a count equals the list's `totalCount` with that `filter`). The search text is cut to 100 characters in the list and the counts alike.
- **User details:** `GET /api/admin/users/{id}`, answering
  `{user, banReason, lockoutEnd, accessFailedCount, importedOn, takenOverOn, keepOnReimport, memberships}`.
- **User commands** under `/api/admin/users/{id}`:

  | Command | Call |
  |---|---|
  | lock / unlock | `POST /lock`, `POST /unlock` |
  | grant / revoke a role | `PUT` / `DELETE /roles/{Admin\|Developer\|QuestionnaireAdmin}` |
  | change username | `PUT /username {userName}` |
  | change email | `PUT /email {email}` (another person's; a sensitive function like set-password: `403 Admin.TwoFactorRequired` / `Admin.TwoFactorStepUpRequired` for every target; for the admin's own account `409 Account.OwnEmailViaProfile`: use the Security page) |
  | reactivate with a new email | `POST /reactivate {email}` |
  | ban / unban | `POST /ban {reason?}`, `POST /unban {reason?}` (D1: reason optional, at most 500 characters; audited) |
  | set a password (R32) | `PUT /password {password}` → `204`. Not for a system admin (also not oneself: `403 Account.AdminPasswordNotHere`), a banned account (`409 Account.PasswordSetBanned`) or, while the system setting `adminSetsImportedPasswords` is off (the default), an imported account not yet taken over (`409 Account.PasswordSetAwaitsTakeover`). With the setting on, the set takes such an account over (`TakenOverOn` set, the legacy password dropped, audited `TakenOver` method `AdminSet`); an account the takeover window disabled stays disabled (only the reset link or an admin reactivates it). "Not for a system admin" is a guard against slips, not a security boundary: an admin can drop the role, set the password and take the role back (the protection is ADMIN2FA1: setting a password needs a session that has shown an authenticator code, section 7p); the rules are the registration's (`400 Account.WeakPassword` lists the rules, never the value; `400 Account.PasswordRequired`). The owner is not asked to change it; their other sessions end; a Google-only account gets a local password; audited as `PasswordChanged` kind `AdminSet` (no value); the owner gets the neutral "password was changed" mail. The password is in the body only. |

  Errors: `400 Account.InvalidUserName | Account.ReasonTooLong | Account.UnknownRole`, `404 Account.NotFound`,
  `409 Account.LastAdmin | Account.UserNameTaken | Account.EmailTaken | Account.NotDisabled`.
- **Settings:** `GET` / `PUT /api/admin/settings` (the whole settings object with its version, section 7i).
- **Comment grace time per community (D1):** `PUT /api/admin/settings/communities/{id}/comment-grace-time {minutes}` (0 to 10,080;
  `null` = the system default `Comments:GraceTime`, 15 minutes) → `200 {communityId, minutes}`; `400 Community.InvalidCommentGrace`.
  New comments take it; posted ones keep the end they got.
- **Draft trash (D1, API only):** `GET /api/admin/trash` → `[{caseId, groupId, ownerId, enteredOn, trashedOn, imageCount}]` (no titles
  or texts); `DELETE /api/admin/trash/{caseId}` → `204`, deletes the draft with its documents and files (audited `Purged`); anything
  not in the trash `404 Case.NotTrashed`. The daily sweep moves a draft untouched for `Drafts:TrashAfter` (30 days) to the trash
  (audited `MovedToTrash`); its sender no longer sees it.
- **Communities:**
  - `POST /api/communities {name, description, slug, portalText, acceptsRegistrations}` → `201` with the community.
  - `GET /api/communities/{id}` for any signed-in user.
  - `PUT /api/communities/{id}` with **all** fields (a missing field is a 400) and the `version` of the read (section 7i). A community admin may not change the slug.
  - Errors: `409 Community.NameTaken | Community.SlugTaken`, `400 Community.InvalidSlug`, …
- **Members:**
  - `GET /api/communities/{id}/members` → `[{userId, userName, firstName, familyName, role}]`. No emails; not paged.
  - `POST …/members` with exactly one of `{userId}` or `{email}` → `201`.
    - Errors: `400 Community.MemberRequired`, `404 Account.NotFound`, `409 Community.AlreadyMember`.
    - Adding by email reveals whether an account exists. It is rate-limited and audited *(decision to confirm)*.
  - Adding a user (or appointing a non-member) who has a pending application closes that application; no "approved" mail.
  - `DELETE …/members/{userId}`; `PUT …/members/{userId}/role {role}` (system admin only).
- **Terms:**
  - `GET` / `PUT /api/terms` (general, system admin);
  - `GET` / `PUT /api/communities/{id}/terms` (community admin or system admin);
  - `PUT {text}` → `201 {version, text, publishedOn, publishedBy}`; `GET` lists versions, newest first. No withdrawal; publish a new version.
- **Developer:** `GET /api/mail/queue?page&pageSize&status`; the error log (section 7z).

**What a community admin may do:** edit name, description, portal text and "accepts registrations"; list members; add and remove plain
members; edit the community terms. They may **not** change the slug, appoint admins, or touch other communities.

**The admin UI needs no live updates.**

## 6. Registration, applications and terms (built: A6)

### 6.1 Registering
- **Front page:** `GET /api/registration` →
  `{ open, id, slug, name, generalTerms: {version, text} | null, communityTerms: {version, text} | null }`.
  `open: false` (no default community, or it is closed) → hide front-page registration. Otherwise register with `community` left out.
  REG1: with the system switch "Open sign-up" on, `open` is `true` also when no default community takes registrations; `id`, `slug` and `name` are then `null` and a
  registration makes the account without an application (the admins add it to a community; it then shows as a pending registration in Admin > Users, and the system
  admins get at most one "new registration" mail an hour). A `community` slug that does not accept registrations stays refused.
- **Community page** `/c/{slug}/register`: read `GET /api/c/{slug}`; offer registration only when `acceptsRegistrations`; register with
  `community: "<slug>"`. A blank slug is no community (`404`), never the front page.
- Show both terms texts and send their `version`s (`null` where a text is `null`). `message` is an optional note to the admins
  (plain text, at most 2000 characters).
- Refusals, the same for every address: `409 Community.RegistrationClosed`, `404 Community.NotFound`, `409 Terms.Outdated` (terms
  changed: reload and show them again), `400 Application.MessageLength`.
- Registration sends only the **confirm mail**. Once the address is confirmed, the user gets "application received" and the admins are
  alerted *(to confirm)*. After logging in the user is "waiting for approval of {name}" (`/me.pendingApplications`).

### 6.2 Apply to join (signed in)
`POST /api/communities/{id}/applications` `{ message?, generalTermsVersion?, communityTermsVersion? }` (id and versions from the entry
page) → `200 { communityId, name, slug, appliedOn }`, plus the "received" mail and the admin alert. Applying again while pending → the
same `200` (no new mail). Errors: `404 Community.NotFound`, `409 Community.RegistrationClosed`, `409 Community.AlreadyMember`,
`409 Terms.Outdated`, `400 Application.MessageLength`, `429`. Members see the community page instead.

### 6.3 The admins' queue and granting
- Who: a community admin (own communities) or a system admin; others get `403 Authorization.Forbidden`.
- `GET /api/communities/{id}/applications` → pending applications of **confirmed** addresses, oldest first:
  `[ { id, userId, userName, firstName, familyName, specialisation, organisation, city, country, canBeGranted, message, appliedOn,
  status: "Pending" } ]` (no email addresses). `message` is plain text. `canBeGranted: false` → show the entry without a grant button.
- `POST /api/communities/{id}/applications/{applicationId}/grant` → `200` with the same item and `status: "Granted"`. The user becomes a
  Member and gets the "approved" mail. Granting again → the same `200`. An applicant who is already a member: the application is closed,
  no mail.
- Grant errors: `404 Application.NotFound` (also for an application of another community), `404 Community.NotFound`,
  `409 Application.ApplicantBanned | ApplicantDisabled | ApplicantUnconfirmed | ApplicantCannotAct`.
- **There is no reject**: an application is granted or stays pending; for abuse, ban the account (§5).
- UI page: `/c/{slug}/applications` (the admin alert links here).

### 6.4 Terms gate
- An imported or Google-created account that has not accepted the current general terms gets `403 Account.TermsRequired` on every
  signed-in `/api` call except:
  - `GET /api/account/me` (`account.termsRequired: true`);
  - `GET /api/terms/current` → `{ generalTerms: {version, text} | null }`;
  - `POST /api/account/terms {version}` → `204`;
  - `POST /api/account/logout`.

  Anonymous endpoints (§1) are never gated.
- UI: on `termsRequired` or any `403 Account.TermsRequired`, show the general terms, post the version, then refetch `/me` (built in A7:
  the gate replaces the page, keeps the route, and offers sign out). On
  `409 Terms.Outdated`, reload the terms and show them again.
- It applies to running sessions from the next request. There is no re-acceptance when terms change later.

### 6.5 Mails
- To the user: "Your application to {community} was received", and "Welcome to {community}" (link `{PublicBaseUrl}c/{slug}`).
- To the admins: "iPath: a new application to approve". No names and no message, only the link to `{PublicBaseUrl}c/{slug}/applications`.
  It goes to the community's admins who can act, or to the system admins when there are none. At most one per community per hour.

### 6.6 Error codes (A6)
- `403 Account.TermsRequired`;
- `409 Terms.Outdated`;
- `409 Community.RegistrationClosed`, `409 Community.AlreadyMember`, `404 Community.NotFound`;
- `404 Application.NotFound`;
- `409 Application.ApplicantBanned`, `ApplicantDisabled`, `ApplicantUnconfirmed`, `ApplicantCannotAct`;
- `400 Application.MessageLength`.

## 7. Groups, cases, comments and images (built: P1a)

Read side for UI P1 (mockups 06 shell, 01 case list, 02 case view). The write side (wizard, edit, uploads) is §7.9 (CE1).

### 7.1 Who sees what
- **Groups.** Each group lives in one home community and has a membership mode: **`Own`** (members managed on the group) or
  **`Inherit`** (the members of the home community). Moderators are always assigned per group. A user reaches a group as an
  effective member (by the mode), as one of its moderators, or as an admin of the home community; a system admin reaches every group.
- **Cases**, by publication state:

  | State | Visible to |
  |---|---|
  | `Published` | effective members of the group, moderators, admins of the home community (an owner who left the group no longer sees it) |
  | `Unpublished` | the owner, moderators, admins of the home community |
  | `Draft` | **the owner only** (CE1): not moderators, not community admins, not the system admin; not in their lists or counts. D1: a draft in the trash (§5) is seen by nobody, its owner neither |
  | `Removed` | moderators, admins of the home community (`removalReason` is set) |

  A system admin sees everything. The Developer role alone gives no access to groups or cases.
- **The rule for refusals:** anything the caller may not see answers **`404`**, exactly like an id that does not exist
  (`Group.NotFound`, `Case.NotFound`, `Image.NotFound`), so existence is never revealed. The group management commands (§7.2) keep
  the rule of §5: a caller without the right gets `403 Authorization.Forbidden`, whether or not the group exists.
- Membership changes count from the next request: a user removed from a community loses its Inherit groups at once, but keeps the Own
  groups where they are a member.

### 7.2 Groups
- **My groups:** `GET /api/groups` →
  `[ { id, name, communityId, communityName, communitySlug, membershipMode: "Own" | "Inherit", access: { isMember, isModerator, canManage, canConfigure }, unreadCount, totalCount, newCasesCount, newCommentsCount } ]`,
  sorted by community name, then group name. `newCasesCount` / `newCommentsCount` (UIMOB3): the two reasons behind `unreadCount`, counted apart from the same published, visible cases: cases the caller never opened inside the new window (§7.3 `isNew`), and cases with new comments for the caller (`newComments > 0`); a case can be in both, so they need not add up to `unreadCount`; derived, one grouped query each; My groups shows a symbol for each that is above 0 and no number. `unreadCount` (Case list P2): the group's published cases that are new or have new comments for the caller (§7.3), counted for all groups in one query. `totalCount` (R38): the group's published cases the caller can see (the set `unreadCount` is counted from; drafts, removed and unpublished cases do not count; `0` for a group with none), also one grouped query; reading a case does not change it. These are the caller's own groups (effective member, moderator, or admin of the home
  community); a system admin's list holds their own groups only, not every group. Not paged.
- **Group counts (LIVE1):** `GET /api/groups/{id}/counts` -> `{ groupId, unreadCount, totalCount, newCasesCount, newCommentsCount, totals: { newCases, newComments } }`: the group's row of `GET /api/groups` (same `VisibleCases` filter) and the two sidebar badges of `GET /api/cases/counts`, in one small answer. What the UI refetches when a live event names the group. A group the caller does not see: `404` (like `GET /api/groups/{id}`).
- **Group details:** `GET /api/groups/{id}` → `{ id, name, communityId, communityName, communitySlug, membershipMode, access,
  moderators: [ { userId, userName } ], members: [ { userId, userName } ] | null, memberCount, description, blindOpinions }`. `members` is filled only for an Own
  group and only for a caller who manages its members (a moderator of the group, an admin of the home community, the system admin: `access.canConfigure`); otherwise `null` (for Inherit, the members are the community's, §5).
  `memberCount` (UI P3) is the number of effective members (the group's own rows, or the home community's members), for everyone
  who sees the group. `description`: a short plain text (max 200 characters) or `null`. `blindOpinions`: `"Never"`, `"Optional"` or
  `"Default"` (§7.10). `access.canConfigure`: the caller may change the group's settings (below).
- **Group settings (UI P3), one rule** (`Permission.EditGroupSettings`): the group's **moderators**, the home community's **admins**
  and the **system admin**; a member `403 Authorization.Forbidden`; a group the caller does not see `404 Group.NotFound`.

  | Call | Answer |
  |---|---|
  | `PUT /api/groups/{id}/name {name}` | `200 { name }`; validated like group creation (`400 Group.NameRequired`, `400 Group.NameLength`), unique within the home community in any spelling (`409 Group.NameTaken`; the group's own name in another case is fine). Audited as `Renamed {Old, New}`. |
  | `PUT /api/groups/{id}/description {description}` | `200 { description }`; blank clears; control characters are dropped, line breaks kept; over 200 characters `400 Group.DescriptionLength`, more than two lines `400 Group.DescriptionLines`. Audited as `DescriptionChanged` (no text). |
  | `PUT /api/groups/{id}/blind-opinions {mode}` | `200 { blindOpinions }`; `mode` is `Never`, `Optional` or `Default` (any case, else `400 Group.UnknownBlindMode`). Audited as `BlindOpinionsChanged {Old, New}`. A change never touches an existing case. **Never** is refused while a case of the group has blind opinions on: `409 Group.BlindCasesExist`, with `count` = how many ("Not possible: N cases in this group still have blind opinions on"). |

- **Questionnaire links (QL1):** which questionnaires a group offers per usage is set with `PUT /api/groups/{id}/questionnaire-links` by the same people as every group setting;
  a group with no own links for a usage inherits its community's (§7l).

- **Members and moderators (UI P3; R1b).** The single-member routes (`POST` / `DELETE /api/groups/{id}/members…`, `PUT` / `DELETE
  /api/groups/{id}/moderators/{userId}`) are retired: members and moderators are added, changed and removed through the Save of the member
  grid, `PUT /api/groups/{id}/member-rows` (and `PUT /api/admin/users/{id}/group-memberships`), see "Membership grid" below; a person is found by
  `POST /api/groups/{id}/member-candidates`. Adding and removing **members** is one rule,
  `Permission.ManageGroupMembers`: the group's moderators plus the community and system admins; every constraint of the add is the
  same for all of them. A moderator cannot remove a member who is also a moderator (their own membership included): `403`, only the
  admins do. **Appointing and removing moderators stays with the community and system admins** (`ManageGroups`; a moderator gets `403`).
- **Management** (`access.canManage`: admins of the home community and system admins). Commands answer as listed:

  | Command | Call | Answer |
  |---|---|---|
  | create a group | `POST /api/communities/{communityId}/groups {name, membershipMode}` | `201` with the group details |

  Errors: `400 Group.NameRequired | Group.NameLength | Group.UnknownMode` (mode is `Own` or `Inherit`, any case),
  `404 Community.NotFound | Group.NotFound | Account.NotFound`,
  `409 Group.NameTaken` (per community, any spelling) `| Group.MembersInherited` (a Member row on an Inherit group)
  `| Group.UserBanned | Group.UserDisabled | Group.UserUnconfirmed | Group.UserCannotAct` (members and
  moderators only from accounts that can act: not locked by an admin, and taken over if imported). Moderators need not be members;
  members and moderators may come from outside the home community (external experts).

### 7.3 Case list (mockup 01 v2, Case list P2)
`GET /api/groups/{id}/cases` with the list state as query parameters → `{ items, page, pageSize, totalCount, unreadCount, nextCursor, hasAccessionNo, hasBodySite, hasCaseType }`:
the **published** cases of the group the caller sees (drafts and unpublished cases are the sender's own: `GET /api/cases/hidden`
below; also for moderators, who have no "unpublished" filter). A group the caller may not see is `404 Group.NotFound`.

| Parameter | Meaning |
|---|---|
| `search` | 2 to 100 characters (else `400 Case.InvalidSearch`) over title, subtitle and description, case-insensitive, a parameter (never SQL text), `%` and `_` are plain characters. Legacy HTML descriptions are searched as stored, tags included. **Sqlite only:** case-insensitivity covers ASCII letters only (`lower()` of Sqlite); Postgres, which production runs, folds all letters. |
| `mine=true` | only the caller's own cases |
| `unread=true` | only cases that are new (never opened, and entered or published within the new window) or have new comments (posted within the window) for the caller |
| `new=true` | (CL1) only cases the caller never opened and that were entered or published within the new window (New cases) |
| `newComments=true` | (CL1) only cases with new comments for the caller (New comments) |
| `drafts=true` | (CL1) the caller's **own drafts** of the scope instead of the published cases, never anyone else's (not a moderator's, admin's or system admin's view either; trashed drafts are not listed). `mine`, `unread`, `new` and `newComments` are ignored then; search, sort and paging apply. Draft rows have `state: "Draft"` and open in the wizard. `unreadCount` still counts published cases. Absent or false: the list is what it was |
| `sort` | `newest` (default, by `enteredOn`), `oldest`, `activity` (the newest visible comment, else `enteredOn`), `title` (case-insensitive); anything else `400 Case.InvalidSort`. **ROW1:** also `sender` (the name the row shows: user name, or first and family name when the user name is an address), `type` (`caseType`), `accession` (`accessionNo`), `bodysite` (`bodySiteCode`), each ascending, or descending as `sender-desc`, `type-desc`, `accession-desc`, `bodysite-desc`; text compared upper-cased. **Cases without the value (no accession no., type or body site; imported cases) come last in both directions**, ordered by id among themselves. Every order ends with the id, so equal dates keep a fixed place. |
| `lang` | **ROW1:** two lowercase letters (default `en`; else `400 ValueSet.BadLanguage`): the language of `bodySiteTitle` |
| `page`, `pageSize` | numbered pages (page size 1-100, else `400 Case.InvalidPage`), for the desktop |
| `after` | the `nextCursor` of the previous answer: the following items by **keyset** (stable while cases arrive), for the phone's endless scroll; replaces `page`; an invalid cursor is `400 Case.InvalidCursor`. `nextCursor` is `null` on the last page. Cursors of `newest`, `oldest`, `activity` and `title` keep their format; a cursor made of ticks (`newest`, `oldest`, `activity`) is refused with `400 Case.InvalidCursor` by a text sort and the other way round; cursors of the text sorts (`sender`, `type`, `accession`, `bodysite`, either direction) carry no sort name, so one handed to another text sort is accepted and only acts as a position (the UI never does that). **ROW1:** the cursor of a text sort also carries whether the last item had a value, so paging stays exact across the values-then-empty boundary; control characters in a cursor are refused. |

**All of my groups (CL1):** `GET /api/cases` takes the same parameters and answers the same page over the cases of all of the caller's own groups
(effective member, moderator or home-community admin; a system admin gets its own groups, as `GET /api/groups`). My cases = `mine=true`, New cases = `new=true`,
New comments = `newComments=true`; each with search, sort and paging as above. `unreadCount` is `0` there (the sidebar counts are `GET /api/cases/counts`). Any signed-in user; a banned account `403`.

Each item:

```
{ id, title, state, enteredOn,
  subtitle,         // SUB1: one line or null
  accessionNo, caseType, bodySiteCode,   // SUB1: for the row layout (R47), each null when empty
  bodySiteTitle,    // ROW1: the code's name in `lang`, from the topography value set of the case's group (the in-memory catalog, no extra query per row); null without one
  imageCount,       // ROW1: what the case view counts as images: stored images and stored whole-slide images (an external slide link and a plain file are not counted); 0 when none or when `canOpen` is false
  commentCount,     // ROW1: the comments the caller sees on the case, removed ones left out; blind rules as the case view (7.10), so it equals CaseDto.commentCount; 0 when `canOpen` is false
  groupId, groupName,   // CL1
  owner: { userId, userName, city },
  isNew,            // the caller never opened the case and it was entered or published within the new window (their own cases are never new)
  newComments }     // comments of others the caller sees, posted after the caller's last visit and within the new window
```

`unreadCount` is the group's number of cases with `isNew` or `newComments > 0`, whatever the filters are (the "mark all" question).
**Flags (ROW1):** `hasAccessionNo`, `hasBodySite`, `hasCaseType` are `true` when any case of the **whole filtered list** (every page; after search and chips, inside the same access filter as `totalCount`) has the value, so the UI leaves out a column that is empty for the whole list on every page. They are computed with `totalCount` in one query; another user's hidden cases, drafts, removed cases or a group the caller does not see never change them. Additive: `false` for an empty list.
**New window (NEW1):** only a case entered or published (whichever is later: a draft started long ago and published today is new; an imported case counts from its legacy entry date) within the last `Cases__NewWindowDays` days (default 30, the same for everybody) can be `isNew`, and only a comment posted within them counts in `newComments`; older ones are never new, whether or not the caller opened them. `unreadCount`, the `unread`, `new` and `newComments` filters, the sidebar counts and "mark all" use the same window, so "mark all" marks exactly the cases shown as unread.
**Hidden blind opinions never count** as new comments: `newComments`, `unreadCount`, the sidebar numbers and the `unread` filter all read
the comments through the same rule as the case page (§7.10); an opinion that becomes visible later (the caller locks their own) counts if
it is newer than the visit. `activity` sorts by visible comments only, so it tells nothing of hidden ones.

- **Visits:** `POST /api/cases/{id}/visit` -> `204`, the case page calls it when it opens a case (only moves forward; a draft or a case the
  caller does not see is `404 Case.NotFound`). `POST /api/groups/{id}/cases/read` -> `200 { count }` marks every unread published case of the
  group the caller sees as visited now.
- **My drafts & unpublished:** `GET /api/cases/hidden` -> `[ { id, title, state: "Draft" | "Unpublished", enteredOn, groupId, groupName } ]`,
  newest first, the caller's **own** cases in all groups and nobody else's (not for a moderator, community admin or system admin either; a
  draft in the trash is not listed). Not paged.

`bodySiteCode` and the other clinical fields are no longer in the list (use the case view, §7.4). `enteredOn` is when the case was
entered (for imported cases, the original date).

**Previous / Next in the list** (UI P2): `GET /api/groups/{groupId}/cases/{caseId}/neighbours` -> `{ previousId, nextId, position }`:
the ids of the cases before and after this one among the **published cases the caller sees, newest first** (the list's default order,
without the search, chips and sort of the list: the filtered order is not followed), `null` at either end; `position` is the case's
1-based place in that order (page = `ceil(position / pageSize)`). An unpublished or removed case the caller sees (its sender, a moderator)
has its place among the published ones; a draft is `404 Case.NotFound`, like a case the caller may not see or one of another group
(the UI then shows no Previous / Next). The case page's Up returns to the list in the state the caller left it.

### 7.4 Case view (mockup 02)
`GET /api/cases/{id}` →

```
{ id, groupId, groupName, communityId, communityName,
  title, subtitle, accessionNo, description, descriptionFormat: "Plain" | "LegacyHtml",   // SUB1: subtitle, one line (max 300) or null
  caseType, bodySiteCode, legacyType,         // P1d: legacyType, the old free-text "type" (imported cases), or null
  state, removalReason, enteredOn, publishedOn,
  owner: { userId, userName, city },
  images:   [ { id, position, originalFileName, contentType, size, original, thumbnails: { small, medium, large },
                available } ],                // P1d: false = no original stored; the addresses answer the placeholder
  comments: [ { id, author: { userId, userName, city }, text, postedOn, documentId,
                locked, canEdit, editableUntil, canLock,   // D1 (§7.10)
                type, removed, removedBy, canDelete } ],   // K1a (§7h)
  commentCount, commentsHidden,               // the comments the caller sees; blind opinions (§7.10)
  blindOpinions, hiddenOpinionCount, canRevealOpinions,       // D1 (§7.10)
  canComment,
  coverImageId,                               // P1b: the cover's image id, or null
  documents: [ DocumentNode ] }               // P1b: the case's document tree, root level

DocumentNode:
  { id, kind: "Folder" | "Image" | "ExternalSlide" | "Wsi" | "File",  // more kinds later (Textslide): show an unknown kind as a plain entry
    title, description,                       // folders: title (always) and description (plain text, may be null);
                                              // external slides: title (may be null); null for images
    magnification,                            // IMP2A, images: the old iPath's magnification text ("40", "100x", "."), at most 50 characters, or null
    image,                                    // images: the same object as in `images` (same position); null otherwise
    file,                                     // F1, Wsi and File: the same shape as an image object, `position` 0; null otherwise
    children: [ DocumentNode ],               // folders: their contents in order; [] otherwise
    externalSlide }                           // P1d, external slides: { url, host }; null otherwise
```

- **P1b: a case holds a tree of documents.** A folder holds images and further folders, in order. `images` stays: every image of
  the tree, flattened depth-first (each folder's contents where the folder is), so `position` runs 1, 2, 3 … over the whole tree.
  Screens that do not show folders can keep using `images` only.
- **F1: every stored file has a kind.** `Image` (a known image type, shown inline), `Wsi` (a whole-slide image stored here: a pyramid
  TIFF or SVS, or a `.dzi.zip`; shown as a tile with its thumbnail and a small "WSI" badge, opened in the viewer, V1a) and `File`
  (anything else: a tile with the file icon, name and size; it opens in place with a Download button; `thumbnails` is always null).
  **FILES1:** the old iPath's `file` objects arrive as `File` documents with `description` and the uploader's name; their bytes are on
  the read-only share, so `available` is false (a tile with the name and no download) until the check pass has found them, and a `File`
  is only ever sent as a download (`GET /api/files/{id}`, `Content-Disposition: attachment`, never inline, whatever its stored type says).
  **V1a, documents in the UI:**
  every stored file is a gallery tile and a step of the image view (‹ › and the strip run across all of them); a document node of
  kind `Image`, `Wsi` or `File` also carries the optional `title` and `description` its editors gave it (§7.9, "Edit image"); the
  title replaces the file name in the tile caption, the breadcrumb and the position line. **IMP2A:** an imported image may also carry
  `magnification`, the old iPath's text as it was ("40", "20X", "." and so on, never edited here); show it as a small label with an "x" after it
  (`40` becomes `40x`, a value that already ends in x or X stays, "." stays) next to the title; plain text, never HTML. Stored-file objects (`images[]`, `file`, the upload answer) all have the shape
  `{ id, position, originalFileName, contentType, size, original, thumbnails, available, kind, download, sha256 }`: `sha256` (UPLINK1, G4) is the SHA-256 of the stored original as the server computed it while the bytes arrived,
  lower-case hex, the same value as the ETag of `GET /api/files/{id}` without its quotes (`null` for a file with no original); a client that hashed the bytes it sent compares it with this one and needs no second request. `kind` is `"Image"`,
  `"Wsi"` or `"File"`; `download` is the attachment address (§7.5), the same for every kind; `original` is the inline address for an
  image and the download address for the others (never put it in an `<img>`); `thumbnails` is `null` for a `File`; `position` is
  the image's place in `images` and 0 for `Wsi` and `File`. `images` holds **images only**; slides and files appear in `documents`
  (nodes with `file`). The cover is always an image.
- **The cover** (`coverImageId`): the first image at the root; when the root holds no image, the
  first image found depth-first. It is not always `position: 1` (a folder before a root image comes first in `images`).
- `original` and `thumbnails.*` are absolute addresses built from `App:PublicBaseUrl`; use them as they are. The image endpoints
  (§7.5) are the same for images inside folders, with the case's access check.
- `comments` are oldest first; `text` is plain text.
- **The description rule** (P1d, the maintainer's trial review):
  - `Plain`: plain text. Render it as text (escaped), keeping line breaks. Never as HTML. Imported cases whose description holds
    no HTML tag are `Plain` (SUB1: the legacy subtitle is the case's own `subtitle`, no longer the first paragraph; a case imported before it moves it on the next import run).
  - `LegacyHtml`: HTML from the old iPath (the import decides per case: a tag of a known HTML element, or the old `html` marker),
    **already sanitised on the server** with the maintainer's allow-list: `p div br b strong i em u ul ol li a` (`div` is kept as a
    paragraph: the old editor wrote one per line). Any other tag goes and its text stays (span, font, tables, headings);
    scripts, styles, frames and objects go with their content; images go. Attributes: only `href`, and only `http`/`https` (an
    anchor with any other address, `javascript:`, `mailto:`, relative or `www.` without a scheme, is unwrapped to its text).
    Every link gets `target="_blank"`, `rel="noopener noreferrer"` and its host as `title`, set by the sanitiser and never taken
    from the input. The UI renders it with `v-html` inside its own container after its own second pass with the same list.
  - **Links in the UI:** after every link that leaves iPath an external mark (↗). Bare `http`/`https` addresses in plain
    descriptions, in comments and in the text of legacy HTML become links at render time (the stored text never changes):
    shown as the host plus the mark, the full address as title, same `target`/`rel`. Trailing `. , ; : ! ?` and an unmatched
    `)` are not part of an address; `www.…` without a scheme and other schemes stay text.
- **External slides** (`ExternalSlide`, the old "dotslide"): a whole-slide image on another server. `externalSlide.url` is an
  absolute `http`/`https` address (checked on import; others are skipped), `host` its host. Show a gallery tile
  "WSI · {host}" that opens `url` in a new tab with `rel="noopener noreferrer"`. Not part of `images`.
- `canComment`: `true` when the case is published **and the caller is in the case's group scope** (an effective member, a moderator or an admin who manages the group). Show the comment box then. **Owner outside the group (D1):** the owner of a Published case can always open it (`GET /api/cases/{id}`, its images and files, responses, notification links, My cases with `canOpen: true`) even when they left, were removed or were banned in the group or the community; for them `canComment` is false, `writableCommentTypes` is empty, `can.*` is false and every write (comment, edit, upload, publish, room) is refused as for any non-member (404). They still get 404 for every other case of the group, the group page, the group's case list and neighbours. Removed cases stay hidden from the owner; blind-opinion rules are the same as for members. Today's UI keeps its prev/next arrows; a click on another case is refused.

### 7.5 Comments and images
- **Write a comment:** `POST /api/cases/{id}/comments {text, documentId?}` → `201 { id, author, text, postedOn, documentId }`. Anyone
  who sees a **published** case may comment. Errors: `404 Case.NotFound`, `409 Case.NotPublished` (the caller sees the case, but it is
  a draft, unpublished or removed), `400 Comment.TextRequired | Comment.TextLength` (at most 10,000 characters, trimmed),
  `404 Document.NotFound` (P1d: `documentId` is not a document of this case). Editing: §7.10 (D1). K1a: `type` (§7h) and delete (§7h).
- **Comments on one document** (P1d): `documentId` is the image, folder or external slide of the same case the comment is about,
  `null` for a comment on the case. Imported annotations on an imported document keep it; one on an object that was not imported
  (another class, an unsupported image type) is on the case. The case view may show "on image n" (`images[].position`).
- **View of a slide comment** (VIEW1): `POST .../comments {..., viewRegion?: {x, y, width, height, thumbnail?}}`. Only on a comment whose
  `documentId` is a document of kind `Wsi` (a slide opened in the built-in viewer); every other comment has no view. `x`, `y`, `width`,
  `height` are fractions (0..1) of the image's own width and height, `x`/`y` the top-left corner; all four are required (a missing or `null` one is `Comment.ViewRegionInvalid`, never 0); `x`, `y` < 1, `width`, `height` at least `1e-6`,
  the rectangle inside the image apart from `1e-6` of slack, which is clamped. `thumbnail` is optional: a JPEG of what the viewer showed, as base64,
  at most 24 KB of bytes and 200 x 200 px; the server fits it into 150 x 150 px, encodes it again without metadata and stores only those bytes (the
  answers carry the stored base64). Without a thumbnail the view is still saved (the UI then frames the region on the slide's `small` thumbnail).
  Errors, all `400`: `Comment.ViewRegionInvalid` (numbers or ranges), `Comment.ViewRegionNeedsDocument` (no `documentId`),
  `Comment.ViewRegionNotOnThisDocument` (the document is not a `Wsi`) and `Comment.ViewThumbnailInvalid`. The first three, and `ViewThumbnailInvalid` for a `thumbnail` string that is too
  long to be 24 KB, are answered together with the type rules. A thumbnail that is not base64, not a JPEG, over 24 KB of bytes or over 200 px is answered after the 404/403/409
  checks and the form checks, so a caller who may not comment never causes a decode. A comment is never stored when one of them is returned. The view never changes after posting (not by an edit, a manager's edit or a lock); a delete clears it.
  `CommentDto.viewRegion` (`{x, y, width, height, thumbnail} | null`; `thumbnail` null when none was sent; null on a tombstone and for every
  comment without a view) is in the case read, the post, edit, lock and delete answers, the revealed opinions and `POST /api/sync`, under the comment's own visibility
  rules (a blind opinion's view is hidden with it). The chosen-id retry (§7n) answers the existing comment, so a second region is ignored. No new endpoint.
- **Blind opinions** (legacy `option_hidecomments`): the rule changed in D1, see §7.10.
- **Original:** `GET /api/images/{id}` → the file with its stored type (`image/jpeg`, `image/png`, `image/gif`, `image/bmp`,
  `image/tiff` or `image/webp`; never derived from the file name). Browsers cannot show `image/tiff` or some `image/bmp`; show the
  `large` thumbnail in the viewer and offer the original as a download.
- **Original (images only):** the endpoint above answers `404 Image.NotFound` for a `Wsi` or `File`; only the image allow-list is ever
  sent inline.
- **Download (F1):** `GET /api/files/{id}` for any stored file (image, `Wsi` or `File`) with the case's access check: always
  `Content-Disposition: attachment` (the original name, RFC 6266 with `filename*=UTF-8''...`), `X-Content-Type-Options: nosniff`,
  `Content-Security-Policy: sandbox; default-src 'none'`, **`Cache-Control: private, max-age=86400`** (one day, never `public`: access can be
  withdrawn) and the file's **SHA-256 as a strong `ETag`** (`304` on `If-None-Match`; the access check runs before it, so a revoked
  caller gets `404`, never `304`). The headers do not stop a same-origin `fetch`, which is how the browser reads a pyramid TIFF.
  `Content-Type` is `application/octet-stream` unless the stored type is `application/zip`, `application/gzip` or `image/tiff`
  (HTML, SVG, XML, JavaScript and PDF never go out with their own type, so none renders in iPath's origin). **Range requests** are
  answered (`206`, `Accept-Ranges: bytes`): a store that cannot seek (S3, later) is first copied whole into the local cache
  (`Files:Cache:*`, §9). Missing or not visible: `404 File.NotFound`.
  Open it with a plain link (`<a href download>`); the cookie goes along.
- **PDF preview (REVIEW3, R19):** `GET /api/files/{id}/preview` is the one place a stored file is sent inline: only a PDF, by its stored type
  `application/pdf` **and** its first bytes (`%PDF-`); every other file, and a PDF whose bytes do not start so, answers `404 File.NotFound`.
  `Content-Type: application/pdf`, `Content-Disposition: inline` (the original name), `X-Content-Type-Options: nosniff`,
  `X-Frame-Options: SAMEORIGIN` and `Content-Security-Policy: default-src 'none'; frame-ancestors 'self'` (the document may be framed by iPath's own pages
  only and may load nothing; `sandbox` is left out because the browsers' PDF viewers do not start in a sandboxed frame), the same caching, `ETag`,
  `Range` and access check as the download. The file viewer puts it in an `<iframe src>` (the path of `download` plus `/preview`) when the
  browser says it shows PDFs itself (`navigator.pdfViewerEnabled`) and the screen is no phone or touch device; the app (device token, not allowed
  on this route) and phones keep the Download button. The download address above is unchanged: PDFs still go out as an attachment.
- **Slides (V1a, `.dzi.zip`):** `GET /api/files/{id}/dzi` is the descriptor (`application/xml`), rewritten from the stored zip so that its
  `Url` is the root-relative `/api/files/{id}/dzi_files/` and OpenSeadragon finds the tiles; `GET /api/files/{id}/dzi_files/{level}/{column}_{row}.{ext}`
  is one tile, the stored bytes read by byte range (no extraction, no re-encode; a deflated entry is inflated). Level, column and row
  are canonical decimal numbers inside the slide's grid and `ext` is `jpg`, `jpeg` or `webp`; anything else, a file that is not a
  `.dzi.zip` (a pyramid TIFF included), a tile whose bytes are not JPEG or WebP, and a file the caller may not see all answer
  `404 File.NotFound`. Same headers and caching as the download, plus the type from the bytes (`image/jpeg` or `image/webp`).
  A pyramid TIFF or SVS needs no endpoint of its own: the UI's GeoTIFF tile source reads `GET /api/files/{id}` with range requests.
  The UI never builds an address from a host: it uses the path of `download` (same site, same cookie).
- **Thumbnails:** `GET /api/images/{id}/thumbnails/{size}` with `size` = **`small`** (160 px), **`medium`** (480 px) or **`large`**
  (1280 px): the longest edge, aspect kept, never enlarged; always `image/jpeg`. **F1:** a `Wsi` gets its thumbnail from its smallest
  pyramid level (a TIFF page or a `.dzi.zip` level), never from the full-resolution data,; a `File` has none (`404 Image.NotFound`). Made on the first request and cached on the server
  (the first request of an image may take a moment). Another size → `400 Image.UnknownSize`.
- **Headers** on every image answer: `X-Content-Type-Options: nosniff`, `Cache-Control: private, no-cache` and an `ETag`. The browser
  keeps a copy but asks again on every use (`If-None-Match` → `304` when unchanged), so the case's access check runs each time: a
  removed case or a sign-out on a shared computer counts at once. No shared cache.
- **Placeholder:** `200` with a light grey PNG with a small picture icon (P1d; the UI's "Image not available" tile uses the same
  colours and icon, shown when `available` is false), the header `X-iPath-Placeholder: missing` and `Cache-Control: private, no-store` (no ETag;
  the real image may arrive later). Served by both endpoints when the original is missing; by the thumbnail endpoint also when the
  original cannot be read as its stored type, is larger than 64 MB, or has more than 100 million pixels. The original endpoint never
  decodes: an unreadable original is sent as stored.
- Access is the case's, on every call: an image of a case the caller may not see is `404 Image.NotFound`. Use the addresses in `<img>`
  directly; the cookie goes along (same site).

### 7.6 Development content (`seed-dev`)
After the B1 seed, `seed-dev` adds in the default community: the groups **"Sample consultations"** (Inherit) and **"Sample reference
panel"** (Own); the account **`dev-member`** (`dev-member@` + the admin's mail domain, same password as the admin, member of the Own
group only); the development admin becomes an admin of the community; 13 cases in all four states (one with `LegacyHtml`; D1: "Sample 13"
in the Inherit group has blind opinions and no opinion yet), 15
generated images (jpg, png, one tif, one bmp: a colour field with "Sample n/m") and 18 comments (UI P2: "Sample 3" is the long case, with a long description and 12 comments, three of them on its second image). All synthetic. A second run changes
nothing. `seed-dev --legacy-users N` (A7) adds N synthetic imported accounts on each run (`legacy-<n>@legacy.localhost`, user name
`legacy.<n>@old-ipath.localhost`, weak legacy password `simple1`, terms to accept, members of the default community). The images live under `Files:Root` (default: `%LOCALAPPDATA%\iPath\files`, i.e. `~/.local/share/iPath/files` on Linux).

### 7.6b Demo content (`seed-demo`, DEMO1)
For a showcase host (not development): `Demo__Enabled=true [Demo__Password=<from the secret store>] dotnet iPath.Api.dll seed-demo [--force-demo]`.
Creates the community **"Demo community"** (slug `demo`; not the default community), three groups (**Demo teaching cases** Inherit, **Demo
reference panel** Own, **Demo case club** Own), the accounts `demo-admin` (moderator of the three groups, no admin role), `demo-author` and `demo-viewer`
(`<name>@demo.example`), ten synthetic cases (one draft) with generated images, and a few comments. The viewer sees the teaching cases and
the club, not the panel. Insert-only and idempotent (every row has a fixed id derived from a key). Without `Demo:Password` the three
passwords are generated and printed once on the console. Refuses unless `Demo:Enabled` is true, always on legacy-imported data, and on
other accounts unless `--force-demo`. Rule table: the DEMO1 report (project archive).

### 7.7 What the mockups show that P1a does not deliver
See the P1a report (project archive) ("Mockups 01/02"): workflow status (Open/Answered), unread and "new" markers, body-site labels,
the subtitle line, WSI and PDF documents, the questionnaire fields, comment types, replies and image points, the case number, the
filters and sort options, and the action buttons (prev/next within the list: UI P2, §7.3).

### 7.8 Legacy group import (`/dev`, built: P1b)
Developer **and** Admin (either alone: `403`). Without `ConnectionStrings:LegacyIPath` the list and the start answer
`409 LegacyImport.NotConfigured`.

| Call | Answer |
|---|---|
| `GET /api/dev/legacy-import/groups?search=&page=1&pageSize=25` | `{ items: [ { legacyId, name, communities: [ {legacyId, name} ], caseCount, memberCount, lastActivity, importedGroupId, homeCommunityDecided } ], page, pageSize, totalCount }` |
| `POST /api/dev/legacy-import/groups/{legacyId}/import` | `202` with the run (below); `404 LegacyImport.GroupNotFound`, `409 LegacyImport.HomeCommunityNotDecided | DefaultCommunityNameTaken | AlreadyRunning | CommandLineRunUnfinished` (the last: a run started by `import-legacy-structure` or `import-legacy-content` is unfinished; finish it with the same command or abandon it with `abandon-legacy-run`)\| DefaultCommunityNameTaken \| AlreadyRunning` |
| `GET /api/dev/legacy-import/runs?page=1&pageSize=25` | `{ items: [ run ], … }`, newest first |
| `GET /api/dev/legacy-import/runs/{id}` | `{ run, counts: [ {kind, outcome, reason, count} ], log: [ {at, text} ], review: [ {kind, legacyId, parentLegacyId, title, caseCount, imageCount} ] }` |

A run: `{ id, legacyGroupId, groupId, groupName, state: "Queued" | "Running" | "Succeeded" | "Failed", phase, attempts, lastError,
startedOn, finishedOn }`. `outcome` is `Imported | Updated | Unchanged | Kept | Restored | Skipped`; `reason` names a skip (`Deleted`,
`Hidden`, `OwnerNotImported`, `Invalid`, `HoldsOtherDocuments`, …) or why a row was updated or restored. The old system wins for content (OW1):
`Updated` with `ChangedHere` is a case or comment edited here and written over; `Restored` with `RemovedHere` is a row removed here and brought back;
`DeletedInLegacy` / `HiddenInLegacy` (`Updated`): gone in the old iPath since an earlier run, so removed here too, edited here or not.
`Kept` is only used for structure (community, group, member, blind mode).
`review` lists what was not imported for the maintainer to decide (`GroupRootFolder` with the folder's title, `NestedCase`); titles appear
only there, never in `log`. Poll the run while it is `Queued` or `Running`.

IMP2A: new count kinds `ImageComment` (the old image's own comment as a case comment on that image, keyed on the negated image id; skips
`EqualsCaption`, `CaseNotImported`, `DocumentNotImported`, `AuthorNotImported`, `Invalid`; `Updated` with `EqualsCaption` when a caption now says the
same), `Caption` (reason `Title`, `Description` or `Cleared`) and `Magnification`; counts only, never a text.

P1d: `phase` runs `Communities`, `Group`, `Members`, `Cases`, `Images`, `Comments`, `Visits`, `Done` (images before comments, so a
comment can keep its image). New count kinds: `ExternalSlide` (skip reason `UrlInvalid`), `File` (FILES1: the old `file` objects, counted like `Image`, no skip reasons of their own beyond `CaseNotImported`, `FolderNotImported`, `Invalid`), `CommentMovedToCase` (with the reason the
object was not imported) and `Visit` (one per user and case from the legacy `lastvisit`; skips `UserNotImported`,
`CaseNotImported`; the newer date wins on a re-import, so `Updated` or `Unchanged`), and `DocumentVisit` (fix round: the same for
imported folders, images and external slides; skip `DocumentNotImported`). The UI uses case visits only for now.

### 7.9 Case entry (built: CE1)

The wizard "Simple" (mockup 07, variant 1) and the case page's actions. Every call takes the case through the visibility rule of
§7.1 first: **not visible → `404 Case.NotFound`** (a draft of someone else, too). Then the caller's rights: **not allowed →
`403 Authorization.Forbidden`**; allowed but not in this state → `409`.

- **Editors** of a case: its owner **while still an effective member of the group** (an owner who left keeps reading and discarding
  their draft, nothing else), the group's moderators, the home community's admins, the system admin. A draft's only editor is
  its owner. Editors edit, add and remove images, reorder, publish and unpublish. **Discard** is the owner's, for a draft only.
- **`can`** in the case details (§7.4) says what the caller may do: `can: { edit, addImages, publish, unpublish, discard, changeBlindOpinions, addSlides }` (`addSlides`, WSI1: may add files and Slide Scan upload is on for the case's group; §7y). Show an
  action only when its flag is true (hidden, not disabled); the server checks every call anyway. `changeBlindOpinions` (UI P3) is
  true for whoever may edit: the option is part of Edit.
- **`version`** in the case details: edit and publish name it; every change (edit, publish, unpublish, adding, removing or
  reordering images) increments it. Two saves that overlap anyway: the later one gets `409 Conflict.Concurrency` (load again).

| Call | Answer |
|---|---|
| create a draft: `POST /api/groups/{groupId}/cases {title, subtitle?, accessionNo, caseType, description, blindOpinions?}` | `201 { id, version, state: "Draft" }`. Only an **effective member** of the group (§7.1); a moderator or admin who is not a member: `403`; a group the caller does not see: `404 Group.NotFound`. All fields optional: a draft may be untitled (`title` reads `""`). `blindOpinions` (UI P3, default `false`): the case starts with blind opinions (§7.10). |
| edit: `PUT /api/cases/{id} {version, title, subtitle?, accessionNo, caseType, description, blindOpinions?}` | `200 { id, version, state }`. Title, accession no., case type and description replace the stored ones (`null` clears), except: `subtitle` (SUB1) is the other way round: absent or `null` **keeps** the stored one, `""` or blank clears it, otherwise it is trimmed, one line of at most 300 characters (`400 Case.SubtitleLength` / `Case.SubtitleLineBreak`, also on create); and a `LegacyHtml` description is kept when `description` is `null`, and replaced by plain text otherwise (the UI offers it as plain text with links as addresses; the original HTML stays stored apart, and a re-import writes the legacy HTML back over the edited text, OW1). `blindOpinions` (UI P3): `null` or absent keeps the option, `true` / `false` sets it; switching it off shows every opinion at once (§7.10); a change is audited as the edited field `CommentsHiddenUntilOwnComment`. A version other than the current: `409 Case.VersionConflict` (load again). A published case needs a title. A removed case: `409 Case.InvalidTransition`. |
| publish: `POST /api/cases/{id}/publish {version}` | `200 { id, version, state: "Published" }`; from `Draft` or `Unpublished`; another version: `409 Case.VersionConflict`; a draft's first publication needs a title, free text that is more than the group's case template (letters and digits compared, case and spacing ignored), or a questionnaire response with at least one answer, else `400 Case.ContentRequired` (WIZ3; replaces `Case.TitleRequired` and `Case.ClinicalTextRequired` on publish; republishing an `Unpublished` case is not checked, and a title is no longer required); other states: `409 Case.InvalidTransition`. |
| unpublish: `POST /api/cases/{id}/unpublish` | `200 { … state: "Unpublished" }`; from `Published` only, else `409 Case.InvalidTransition`. Republish with publish. |
| discard a draft: `DELETE /api/cases/{id}` | `204`; deletes the draft, its documents and image files (audited with the image count). Not the owner: `403`; not a draft: `409 Case.NotADraft`. |
| upload a file: `POST /api/cases/{id}/images`, `multipart/form-data`, one file part (the path keeps its CE1 name) | `201` with the stored-file object (§7.4: `kind` `"Image"`, `"Wsi"` or `"File"`), appended at the end of the root. |
| reorder: `PUT /api/cases/{id}/images/order {imageIds}` | `204`. `imageIds`: **all** images at the case's root, in the new order; the first is the cover. Anything else (missing, extra, twice): `409 Case.ImagesChanged` (load again). Folders keep their places. |
| edit an image, slide or file ("Edit image", V1a): `PUT /api/cases/{id}/documents/{documentId} {title, description}` | `200 {title, description}`: both optional, blank clears, trimmed; whoever may edit the case (`403` otherwise; `404` for another case's document or a folder; `409` on a removed case); title at most 200 and description at most 10,000 characters (`400 Document.TitleLength` / `Document.DescriptionLength`). Audited as `DocumentEdited` with the field names only; the case's version does not change. |
| upload into a folder (C4b): `POST /api/cases/{id}/images?parentId={folderId}` | as an upload, appended at the end of that folder (max + 1 of its children). A `parentId` that is not a folder of this case (another case's folder, an image, unknown): `400 Document.ParentNotAFolderOfTheCase`, checked before the file is read. The answer's `position` is the number of images in the case plus one, not the file's place in the tree; reload the case for that. |
| create a folder (C4b): `POST /api/cases/{id}/folders {title}` | `201 {id, title}`, empty, at the end of the root. Same rights as an upload (`403`, `404`, `409` on a removed case); title trimmed, control characters removed, 1 to 200 characters (`400 Document.FolderTitleInvalid`). Audited as `FolderAdded`; the case's version increments. |
| reorder inside a folder (C4b): `PUT /api/cases/{id}/folders/{folderId}/order {imageIds}` | `204`. `imageIds`: **all** stored files (image, slide, file) of that folder, in the new order; sub-folders and external slides keep their places; only that folder's rows change. Not exactly its files: `409 Case.ImagesChanged`; not a folder of this case: `404 Folder.NotFound`. |
| remove a folder (C4b): `DELETE /api/cases/{id}/folders/{folderId}` | `204` for an **empty** folder (audited `FolderRemoved`; a folder the legacy import wrote leaves a `LegacyRemoval`, so a re-import does not bring it back). A folder with files: `409 Folder.NotEmpty`; not a folder of this case: `404 Folder.NotFound`. There is no rename. |
| remove an image, slide or file: `DELETE /api/cases/{id}/images/{imageId}` | `204`; the file is deleted (audited). Not a stored file of this case: `404 Image.NotFound`. |

**Uploads (F1: any file).** One file per request (upload several files as parallel requests; each shows its own progress). Nothing is
refused for its type. The **kind** is decided by the content, never by the file name or the browser's type:

- a known image by its first bytes (JPEG, PNG, GIF, BMP, TIFF, WebP) is an `Image`, checked as before (`Image.Unreadable`,
  `Image.TooManyPixels`); `photo.jpg` holding a PNG is stored as `image/png`;
- a **TIFF or BigTIFF with a pyramid** (a tiled first page with smaller tiled pages after it, or the Aperio description, i.e. an SVS)
  is a `Wsi`, stored as `image/tiff`; a multi-page scan of strips stays an `Image`;
- a **zip with the `.dzi.zip` structure** is a `Wsi`, stored as `application/zip`: exactly one `name.dzi` descriptor (Deep Zoom
  namespace, `Format` jpg, jpeg or webp, tile size 32 to 4096, plausible dimensions) at the root or one folder down, tiles named
  `name_files/{level}/{column}_{row}.{format}` inside their level's grid, the top level complete, every entry a plain relative name
  (no `..`, no leading slash, no backslash, no control character), at most 300,000 entries and a total declared size within the
  upload cap. Only the zip's directory and the descriptor (at most 64 KiB, DTDs off) are read; nothing is extracted or decompressed
  beyond that. The **name does not matter**: `slide.zip` with the structure is a `Wsi`, `slide.dzi.zip` without it is a `File`;
- anything else is a `File`, stored as `application/zip`, `application/gzip`, `application/pdf` (sniffed) or `application/octet-stream`.

Errors: `400 Image.TooLarge` (over `Files:MaxUploadBytes`, **default 4 GB**, checked while streaming; the body is never buffered, the
server stops reading soon after the cap), `Image.FileNameInvalid` (a NUL, no name left, or over 255 characters), `Image.FileRequired` (no
file part), `409 Case.TooManyImages` (`Files:MaxImagesPerCase`, default 500; images, slides and files count together), `429` (more than
`RateLimiting:Upload:PermitLimit` uploads per minute per user, default 120); `413` if the request itself is far over the cap. An empty
file is accepted as a `File` of size 0. The stored file name is the last path segment without control and format characters (bidi marks),
in NFC. Uploads work on drafts and on published and unpublished cases (not removed: `409 Case.InvalidTransition`). Thumbnails are made
on demand (§7.5). **Limits:** only this endpoint's request body limit follows the cap (`Files:MaxUploadBytes` plus 1 MiB for the multipart
framing); every other endpoint keeps Kestrel's limit of 1 MiB. There is no request timeout on uploads; Kestrel's minimum data rate (240
bytes per second after a 5 second grace) still cuts off a stalled connection.

**Per-user limits on uploads (F1 fix round).** Only on the upload endpoint:

- **Simultaneous uploads:** `Files:MaxConcurrentUploadsPerUser` (default 3). The next one gets `429 Upload.TooManyAtOnce` at once, before its
  body is read; the slot frees when an upload ends, however it ends.
- **Quotas** (both off by default; `0` or empty means unlimited), counted **while the body streams**, so a file that would cross one is refused at
  that byte and its partial file is deleted: `Files:MaxStoredBytesPerUser` (the originals of every kind the user has stored in all; deleting a
  file frees it) and `Files:MaxBytesPerUserPerDay` (bytes the user uploaded on the current UTC day; deleting does not give them back; kept
  in memory, so a restart starts the day afresh). Crossing one answers **`413 Upload.QuotaExceeded`** with the extra member `quota`:
  `"stored"` or `"daily"`. Show the matching message; `stored` clears when files are deleted, `daily` at UTC midnight.
- **Form fields:** before the first file part the request may carry at most 8 other parts and 64 KiB of them, else `400 Upload.FormInvalid`.

**Lists.** The group list is published cases only (§7.3). The caller's own drafts are listed with the Drafts filter (`drafts=true`, CL1) and on
"My drafts & unpublished". A draft row has `state: "Draft"`; open it in the wizard. Nobody else sees it.

**Audit.** `Created`, `Edited` (field names only, never values), `StateChanged`, `Discarded` (image count), `ImageAdded`,
`ImageRemoved`, `ImagesReordered`; no titles, texts or file names.

**D1: publish and unpublish** belong to every editor at any time; there is no "unpublished by a moderator" lock (the sender may
republish what a moderator unpublished). The case page shows Publish (unpublished cases; a draft is published from the wizard) and
Unpublish from `can`. A banned user gets `403 Account.Banned` on every call. **Adding images** is the owner's (while a member) and the
case's managers'; the legacy per-case option `LegacyAllowAdd` has no effect.

### 7.10 Comment grace time and blind opinions (built: D1)

- **Grace time.** The author edits their own comment for the grace time: `Comments:GraceTime` (15 minutes), overridable per
  community (§5). It is fixed when the comment is posted (`editableUntil`). After it only the group's moderators, the home
  community's admins and the system admin edit. `PUT /api/cases/{caseId}/comments/{commentId} {text}` → `200` with the comment; the
  author after the grace time `409 Comment.Locked`; anyone else without the right `403 Authorization.Forbidden`; a comment the caller
  does not see `404 Comment.NotFound`; `400 Comment.TextRequired | Comment.TextLength`; the case not published `409 Case.NotPublished`.
- **Draft, then published (CGRACE1).** A new comment is a **draft** until its grace time is over: **only its author sees it** (not the readers, not
  the moderators, not the community admins, not the system admin: `404 Comment.NotFound` by id, absent from the list, from `commentCount`, from the
  case list's counts, activity and unread marks, from the sync, the live signals, the room view and the `case.json` backup). The author's own
  `CommentDto` carries `isDraft: true` and `publishAt` (the end of the grace time; show "Draft - only you see it until 14:35"); both are `false` / `null`
  on every other comment. The author's only control is **Save** (`POST /api/cases/{id}/comments`, then `PUT` to change it while it is a draft); there is no
  "publish now". At `publishAt` the comment **publishes itself**: it is visible to everybody who may see it, fixed (locked), and a job (every minute)
  creates the notifications (`CaseComment`, recipients and rules as before, checked **at that time**) and completes the author's task (`FinalAssessment`
  / `FollowUp`). The page refreshes the comment when `publishAt` is reached. A draft that is **deleted** (`DELETE`, the author) never notifies and never
  appears, not even as a tombstone. An edit does not move `publishAt`. A community grace time of `0` publishes at once (no draft phase). Comments
  from before this change and imported ones are published. In a **blind** case the author's draft counts as having given an opinion (the others'
  published opinions show to them), and **"Lock my opinion" publishes** the comment at once (it ends the grace time). A published comment reaches the
  other readers by the live signal `comment-posted` (raised at publication) or their next load.
- **Per comment:** `locked` (the author locked it, or the grace time ended), `canEdit`, `editableUntil` (only while the author's grace
  time is what allows the edit; show "you can edit until 14:35"), `canLock` (the author, on a blind case, while not locked), `isDraft` and
  `publishAt` (above). Audited: `CommentEdited`, `OpinionLocked` (ids only).
- **Blind opinions = consensus.** On a case with `blindOpinions: true` an opinion counts only when **locked**. Locked: the author
  clicked **"Lock my opinion"** (`POST /api/cases/{caseId}/comments/{commentId}/lock` → `200` with the comment; already locked `409
  Comment.Locked`; not a blind case `409 Comment.NotAnOpinion`; not the author `403`), or the grace time ended (computed on the
  server's clock; the job only does the notification and the task). The caller sees **their own** comments always, and **another's** only when it is published (locked) **and** the
  caller has a comment of their own in the case (a draft counts, CGRACE1). **No exception** for the sender, moderators, community admins or the system admin.
  Unlocked opinions of others stay hidden for everyone. Imported legacy opinions are old, so locked.
- **What the case answers:** `comments` = what the caller sees, `commentCount` = its length (lists too: the case list's
  `commentCount` is the caller's visible count, so nothing leaks); `commentsHidden` = the caller has no locked opinion yet;
  `hiddenOpinionCount` = the others' locked opinions the caller does not see ("3 opinions are hidden until you give yours"; with an
  own unlocked opinion: "…until you lock yours").
- **Show hidden opinions:** moderators, community admins and the system admin (`canRevealOpinions` when something is hidden):
  `POST /api/cases/{caseId}/hidden-opinions` → `200 { comments }` = their own plus the others' **locked** opinions, for that view
  only; every call writes an audit entry `HiddenOpinionsRevealed` (with the count). Others: `403`; a case not seen `404`; not blind
  `409 Case.NotBlind`.
- **Normal comments** (blind off): visible to everybody once published (after the grace time, above), no lock button.
- **The option (UI P3), per case.** "Blind opinions (consensus): members see the others' opinions only after locking their own." The
  case's own flag decides (as above). The sender sets it in the wizard's first step (`blindOpinions` of the create call); whoever may
  edit the case changes it in Edit (`blindOpinions` of the edit call, under the version check). `can.changeBlindOpinions` is true
  for an editor unless the case's group is `Never` and the case is off (a case that is still on can always be switched off). Switching it **off** is always allowed and reveals all opinions to everyone at
  once. Switching it **on** is refused with `409 Case.BlindOpinionsHaveComments` once the case has any comment (the others have
  seen them), and with `409 Case.BlindOpinionsNotOffered` in a `Never` group (also an explicit `true` in the create call). The audit
  entry `Edited` records the new value (`BlindOpinions: true | false`) next to the field names.
- **The group setting (UI P3, provisional).** `Never`: the switch is not offered (no case of the group has it on). `Optional`:
  offered, new cases start off. `Default`: offered, new cases start on: the create call without `blindOpinions` takes it from the
  group. New groups are `Optional`. Existing and imported cases keep their own flag (the legacy `option_hidecomments`); the
  group's starting value comes from them, by a data migration and in the legacy import: `Default` where strictly more than half of
  the group's cases have the flag, `Optional` where at least one has it, `Never` otherwise.

### 7.11 Person card (a business card only, UI P3.1)

`GET /api/users/{id}/card` -> `200 { userId, name, title, organisation, place, specialisation, canMessage, memberSince }` (`canMessage`: N1a, §7e). A click on a person's name (case sender,
comment authors, a group's moderators, the case list) opens one card. The maintainer: a business card only; no membership or account facts (the
former `groupRole` and `casesSent`, and the `groupId` parameter, are gone). N1b: `memberSince` is a **year** (the legacy registration, else the
account's creation) for "iPath member since <year>"; `name` is the full name, else a user name without `@`, else null: show "iPath user". `title` is
the position line under the name. No labels on the card (mockup 09).

- **Who may ask:** a caller who **shares at least one group** with the person (in it both are an effective member or an assigned
  moderator; being admin of the home community alone does not count), the person themself, and the system admin (for any account). Everyone else gets
  `404 Person.NotFound`, the same answer, status and body for an id that does not exist, a person with no shared group, and an
  account that is banned, disabled or locked by an admin (those have no card for anyone but the system admin). No `403`.
- **Only profile fields:** `name` (first and family name), `title` (the profile's short title), `organisation`, `place` (city, country), `specialisation`; a field the
  person left empty is `null`, and the card omits it. Never the user name, email, phone, address, sign-in or ban data.

### 7.12 Action declaration (UI, built: UI P3)

Every button of a toolbar (case page, group page) comes from one declaration, `ui/src/content/actions.ts`: `{ id, icon, teaserKey,
labelKey, group, priority, primary?, required(context), run(context) }`. `group` is `write`, `view`, `share`, `manage` or `module` (the
order in the toolbar; module actions have a dashed border). `required` reads only what the API says the caller may do (`can`,
`canComment`, `access`): an action the caller may not use is **not rendered**, never greyed. `priority` (1 stays longest) decides what
moves into **⋮ More** when the width runs out: the toolbar measures its real buttons and measures again on every resize. Core
actions today: Comment, Edit, Add images, Publish, Unpublish (case page), New case (group page). Later modules declare theirs the
same way (doc 26); the server checks every call anyway.

## 7b. Questionnaires (built: Q1)

System admins and questionnaire admins only (`Permission.ManageQuestionnaires`): every other caller gets `403 Authorization.Forbidden` before the questionnaire is
looked at, so only they can get `404 Questionnaire.NotFound`. QROLE1: the global role `QuestionnaireAdmin` gives these calls and nothing else (no cases,
communities, groups, users, feedback, event log or settings). A questionnaire admin who is no system admin needs 2FA for **every** call here: `403 Admin.TwoFactorRequired`
(not set up; the profile's Security page sets it up) or `403 Admin.TwoFactorStepUpRequired` (no code yet in this session), the same answers and the same set-up and
verify calls as a system admin's sensitive functions (§7p). Granting and revoking the role is like the Developer role: no code needed from the granting admin. Questionnaires are FHIR R4 `Questionnaire` resources made outside iPath and
uploaded as `.json`. One row per FHIR id; **settings are not versioned**; **only an upload creates a version**.

- **Uploads** are `multipart/form-data` with one file part, capped by `Questionnaires:MaxUploadBytes` (2 MB). The file is checked: valid JSON
  (nesting limit 64), `resourceType` `Questionnaire`, an `id` that follows FHIR's id rule in **lower case**: 1 to 64 characters, letters a-z, digits,
  `-` and `.`, **no underscore** (e.g. `lymphnode-cd`), an `item` array. **All FHIR ids are lower case**: an id in the file or in `fhirId` is
  lower-cased first (A-Z only; a non-ASCII look-alike such as the Kelvin sign is refused, not folded), and the `id` inside the stored JSON is
  rewritten to that form. A file `id` that breaks the rule (an underscore, a space) is accepted on create when a valid `fhirId` override is
  given (the stored `id` becomes the override); without one, and on a new version, it is `400 Questionnaire.FhirIdInvalid`, also with
  `importAnyway`. A repeated property name anywhere in the file is `400 Questionnaire.NotJson`. The item count (all nested items) is computed.
  Text taken from the upload (name from `title`, the `name` parameter or the settings; the multipart file name) is stored without control
  and format characters (bidi overrides, zero-width marks) and cut between text elements; a NUL in a name is `400 Questionnaire.NameInvalid`
  (in a file name the name is dropped). Refusals: `400 Questionnaire.FileRequired | NotJson | NotAQuestionnaire | IdMissing | FhirIdInvalid |
  ItemMissing`, `413 Questionnaire.TooLarge {maxBytes}`.
- **List:** `GET /api/admin/questionnaires?page&pageSize&sort&desc&search&filter` → `{items, page, pageSize, totalCount}` with
  `{id, fhirId, name, usage, alsoUsages, active, versionNumber, modifiedOn, usedBy}` (CTPL1: `alsoUsages` is the list of additional usages; the list shows a "Comment template" chip when it holds `Annotation`). `search` matches name and FHIR id in any case; `filter` is `all`
  (default), `active` or `inactive`; `sort` is `name` (default), `fhirId`, `usage`, `active`, `version` or `updated`. Anything else is
  `400` (`List.UnknownSort | UnknownFilter | InvalidPage`).
- **Detail:** `GET /api/admin/questionnaires/{id}` →
  `{id, fhirId, name, usage, alsoUsages, bodySites, textMode, active, revision, createdOn, modifiedOn, modifiedBy, modifiedByName, currentVersion}`;
  `currentVersion` is `{number, status, itemCount, fileName, uploadedOn, uploadedBy, uploadedByName}`. `usage` is `CaseDescription |
  Annotation | FollowUp | FinalAssessment`; `textMode` is `AnswerList | Template | Summary` with `templates` (see Readable text); `bodySites` are ICD-O
  topography codes (`C77`, `C42.2`), empty = all body sites. The names are the profile's first and family name, falling back to the user name.
- **Create by upload:** `POST /api/admin/questionnaires?fhirId&name&usage` (file part) → `201 {id, fhirId, name, itemCount}`. The id comes
  from the file; `fhirId` overrides it, which is how the admin edits it before the first save, and the `id` inside the stored JSON is
  rewritten to it. `name` defaults to the file's `title` (else the FHIR id), `usage` to `CaseDescription`. The questionnaire starts
  **active** (a valid upload is a new active questionnaire). Errors: `400 Questionnaire.FhirIdInvalid | NameInvalid | NameLength | UnknownUsage`, `409 Questionnaire.FhirIdTaken` (the id exists,
  also when two creates race: offer the file as a new version instead). After this save the FHIR id is read-only; no endpoint changes it.
- **New version:** `POST /api/admin/questionnaires/{id}/versions?importAnyway=false` (file part) → `201 {number, itemCount, idRewritten}`.
  The previous active version is retired and kept; exactly one version is active (a unique index backs this up). A file whose `id` differs
  from the questionnaire's FHIR id (compared in lower case: a difference in case only is no mismatch, and the stored JSON gets the lower-case id) answers `409 Questionnaire.FhirIdMismatch` with `fileId` and `fhirId` extensions; the UI shows the warning
  dialog, and "Import anyway" repeats the call with `importAnyway=true`, which stores the file with the questionnaire's id.
- **Versions:** `GET /api/admin/questionnaires/{id}/versions` → the `currentVersion` shape for every version, newest first.
- **Download:** `GET /api/admin/questionnaires/{id}/download?version=N` (the active version when `version` is left out) → the stored JSON as
  `application/fhir+json`, an attachment named `{fhirId}-v{N}.json`, with `nosniff`, the sandboxing CSP and `no-store`; `404
  Questionnaire.VersionNotFound` for a number that does not exist.
- **Save settings:** `PUT /api/admin/questionnaires/{id}/settings {revision, name, usage, alsoUsages?, bodySites, textMode, templates}` → `200 {name, usage, alsoUsages,
  bodySites, textMode, templates, active, revision}` (`templates` null or left out means no template). All fields are sent (the Settings tab has one Save). `revision` is the `revision` the form was
  loaded with; another one answers `409 Questionnaire.RevisionConflict` (two saves at once: one gets that or `409 Conflict.Concurrency`).
  An upload and the Active switch also change the revision, so reload after them. Never creates a version. Errors: `400
  Questionnaire.NameRequired | NameInvalid | NameLength | UnknownUsage | AlsoUsageInvalid | UnknownTextMode | BodySiteInvalid | TooManyBodySites` (at most 50; codes are
  normalised to upper case, duplicates dropped).
- **Main and additional usages (CTPL1):** `usage` is the questionnaire's **main usage** (where it is listed first and what the wizard does). `alsoUsages` is a set of
  **additional usages** from `Annotation | FollowUp | FinalAssessment` (never `CaseDescription`; the main usage is dropped from it; `null` or left out keeps the stored set;
  `400 Questionnaire.AlsoUsageInvalid` for anything else). The admin checkbox "Also usable as comment template" is the additional usage `Annotation`: the same questionnaire
  can then be linked for `CaseDescription` (case entry) and for `Annotation` (comment form), with one definition and one set of versions. The other two additional usages are
  stored and enforced the same way, but the UI has no control for them yet. A usage the questionnaire stops serving (an additional usage taken away, or the old main usage
  after a change of the main usage) is refused while a community or group still links the questionnaire for it: `409 Questionnaire.UsageInUse` (extensions `usage`,
  `links`: the number of links) for an additional usage, `409 Questionnaire.UsageLinked` for the main usage (as before); remove the links first. Existing rows have an empty set.
- **Readable text (Q2, QPREV1):** `textMode` is `Summary` (QPREV1, the default for a new questionnaire: one line per section, "Section: answer, answer"), `AnswerList` ("question: answer", one line per answered question) or `Template`;
  `templates` is a list of `{language, text}`, one per language, sent and returned with the settings (save settings and detail). The text
  is **plain text with `{linkId}` placeholders and a little Markdown (TPLMD1), never HTML**: stored as written (markup included) and always rendered as text. The marks (see below) are read by iPath's own small renderer; nothing else is. Rules:
  `language` is one of the UI languages `en`, `de`, `fr` (lower case), each at most once (so at most 3 templates); a text is at most 4000
  characters after cleaning; control and format characters are removed line by line (line breaks kept, `\r\n` becomes `\n`, each line
  trimmed), a NUL is refused; an empty text drops that template. When rendering, a line whose placeholders are all empty is dropped, and an empty placeholder takes the text between it and the neighbouring placeholder with it when that text is only spaces and `, ; : ·` (`{sex}, {age}, {side}` with age empty reads `Female, Left`); a label such as `Symptoms: {x}` is not a separator. Placeholders are not checked by the server (the UI warns about
  `{linkId}`s the current version does not have). The template is chosen by the **form's own language** (FHIR `Questionnaire.language` of the version the response is on, primary subtag, case-insensitive: `de-CH` = `de`), not by the reader's language, on the case page and in the new-case mail alike: the template of that language; if the form has a language but no template matches, the only non-blank template when there is exactly one; if the form has no `language`, the template of the reader's language (else the only one when there is exactly one). Otherwise the answer list (or the summary). Blank templates are ignored. Errors: `400
  Questionnaire.UnknownTextMode | TemplateLanguageInvalid | TemplateLanguageTwice | TemplateLength | TemplateInvalid`.
  **Markdown in a template (TPLMD1):** allowed are `**bold**`, `*italic*`, headers `#` / `##` / `###` (drawn as small headings, never a page-level `h1`), bullet lists (a line starting with `- ` or `* `),
  a line break (one per line of the template) and a blank line for a new paragraph. A header or bullet mark counts at the start of a line and needs a space and text after it; `**` / `*` need
  text directly inside and a closing mark on the same line. Everything else (HTML, links, images, tables, code, `####`, an unclosed `**`, `5 * 3`) stays literal text. A template without any mark reads and
  looks exactly as before. **Values are plain text:** the template is read first with the placeholders still in it, then the answers are put in as text, so an answer such as `**x**`, `# y`, `- z` or `<b>` shows as typed, and an answer
  with line breaks stays inside its line. The case page, the wizard's "How it will read" and the admin and community previews draw the marks as `strong`, `em`, `h3`-`h5`, `ul`/`li`, `p`, `br` (own renderer,
  text nodes only, no `v-html`, no Markdown library). **Plain-text readers** (the new-case mail, the title and AI suggestions, any text made from the form) get the same text with the marks removed:
  `**x**` and `*x*` give `x`, `# Title` gives `Title`, a bullet gives `- item`, values untouched; the page's `responseToText.ts` and the server's `ResponseText` do this alike (`test/fixtures/case-text/parity.json`).
  The Summary and the answer list have no Markdown.
  Rows saved before Q2 had `PlainList` (now `AnswerList`) or `CaseDescriptionCompact | CaseDescriptionExpanded` (now `Template`, without a
  template, so the answer list shows); the Q2 migration rewrites them.
  `Summary` is stored as a string like the other two (no migration, no new column); existing questionnaires keep the mode they have, a new one
  starts with `Summary`. The server only keeps the choice: all three texts are made by the UI from the stored response, the same text for the
  group and the sender. A client that does not know `Summary` (an older UI or app) shows the answer list for it. `Questionnaire.UnknownTextMode`
  now says "AnswerList, Template or Summary".
- **Per community (QCOMM1):** a community's admins may give a linked questionnaire their own text mode and templates (same rules); empty is this global setting, field by field. See §7l-2.

  | Write | Who may | Everyone else |
  |---|---|---|
  | `PUT …/{id}/settings` with `textMode` and `templates` | system admins (not locked, not banned) | `403 Authorization.Forbidden`, nothing read or stored |
  | `PUT …/{id}/active`, uploads, create | unchanged (system admins only) | `403` |

  Community admins, moderators, members and anonymous callers may not set the mode or a template; there is no separate endpoint for them.
- **List filter by usage (Q2, CTPL1):** `GET /api/admin/questionnaires?usage=CaseDescription` narrows the list to the questionnaires **offered for** one usage (main or
  additional; any case); another value is `400 Questionnaire.UnknownUsage`.
- **Active switch:** `PUT /api/admin/questionnaires/{id}/active {active}` → the same answer as save settings; `400 Questionnaire.ActiveRequired`.
  Setting what it already is changes nothing.
- **Audited** (`Questionnaire`): `Created {fhirId, name, usage}`, `VersionAdded {number, idRewritten}`, `SettingsChanged {fields}`,
  `ActiveChanged {active}`; never the file's content.
- **Links and "used by" (QL1):** see §7l. **Not built yet:** delete (planned: system admins, only when no response exists), concepts.

## 7c. Membership grid (built: M1)

One membership is **one row with one role**. Groups: `Member`, `Moderator`, `Banned` (+ an independent `consultant` flag). Communities:
`Member`, `Admin`, `Banned`. No row = no membership. `Moderator` and `Admin` imply membership; `Banned` excludes the user from that group or
community. Three group modes (`membershipMode`): `Own` (the group's Member and Moderator rows), `Inherit` (the community's members; only
Moderator rows, which need community membership), `InheritDelta` (community members plus own rows, minus Banned rows; outsiders allowed). A
Banned community row shuts the user out of **every** group of that community, `Own` groups included; the group rows stay and come back when
the ban is lifted (their rows show `bannedInCommunity: true` and no `allowedRoles`). Members, counts, case visibility and writes all go through
one resolver, so a banned user sees nothing and a moderator-only row counts as a member.

**Reads** (POST, the grid's state in the body; the search names people): body `{page, pageSize, sort, desc, search, filter, communityId}`,
answer `{items, page, pageSize, totalCount}` (the group member view adds `membershipMode` and `canAdd`).

| View | Read | Save |
|---|---|---|
| user > Groups | `POST /api/admin/users/{id}/group-memberships/search` (filter `all|member|moderator|banned|consultant`, `communityId` = community filter, sorts `group|community|role|consultant`) | `PUT /api/admin/users/{id}/group-memberships` `{items:[{groupId, role, consultant, banReason}]}` |
| group > Members | `POST /api/groups/{id}/member-rows/search` (sorts `name|organisation|role|consultant`) | `PUT /api/groups/{id}/member-rows` `{items:[{userId, role, consultant, banReason}]}` |
| user > Communities | `POST /api/admin/users/{id}/community-memberships/search` (filter `all|member|admin|banned`) | `PUT /api/admin/users/{id}/community-memberships` `{items:[{communityId, role, banReason}]}` |
| community > Members | `POST /api/communities/{id}/member-rows/search` | `PUT /api/communities/{id}/member-rows` `{items:[{userId, role, banReason}]}` |

- **Row fields.** Every row has `id` (the other side's id), `role`, `banReason` (only while Banned), `allowedRoles`, and for group rows `consultant`,
  `canEditConsultant`, `consultantAvailable` (the user's profile flag "available as consultant"). `allowedRoles` lists the roles **this caller may
  set on this row** (`"None"` = remove); an empty list means read-only. The UI never infers rights: a system admin may do everything, a community
  admin their community's groups and members (not Admin rows, see below), a moderator their group (never a Moderator row, not their own either).
  Member rows show user name, full name and organisation; **email only for a system admin** (null otherwise).
- **Save = changed rows only**, `role` null or `"None"` removes the row, rows not named stay untouched, **all or nothing**: one item the caller may
  not change answers `403 Authorization.Forbidden` and nothing is applied. At most 500 items; a row named twice is `400 Membership.DuplicateItem`.
  Granting or removing Moderator is the home community's admins' and system admins'; granting or removing community Admin (also Admin to or from
  Banned) is the system admin's.
- **Ban.** `role: "Banned"` needs a reason (`banReason`, 1 to 500 characters, control and format characters stripped): `400 Group.BanReasonRequired`,
  `Group.BanReasonLength`, `Community.BanReasonRequired`, `Community.BanReasonLength`. The reason is stored on the row; the audit entry
  (`MemberBanned` / `MemberUnbanned`) records who and when. A Banned row of a community cannot be added to (`409 Community.UserBannedHere`) and cannot apply to join; an admin lifts the ban by setting another role or `None`.
- **Consultant.** Settable on group rows only, only while the user's profile flag is on (`409 Group.ConsultantNotAvailable`; the grid disables the
  box with the hint "not available as consultant (profile)"); setting Banned clears it; on a Banned row it is `400 Group.ConsultantOnBanned`. Store
  and show only.
- **Other refusals.** `409 Group.MembersInherited` (Member or Banned on a pure Inherit group), `409 Group.ModeratorNeedsCommunity`,
  `409 Group.UserBannedInCommunity` (the user is banned from the home community), `400 Group.UnknownRole` / `Community.UnknownRole`,
  `409 Group.UserBanned` etc. for an account that cannot act (to an admin; a moderator gets the one `409 Group.UserCannotAct`), on
  communities `409 Community.UserCannotAct`, `409 Group.MemberThroughCommunity` (see Inherit + delta below). The can-act refusal applies
  only when membership or Moderator/Admin is **granted** (a new row, Banned to Member, to Moderator or Admin); a ban, a removal and
  Moderator/Admin to Member are allowed for any account, and a community write on an account that cannot act never marks it as changed
  by an admin (so it does not pin an imported account awaiting its takeover against the re-import).
- **One rule for every writer** (M1 fourth round; table in the M1 report (project archive), "Rule table"): both group Saves, and on communities both
  Saves, `POST/DELETE .../members`, `PUT .../role` and the application grant answer alike (the single-member group routes are retired, R1b). A **moderator** creates a row (or turns a Banned row into Member) only for a person of the group's
  home community; for anyone else, and for an id with no account, the answer is the same `403 Authorization.Forbidden`. A row of a
  community-banned person is read-only on every route (`409 Group.UserBannedInCommunity`, also for removing it).
- **Inherit + delta.** A person of the community is a member through it, so no route creates a Member row for them: the Saves answer
  `409 Group.MemberThroughCommunity` (also for Banned to Member and Moderator to Member: remove the row instead, `role: "None"`, which also
  ends their moderator role and leaves them a member through the community), and `allowedRoles` never offers `Member` there (an existing
  Member row keeps its Consultant flag editable). Outsiders still get a Member row (admins only).
- **Add autocomplete.** `POST /api/groups/{id}/member-candidates` `{text, allUsers}` (community members by default, `allUsers: true` = every account
  that can act) and `POST /api/communities/{id}/member-candidates` `{text}`: callers who manage that group's members (moderators, home community
  admins, system admins) or that community (admins, system admins) only; **text 3 to 100 characters** (`400 Search.TextLength`), **prefix** match on
  user name, first name, family name or "first family" (never the email), at most **10** results ordered by user name, accounts that can act only,
  rate-limited per caller (`429`). Answer items `{userId, userName, firstName, familyName, organisation, banned, listed}`: `banned` = banned here
  (the UI shows it and refuses the add), `listed` = already has a row, or (Inherit + delta) is a member through the community. No email, ever.
  `POST /api/admin/users/{id}/group-choices` and `.../community-choices` `{text}` give the groups (communities) in the caller's scope whose name
  contains the text (1 to 100 characters, at most 10) with `banned` and `listed` (the same meaning).
- **Single-item community endpoints stay** (community add, remove and set role) and go through the same rule; the old `GET/PUT
  /api/admin/users/{id}/memberships` is gone. **R1b:** the single-item group endpoints (add or remove a member by id or by name, assign or unassign
  a moderator) are retired. What changed for a caller: a person is found by the candidate search (prefix of the user name or full name, never the
  email, an empty list for nobody, an outsider and an account that cannot act alike, rate-limited) and saved by id; the answer is `204` without a
  body; a refused lookup is not audited (there is none to refuse); removing a person who has no row is a no-change `204`; a second add from the
  same load is `409 Membership.Stale`; the Save lifts a group ban when an admin picks the role (Banned to Moderator in one step).
- **User views and existence.** The user pages answer `404 Account.NotFound` for a missing person only to a caller who may search every account
  (system admin, any community admin); a moderator gets the same answer as for a person without rows in their scope.
- **Group member list = every effective member** (decision of 6 Nov). `POST /api/groups/{id}/member-rows/search` returns the group's explicit rows
  and, for Inherit and Inherit + delta groups, every community member who has no row of the group as an **inherited row** (`inherited: true`,
  `role: "Member"`). One source (the resolver), paged, searched and filtered in the database; filter `member` includes inherited rows, filter
  `inherited` shows only them. Inherited rows offer only `Banned` (absent in a pure Inherit group) and `Moderator` (admins) in `allowedRoles`; the
  Save for such a row creates the explicit row and expects the row to be **absent** (`expectedRole` null or "None"). A community-banned member is no
  effective member: listed only through an explicit row, read-only (`bannedInCommunity`). The page answer has `canAdd` and `canSearchAllUsers`.
- **Search all users** (`allUsers: true`) is for system admins and the home community's admins; a moderator gets `403` (decided from the database
  before any search) and adds only people of the group's community. Limit 30 per minute per caller.
- A pending application of a user who has a membership row is not listed in the queue and not shown as pending in `/me` (derived: a banned user, or a
  member after a lifted ban); removing the row makes it pending again.
- `GET /api/groups/{id}` `members` lists the Member and Moderator rows (Own and InheritDelta), `moderators` the effective moderators, `memberCount`
  the effective members.

## 7d. Case forms (built: W1)

The rule table (who reads and writes a case's answers, which version a response may attach to, who sets the General form link and the case template) is in
the W1 report (project archive); the tests are driven from it. Answers are untrusted text: only `LhcForm` and `responseToText` show them.

| Call | Answers |
|---|---|
| `GET /api/cases/{id}/responses` | the case's responses, each with the form of the version it was made on: `questionnaireId`, `questionnaireName`, `versionId`, `versionNumber`, `versionStatus` (a retired version stays readable), `textMode`, `templates`, `questionnaire` (FHIR JSON as text), `response` (JSON as text), `savedOn`. Same readers as the case (a draft: its sender only); 404 otherwise |
| `PUT /api/cases/{id}/responses/{questionnaireId}` `{version, versionId?, response}` | `CaseVersionDto` (the new case version). Editors of the case; `version` is the case version (409 `Case.VersionConflict`); `versionId` null is the active version; 409 `Response.NotTheCaseForm` (not a form matched for the case's body site in the group's links and not the home community's General form, and no response there yet; WIZ3, WIZ4: the rule holds for every group), 409 `Response.VersionNotAllowed` (neither the active version nor the one the response is on), 400 `Response.Invalid` (not an object with `resourceType` "QuestionnaireResponse", over 256 KB, deeper than 32) |
| `GET /api/groups/{id}/general-form` | the home community's General form, active version: `questionnaireId`, `name`, `versionId`, `versionNumber`, `textMode`, `templates`, `questionnaire`; 204 when there is none or its questionnaire is inactive; 404 for a group the caller does not see |
| `GET /api/communities/{id}/general-form` | `{questionnaireId, name, choices: [{id, name}]}`, the choices being the active CaseDescription questionnaires; system admins and admins of the community |
| `PUT /api/communities/{id}/general-form` `{questionnaireId}` | the same answer; null clears; 400 `Community.GeneralFormInvalid` for an unknown, inactive or other-usage questionnaire |
| `PUT /api/groups/{id}/case-template` `{text}` | `{caseTemplate}`; moderators, home-community admins, system admins; plain text, at most 4000 characters (400 `Group.CaseTemplateLength`); blank clears |

`GroupDto` gains `caseTemplate` (null: none) and `hasGeneralForm`. The community's settings live in a JSON column (`Settings`, `{}` by default) next to the group's; the legacy
structure re-import changes its own fields only. A questionnaire's case-type item (linkId `case-type`) is written through to the case's own `caseType` by the wizard, through
the ordinary case edit, when it has an answer (WIZ3: an unanswered item leaves the type chosen on the first page).

## 7e. Notifications and in-app messages (built: N1a, N1b)

The rule table (who reads which notification, who gets which case event, who may message whom, the preference) is in the N1a report (project archive); the tests are
driven from it. Every call acts on the caller's own rows only; another owner's id answers like an unknown one.
**N2:** a case owner who is banned in the case's group or community (the group's home community) gets no case events (`CaseComment`, `CaseNew`) about that case, and their existing ones about their own cases are left out of the list, `unread-count` and the stream's counts until the ban is lifted; messages are not affected, and they can still open their own case (D1).

| Call | Answers |
|---|---|
| `GET /api/notifications?filter=All\|Messages\|Cases&cursor=` | **N1b: a page** `{items, nextCursor}`: at most 50, newest first: `items: [{id, kind (Message, CaseComment, CaseNew), text (a message's plain text; null for a case event), actor (PersonDto: sender, commenter, publisher), caseId, caseTitle, groupId, groupName, createdOn, read}]`. `caseId`, `caseTitle`, `groupId`, `groupName` only while the caller sees the case now (otherwise null, and a case event's `actor` too). `nextCursor`: pass it as `cursor` for the next (older) page ("Load more"); null on the last page; a malformed one answers 400 `Notification.InvalidCursor` |
| `GET /api/notifications/unread-count` | `{total, messages, cases}` (separate counts for the chips); the bell polls this (about every 60 s and on focus, paused while the tab is hidden) as the fallback of the stream |
| `GET /api/notifications/stream` | **N1b: server-sent events** of the caller's own notifications (401 anonymous, 403 cannot act or terms required). `event: count` `{total, messages, cases}` first and after every change; `event: notification` `{id, kind}` per new row (never its text, title or sender: load the list for that); `: ping` comment every 20 s; `event: replaced` when a newer stream of the same account took this one's place (a sixth tab; do not reconnect). The server ends the stream on sign-out at once and within one heartbeat when the account cannot act any more or the session ended. `EventSource` reconnects by itself after a dropped connection (`retry: 5000`). **429** when one account opens more than 10 streams a minute (`RateLimiting:NotificationStream`), **503 `Notification.StreamsFull`** when the server already holds `Notifications:MaxStreams` (default 500) streams across all accounts; a refused `EventSource` stays closed and the bell keeps its 60 s poll. The UI opens **one stream per browser and account**: the tab holding a Web Lock keeps it and passes the events to the other tabs over a `BroadcastChannel` (each tab its own stream only where the browser has neither API) |
| `GET /api/notifications/stream` (LIVE1, more events) | The same stream also carries content-free live events, **ids and kind only**: `event: case-posted` `{groupId, caseId}` (a case was published for the first time), `event: comment-posted` `{groupId, caseId}`, `event: case-visited` `{caseId}` (the caller's own other tab opened a case), `event: counts-reset` `{}` (the caller's read state changed (mark group read) or membership changed, a new group took the caller in with the community's members (LIVE2: a group created with mode `Inherit` or `InheritDelta` raises it for the open streams of its members; a group of its own has none yet), or events were dropped: take the whole snapshot). **UPLOAD2:** `event: case-files-changed` `{groupId, caseId}`: a file or folder was stored in or removed from the case, **by any route** (browser upload, chunked `complete`, upload link, API token, e-mail import, delete). Its recipients are everyone who sees the case (a draft: its owner) and has a stream open, **the actor's own streams included** (the change may come from another program, for example the slide converter on the owner's link; the owner's open case page and wizard upload step refetch the case, debounced). The browser's stream is one per browser (tabs share it), so there is no per-connection exclusion: a page that made the change itself may refetch twice, which is harmless. Never a title, name, text or count. Only the people who see the case in their own lists get `case-posted` and `comment-posted` (decided on the server per recipient, never the author; a comment in a blind case only where it is visible then). After one: refetch `GET /api/groups/{groupId}/counts` (debounced, one request per group), never add or subtract locally; after `case-visited` and `counts-reset` the whole snapshot (`/api/groups`, `/api/cases/counts`, `/api/cases/hidden`); after a reconnect once. Imported rows and unpublish, draft and trash raise nothing. See ADR 0001 |
| `POST /api/notifications/{id}/read` | 204; 404 `Notification.NotFound` for an unknown id or another owner's |
| `POST /api/notifications/read-all?filter=` | 204; the caller's unread rows of that filter |
| `DELETE /api/notifications/{id}` | 204, a hard delete of a message; 409 `Notification.NotAMessage` for a case event; 404 as above |
| `POST /api/users/{id}/messages` `{text, caseId?}` | 204. Rate-limited per sender (429). 400 `Message.TextRequired` / `Message.TextLength` (2000 characters, after removing control and format characters; line breaks kept). 404 `Case.NotFound` when `caseId` is not a case the sender sees, or a draft. **403 `Message.NotAllowed`**, one answer for an unknown person, one who cannot act, one who turned messages off, and oneself (the maintainer: any signed-in user may message anyone who allows messages; no shared group needed) |

Case events: `CaseComment` goes to the case's owner when someone else comments (on the case or one of its documents) and the owner can act, sees the case and
sees the comment now (CGRACE1: a comment notifies **after its grace time**, when it is published, not when it is saved; the recipients are decided then, §7.10) (a hidden blind opinion notifies nobody); `CaseNew` goes to the group's effective members who can act, on the case's **first** publication,
never to the publisher. Never a mail, never an address, never comment or case text in the row.

`PersonDto.userName` (bell actor, case sender, comment author, case list owner) is never a user name that looks like an address (N1b): then the full
name, or null when there is none; show "iPath user".

NAMES1: the same rule holds for every person list a non-admin reads: `GroupDto.moderators` and `members` (X6) and, for a group
**moderator** (not an admin of the community), the group's `member-rows/search` and `member-candidates` and the feedback list of a developer who is not a system
admin: `userName` / `from` may be null, show "iPath user". System admins and the community's admins keep the raw user name in the admin grids.

**Behind nginx** the stream needs its own location (or the API location) with `proxy_buffering off;` (the response also sends `X-Accel-Buffering: no`),
`proxy_http_version 1.1;`, `proxy_set_header Connection "";` and a `proxy_read_timeout` above the 20 s heartbeat (for example 60s). Without
`proxy_buffering off` nginx holds the events back until its buffer fills, and the bell falls back to the 60 s poll in effect. On the
browser side, serve HTTP/2 (`listen 443 ssl; http2 on;`): under HTTP/1.1 a browser opens at most six connections per host, and every open
stream (one per browser and account, see above) holds one of them.

### Notification filters and sources per group (built: NOTIF1)

The rule table (settings and defaults, which event reaches whom, the daily summary) is in the NOTIF1 report (project archive); the tests are driven from it. Every call acts
on the caller's own settings only (no route names another person); cookie sessions only (not marked for devices, refused for API tokens).

| Call | Answers |
|---|---|
| `GET /api/users/me/notification-settings` | `{bodySiteCodes[], profileVersion, emailTaskAlerts, caseTypes[], mailLanguage, emailNewCases, emailUnreadMessages, emailIncludesCaseContent}` (NOTIF4: **`emailIncludesCaseContent`** = "Include the case description in the mail", `true` by default, the profile default of the per-group choice, see the NOTIF4 paragraph below; NOTIF3: **`emailNewCases`** = "E-mail me about new cases in all my groups" and **`emailUnreadMessages`** = "E-mail me when I have unread messages", both `false` by default: e-mail is opt-in, see the NOTIF3 paragraph below; NOTIF2: `caseTypes` is the default case-type filter, empty = every type; `mailLanguage` is `en`, `de`, `fr` or `null` = English, the language of the new-case mail; UIMOB2: the same stored value as the profile's `language`, the account language, which the settings page no longer edits):  the default body-site filter ("my organs"), a list of ICD-O topography codes; empty means no filter. `profileVersion` is the profile's version token. `emailTaskAlerts` (TASKMAIL1): "Email me about tasks", `false` by default: one mail per task bell row of this person (no case details in it) |
| `PUT /api/users/me/notification-settings` `{bodySiteCodes[], emailTaskAlerts, caseTypes[], mailLanguage, emailNewCases, emailUnreadMessages, emailIncludesCaseContent}` | the same shape; replaces the lists (empty clears them), sets the switch and the mail language (`""` back to English; 400 `Notification.MailLanguageInvalid`); case types are trimmed, blanks and duplicates (any case) dropped, at most 20 of at most 50 characters (400 `Notification.CaseTypesInvalid` / `Notification.TooManyCaseTypes`); **a field left out stays as it is** (a body with only `emailTaskAlerts` keeps the list, and the reverse). Not a sensitive function: the setting is the caller's own, no 2FA gate. Codes are cleaned like a case's body site (upper-cased, blanks and duplicates dropped); 400 `Notification.FilterInvalid` (not a topography code) / `Notification.TooManyCodes` (more than 50). The list lives in the profile's JSON, so the call moves the profile's version token: the answer carries the new one, use it for the next `PUT /api/account/profile` instead of reloading |
| `GET /api/users/me/group-subscriptions` | one item per group where the caller is an **effective member** (sorted by community, then group): `{groupId, groupName, communityName, sources: {newCase, commentOnAnyCase, commentOnMyCase, newCaseMail, newCaseContent, commentOnAnyCaseMail, commentOnMyCaseMail}, mailUsesProfile, contentUsesProfile, communityAllowsContent, useProfileFilter, filterCodes, effectiveFilterCodes, dailySummary, isDefault, caseTypes, effectiveCaseTypes, groupCaseTypes}` (NOTIF3: `newCase`, `commentOnAnyCase`, `commentOnMyCase` are the **app (bell) channel**, `newCaseMail` the **e-mail channel** (NOTIF5: `commentOnAnyCaseMail` and `commentOnMyCaseMail` the e-mail channel of the two comment events, the group's own choice only, no profile default: `false` is off); in an answer `newCaseMail` is the value that counts, `mailUsesProfile` says whether it is the profile default (`true`) or this group's own choice (`false`); NOTIF2: `caseTypes` / `effectiveCaseTypes` are the case-type filter as `filterCodes` / `effectiveFilterCodes` are the body-site filter; `groupCaseTypes` is the group's own case-type list, extra choices for the UI). `effectiveFilterCodes` is what decides: the default list when `useProfileFilter`, else `filterCodes`. `isDefault`: nothing was changed for the group. One call serves the overview page |
| `PUT /api/groups/{id}/subscription` `{sources, useProfileFilter, filterCodes, dailySummary, caseTypes, mailUsesProfile, contentUsesProfile}` | the item, as above. 404 `Group.NotFound` for a group the caller is not an effective member of (the same body as for an unknown id; a system admin who is no member too); 400 as for the default filter. Values equal to the defaults store no row (the same as `DELETE`) |
| `DELETE /api/groups/{id}/subscription` | 204, back to the defaults (also when nothing was stored); 404 as above |

**Defaults** (no row, nothing changed): *New case* and *New comment on my case* on, *New comment on any case* off, filter "use my default" with an empty default, no daily summary: a person who
never touches the settings sees what N1a gave them. Titles of the codes for the UI come from `GET /api/value-sets/{id}/titles`.

**Rules.** A case event reaches a person only if its source is on and the case passes the filter, and only after the N1a rules (never the actor, only people who can act and see the case, not
banned, blind comments notify nobody). Filter: no filter passes everything; with a filter, a case **without a body site is not announced**; otherwise the case's code or an ancestor
(`C34.1` below `C34`) must be one of the codes. *New comment on my case* is not filtered (a person is told about replies to their own case whatever their organs). *New comment on any case* also
reaches subscribers who are not the owner, for published cases, once per person (an owner with both comment sources gets one row). A body site set or changed after publication raises nothing
and withdraws nothing. The kinds stay `CaseNew` / `CaseComment`; the live events are unchanged (ids and kind only). A person who leaves a group keeps the stored row, which is ignored
(no events, not listed, `PUT` 404) until they are a member again. Imported members and cases have no rows: defaults.

**NOTIF2: case-type filter and the mail per new case.** The case-type ("method") filter works like the body-site filter (profile default list, a group's own list when `useProfileFilter` is off, empty = all);
with a filter, a case **without a case type is not announced**. It narrows the *New case* event only (the bell row, the daily summary that counts it, and the mail below); comment events are not filtered by it.
It needs no column: the group's own list lives in the same stored list as its body-site codes (case types carry the prefix `type:`), the profile's in its JSON.
The first publication of a case (the moment the bell row is written) also queues **one mail per recipient who has the e-mail source on (NOTIF3: opt-in, see below; no longer "who got the bell row")**, except the case's owner, a person whose *daily summary* for the group is on and who got the bell row (the summary counts that case; a person with the summary on but no bell row for it gets the mail),
a person whose alerts are suspended or who has no address. Subject (NOTIF4, replacing the NOTIF2 format) "New case: <title> · <body region name> (<ICD-O code>) · <material>" in the recipient's mail language ("Neuer Fall: Mamma-PE links · Brust (C50.4) · Histologie"): the title only while the community's `caseTitleInMailSubject` is on (default on),
the body region name = the title of the case's code in the recipient's language, the code = the stored topography code (in the subject with the title on **and** off), material = the name of the
case type: the four built-in types have names in en/de/fr, any other value only if it is in the group's own case-type list. A part the case lacks is left out with its separator (no stray separators, no empty parentheses, a code without a name stands alone); with none, or with the community setting
`caseDetailsInMailSubject` off (the master, title and code included): "New case in <group>". The line stays near 120 characters: **only the title is cut** (with "…", dropped when no useful room is left), never the region name, the code or the material; every part is one line without control characters, built from our own words and these parts only, so a title cannot add a header.
The body holds the group's and the community's name, a link to the case and, under the conditions of the NOTIF4 paragraph below, the case description; **never** the subtitle, accession number, an image, a comment, another person's answer or a person.
The mail is queued in the publication's transaction (sent by the mail worker), not while sending is paused or no sender is set up, and at most 30 of these mails per recipient and hour (the cases over it keep
their bell row). A failing mail step never fails the publication (it is logged by exception type and counts only). The language is the profile's `mailLanguage`, the account language (UIMOB2; English when none; the profile page's Language select shows the language of the page until one is saved); other mails stay English. **System switch:** `GET|PUT /api/admin/settings` carries `mailPerNewCase` (default `true`; left out of a PUT = unchanged): off, no new-case mail is created
at all anywhere, the bell rows stay. A group's case-type list may appear in a subject, so it should hold no patient-related words. `caseTypes` is part of the `PUT /api/groups/{id}/subscription` body like `filterCodes`: a body that
leaves it out clears the group's case types.

**NOTIF4: case content in the new-case mail.** The mail carries the case description when **all three** hold: the community's `caseContentInMails` is on (default on), the person wants it (`sources.newCaseContent` of the group, else the profile's `emailIncludesCaseContent`; default **on**), and the person is, at that moment, an effective member of the group (the rule that lets a person see a published case; the publication's recipients are members already, the mailer checks again). The e-mail itself still goes only to people who opted in to e-mail (NOTIF3), so the content defaults apply to people who want mail.
**What is in the description (exactly):** the case's body site (name and code) and material; for each form of the case with at least one answer, the form's name line and its readable text **as the case page shows it** (the same Template / Summary / answer-list rules, the template chosen by the form's own language and the words around it in the recipient's language, empty and "unanswered" answers left out; built on the server by `ResponseText`, a port of the page's `responseToText` that a shared fixture keeps equal); the sender's free text (an imported HTML description as its plain text), after a "Sender's comment" line when a form came first. **While `caseDetailsInMailSubject` is on** (the subject already names body site and case type) the body starts with the readable text: the body site and material lines are left out, and so is the form's name line when exactly one form shows text (with two or more forms the name lines stay, so the blocks can be told apart); with the switch off the body is as described here. **Not in it:** title and subtitle (the title is the subject's, with its own switch), accession number, owner or any person, images, files, comments, blind opinions, other people's answers. Plain text only, at most 4,000 characters, cut with a marker line; the HTML part writes the same text escaped, line by line, never as markup and never as links. No image or attachment, no "send images" or "comment by reply" link, no reply address: only the one "Open the case" link and the link to the notification settings.
Per-user storage (no column): the profile default `emailIncludesCaseContent` in the profile's JSON, the group's own choice in two more bits of the existing `Sources` integer. In an answer `sources.newCaseContent` is the value that counts and `contentUsesProfile` says whether it is the profile default (`true`) or this group's own choice (`false`); `communityAllowsContent` says whether the group's community lets mails carry the description (the UI disables the switch with a hint when not). **The omitted-field rule of NOTIF3 applies to this pair on its own:** a body without `contentUsesProfile` keeps the stored own choice (a bell-only save from an older client changes nothing here); a body without `sources`, the reset, and `DELETE` follow the profile. A community that switches content off does not delete anyone's choice: it is ignored and counts again when the community switches it on.
New-case mails now include the case description and the title by default; switch it off per community (description also per user in the notification settings).

**NOTIF3: e-mail is opt-in; the app (bell) and the e-mail are two channels with their own settings.** Nobody gets a content mail unless they switched it on; the bell rows stay on by default as before.
Per person and group, each event has a source per channel: the bell keeps `sources.newCase`, `commentOnAnyCase`, `commentOnMyCase` (defaults: new case and comment on my case on); the e-mail channel
has `sources.newCaseMail` (default **off**). A bell row needs the person's bell source for that event, a mail the person's e-mail source: both, either or none. There is no mail for comments (comments never
made a mail), so there is no comment e-mail switch; one is added when such a mail exists. The two filters (body site, case type) are **shared** by both channels (one filter per person and group).
The e-mail channel has a profile default (`emailNewCases`, off) that a group's own choice beats, in both directions. **Inheritance rule, per channel:** `mailUsesProfile` (a body **without it keeps the stored row's own mail choice**, so an older client's bell-only save cannot switch an own "off" back to the profile default; only a person without a row, or a body without `sources`, the reset, follows the profile)
`true` says the group follows the profile default and `sources.newCaseMail` in the request is ignored; with `mailUsesProfile: false` the request's `newCaseMail` is the group's own choice and a row is stored even when it is
`false` (own "off" beats a profile "on"). A row that only changed the bell, a filter or the summary carries no own mail choice (`mailUsesProfile: true`), so it neither turns the mail off nor loses the profile default.
The bell has no profile default (its defaults are fixed; a group's row changes them). Stored without a schema change: the group's own mail choice lives in the existing `Sources` integer (two more bits), the profile
switches in the profile's JSON. **Existing people:** nothing is migrated; a row written before NOTIF3 has no own mail choice, so everybody who got new-case mails by default stops getting them until they switch the
mail on (in "My notification settings", per group or as the profile default). The other content mails: the **daily summary** stays an explicit per-group option (off by default), the **unread-messages digest**
needs `emailUnreadMessages` (off by default; before NOTIF3 it went to everybody with unread messages), the **task mails** need `emailTaskAlerts` (off by default, TASKMAIL1). Account and security mails and the
admin alert mails (new application, new registration) are not content notifications and are unchanged. The system switch `mailPerNewCase` and the hourly cap are unchanged.

**Daily summary** (a mail, in the daily cleanup next to the unread digest): one mail per person with, per group whose summary is on, the number of case events that reached them since the last
summary, the group's and its community's name, and a link to the group. Never a case title, a person's name, a text or a body site. Nothing new, no mail. At most one mail per 20 hours per group window; restart safe.

The preference: `ProfileDto.allowInAppMessages` (default true) and `PUT /api/account/profile` with `allowInAppMessages` (omitted: unchanged). The person card has
`canMessage` (the person can act, allows messages and is not the caller); show "Send message" only then. Render message text as text only (no `v-html`).

## 7f. Feedback (built: FB1)

The rule table (who may send, read, export, delete; the context allow-list; the zip) is in the FB1 report (project archive); the tests are driven from it.

| Call | Answers |
|---|---|
| `POST /api/feedback` `{text, context?}` | 204, for any signed-in account that can act. Rate-limited per user (429, default 10 per 10 minutes). 400 `Feedback.TextRequired` / `Feedback.TextLength` (4000 characters, after removing control and format characters; a NUL is refused) / `Feedback.ContextTooLarge` (raw context over 16 KB) / `Feedback.ContextInvalid` (not an object) |
| `POST /api/admin/feedback/search` `{text?, page, pageSize}` | system admin or developer (403 for everyone else, the sender included): `{items: [{id, createdOn, from (user name), text, exportedOn}], page, pageSize, totalCount}`, newest first. The search text is matched on text and user name; it travels in the body. The context is not in the list |
| `GET /api/admin/feedback/new-count` | system admin or developer: `{count}` of rows not yet exported (the sidebar badge) |
| `POST /api/admin/feedback/export` `{ids}` | system admin or developer: a zip (`application/zip`, `feedback-<date>.zip`). `ids` null: the oldest 500 rows not yet exported; `ids` given: those rows (unknown ids ignored, at most 100). Rows in the zip get their first export date. 404 `Feedback.NothingToExport` when nothing matches. The zip holds one folder per row named by its id (32 hex digits) with `text.md` and `context.json` |
| `POST /api/admin/feedback/delete` `{ids}` | system admin or developer: 204, a hard delete of those rows (unknown ids ignored, at most 100; no ids deletes nothing) |

The context is built in the browser by one allow-list builder (`ui/src/feedback/context.ts`) and rebuilt on the server field by field: `page` (`route`, `path` with ids only),
`version`, `commit`, `browser`, `window`, `time`, `userId` (set by the server from the caller), `failedCalls` (method, path with ids, status; at most 10) and `errors` (message
only, at most 200 characters; at most 10). Unknown fields are dropped. Never case text, titles, comment text, search text, file names or images. Show the text as text only.

## 8. Live updates (later, slice C, for planning)

- One `EventSource` per tab on `GET /api/events/stream`, carrying small hints (`{requestId, kind}`); the UI reloads the data through REST.
- A small REST call tells the server what the tab is viewing.
- No replay: after a reconnect the UI reloads; `resync` means "reload what you show".
- **The app must work fully without the stream.** Show a discreet "live updates paused" state.

## 9. Server setup checklist (VM)

| Setting | Example | Note |
|---|---|---|
| `App__PublicBaseUrl` | `https://ipath.example.org/` | required; startup fails without it |
| Database | Postgres or Sqlite connection string + provider | |
| `Hosting__TrustedProxies` | nginx's address, e.g. `127.0.0.1` | without it, forwarded headers are ignored, and the per-address sign-in limit (D1) counts every user under nginx's address: set it, and let nginx send `X-Forwarded-For` (below) |
| Sign-in limit (D1) | `SignIn__AddressLimit__SlowAfter` 10, `__BlockAfter` 50, `__Window` 00:15:00, `__BlockDuration` 00:15:00, `__Delay` 00:00:01, `__MaxDelay` 00:00:05 | the defaults; a clinic behind one NAT address shares one budget |
| Upload spool (STORE4) | `Files__Spool__Folder` (default `Files__Root/spool`), `Files__Spool__MaxBytes` 20 GB, `Files__Spool__MinFreeBytes` 2 GB | where an upload for a remote profile (Google Drive) waits for its background upload; refused at start if it lies in or contains the cache, the thumbnails or a profile folder; an upload that would cross a limit is refused `503 Storage.WriteFailed` reason `SpoolFull`, a spool already at a limit sends the next upload the direct way; a file leaves the spool only after the profile confirmed it (then it moves into the cache) |
| Whole-file cache (V1a) | `Files__Cache__Folder` (default `Files__Root/cache`), `Files__Cache__DaysAfterLastAccess` 5, `Files__Cache__MaxBytes` 50 GB | only in front of a store that cannot read by range (no such store is configured yet); the upload's copy is kept, every read refreshes it, the daily sweep removes entries not read for the days, the cap removes the least recently used first; `RateLimiting__Files__PermitLimit` (6000 per minute and user) covers downloads, descriptors and tiles |
| Drafts, comments (D1) | `Drafts__TrashAfter` 30.00:00:00, `Comments__GraceTime` 00:15:00 | |
| New and unread window (NEW1) | `Cases__NewWindowDays` 30 | cases entered or published and comments posted within this many days count as new or unread; empty, `0` or negative = 30; not a whole number or above 3650 stops the host |
| **Break glass (D1)** | `dotnet iPath.Api.dll admin unlock\|unban\|reset-password\|reset-2fa <email-or-username> [--by <name>]` on the server | see `docs/first-real-import.md`; no network endpoint |
| SMTP | `smtp.example.org:587` (your provider's submission port; the stack default is a placeholder) | sender address on the domain (SPF/DKIM) |
| Google OAuth | client id + secret | redirect URI **`https://ipath.example.org/api/account/google/signin`** |
| Legacy import | `ConnectionStrings__LegacyIPath` | the user import command and the group import from `/dev`; originals: `LegacyImport__Images__*` (S3), cap and time limit `LegacyImport__Originals__MaxBytes` / `__Timeout` (200 MB, 10 min) |
| Files | `Files__Root`, e.g. `/var/lib/ipath/files` | originals (`blobs/`) and the thumbnail cache (`thumbnails/`); the app's user needs write access; back up `blobs/` |
| Upload quotas (F1) | `Files__MaxConcurrentUploadsPerUser` (3), `Files__MaxStoredBytesPerUser` and `Files__MaxBytesPerUserPerDay` (unlimited unless set) | per user; see §7.9 "Per-user limits on uploads" |
| Upload cap (F1) | `Files__MaxUploadBytes` (default 4294967296 = 4 GB), `Files__MaxImagesPerCase` (500) | the cap applies to one file of any kind; nginx must allow the same size (below) and the disk must hold it: the file is stored under `blobs/` while it streams |
| Takeover window | go-live date + 6 months | |
| **First admin** | `dotnet iPath.Api.dll grant-role <email> Admin [--by <name>]` on the server | bootstrap after the first Google sign-in or import. Self-registration needs an open default community (`PUT /api/admin/settings`), so it is off on a fresh install |

nginx:

```nginx
proxy_set_header X-Forwarded-For   $proxy_add_x_forwarded_for;
proxy_set_header X-Forwarded-Proto $scheme;
proxy_set_header X-Forwarded-Host  $host;
# uploads (F1): files up to Files__MaxUploadBytes (4 GB by default), streamed through to the API
location ~ ^/api/cases/[0-9a-f-]+/images$ {
    client_max_body_size    4100m;          # the cap plus the multipart framing; nginx's default is 1m
    proxy_request_buffering off;            # stream to the API; do not spool 4 GB into nginx's temp folder first
    proxy_http_version      1.1;
    client_body_timeout     600s;           # between two reads of the body, not for the whole upload
    proxy_send_timeout      600s;
    proxy_read_timeout      600s;           # the API answers only after the file is stored and checked
    proxy_pass              ...;            # plus the proxy_set_header lines above
}
# later, for the live stream:
location /api/events/stream { proxy_pass ...; proxy_buffering off; proxy_read_timeout 1h; }
```

Also in nginx: enable HTTP/2 (otherwise browsers allow only 6 connections per site) and set HSTS.

## 7g. Case room (built: CR1)

A room is a live shared view of one presented, Published case. In memory in one process (no database). Rule tables: the CR1 report (project archive).
The room is a share: members (signed in, or guests by a link) read the presented case through the room's own routes and nothing else.

| Route | Who | Answer |
|---|---|---|
| `POST /api/rooms {caseId}` | signed in, sees the Published case | 201 `{roomId, memberId, isOwner}`; 404 `Case.NotFound`; 429 `Room.TooManyRooms`; 503 `Room.Full` |
| `GET /api/rooms/mine` | signed in | the caller's own live rooms |
| `POST /api/rooms/{id}/invite` | owner | 201 `{link, timeoutMinutes}`; the token is in the link's fragment: `/rooms/join#room=<id>&token=<token>` (the UI removes it from the address before anything else, then posts it once) |
| `POST /api/rooms/{id}/join {token}` | signed in or anonymous | 200; a guest gets the cookie `iPath.Room.<id>` (HttpOnly, Secure, SameSite=Strict, path of this room); the owner re-enters without a token; 404 `Room.NotFound` for everything else (unknown, closed, wrong token) |
| `GET /api/rooms/{id}` | member | snapshot `{version, caseId, imageId, viewport, pointer, presentationEnded, ownerPresent, you, participants[] (each with `inAudio`), audioAvailable, audioFull, audioOn}` (no user ids) |
| `GET /api/rooms/{id}/stream` | member | SSE: `snapshot` per change (coalesced), `chat` (ROOMCHAT1), `: ping`, `closed {reason}` (room ended), `left {reason}` (this member's part ended; `replaced` = a newer stream). On 404 do not reconnect |
| `POST /api/rooms/{id}/sync {imageId?, viewport?, pointer?}` | presenter | 204; 403 `Room.NotPresenter`; 400 `Room.InvalidSync`; 429 `Room.RateLimited` (10 a second per member) |
| `POST /api/rooms/{id}/presenter {take:true}` or `{to}` | any participant present in the room, a guest included / presenter | 204. Take: a guest too (D1); a hand-over to a guest is allowed too (POINTER1, the maintainer 13 Nov: everyone in the room may point). A guest who holds the pointer syncs the view like any presenter and still has no switch, invite or close |
| `POST /api/rooms/{id}/case {caseId}` | owner | 204; 403 `Room.NotOwner`; 404 `Case.NotFound` (not Published, not seen, other group) |
| `GET /api/rooms/{id}/cases` | owner | the group's 50 latest Published cases the owner sees |
| `POST /api/rooms/{id}/leave` | member | 204 |
| `POST /api/rooms/{id}/close` | owner | 204; ends the room, invitations, secrets and streams at once; 403 `Room.NotOwner`, 404 uniform (fix round 1) |
| `POST /api/rooms/{id}/audio/join` | member, a guest included | 200 `{peers: [memberId]}` (the members already in the audio: the newcomer offers to those and to nobody else); idempotent; 409 `Room.AudioUnavailable` (no ICE server configured), 409 `Room.AudioOff` (the owner has not switched the voice room on), 409 `Room.NoStream` (the member has no open room stream: audio needs one), 409 `Room.AudioFull` (6 are in); 404 uniform |
| `POST /api/rooms/{id}/audio/leave` | member | 204 (also when not in the audio); allowed while read-only |
| `POST /api/rooms/{id}/audio/credentials` | member | 200 `{iceServers: [{urls[], username, credential}], expiresAt}`: STUN entries as configured (`username`, `credential` null), TURN entries with coturn REST credentials; `expiresAt` null when no TURN is configured (otherwise now plus `CredentialMinutes`); `Cache-Control: no-store`; 409 `Room.AudioUnavailable`, 409 `Room.AudioOff` |
| `POST /api/rooms/{id}/audio/signal {to, kind, data}` | member in the audio, to another member in the audio of the same room | 204; `kind` is `offer`, `answer` or `candidate`, `data` text of at most 16 K characters (an SDP, or a candidate as JSON); 400 `Room.InvalidSignal`; 409 `Room.AudioOff`, 409 `Room.NotInAudio`; 404 `Room.AudioPeerGone` (the receiver is not in the audio); 429 (own rate limit `RateLimiting:RoomSignal`, 1200 a minute). Delivered as `event: signal` `{from, kind, data}` on the receiver's stream |
| `POST /api/rooms/{id}/audio/switch {on}` | owner | 204 (also when it already is so); switches the room's voice room on or off (AUDIO2). Off ends everybody's audio at once (as `audio/leave` for each member); on joins nobody. 403 `Room.NotOwner` (a member or guest who is not the owner), 409 `Room.AudioUnavailable`, 404 uniform; allowed while read-only |
| `POST /api/rooms/{id}/chat {text}` | member with an open room stream, a guest included | 204; the message goes to every open stream of the room as `event: chat` (ROOMCHAT1). 400 `Room.InvalidChat` (empty after cleaning, or more than 1000 characters), 409 `Room.NoStream`, 429 `Room.ChatRateLimited` (more than 5 in 10 seconds per member), 404 uniform; allowed while read-only |
| `GET /api/rooms/{id}/case-view` | member | `{caseId, title, images[], comments}`; `comments` is null for a blind case (no count) |
| `GET /api/rooms/{id}/media/images/{imageId}` (+ `/thumbnails/{size}`), `/media/files/{fileId}/dzi`, `/dzi_files/{level}/{tile}` | member | files of the presented case only; `Cache-Control: private, no-cache` |

The pointer (POINTER2, as in iPath.NET): an arrow set on the slide, not a mouse follower. `pointer {x, y, visible}` is in viewport units of the image; `visible` true shows
the arrow for everyone, false hides it. The presenter's toolbar toggle sets it at the centre of the view, the presenter drags it (the UI sends at most every 100 ms plus one on drop),
Escape or the toggle send `visible:false`. The server keeps it in the room state (a late joiner sees it; it stays when the pointer passes to another presenter) and clears it on a
case switch; the UI sends `visible:false` together with an image change. No contract change: same `sync` body and limits.

Settings (`Rooms:*`): `InactivityMinutes` (30), `Heartbeat` (20 s), `MemberGrace` (60 s), `MaxRooms` (50), `MaxRoomsPerUser` (2), `MaxMembers` (12), `MaxGuests` (8),
`MaxInvites` (5), `MaxStreamsPerMember` (3), `MaxStreams` (300), `SyncPerSecond` (10), `SyncBurst` (20). Behind nginx the stream needs the same
`proxy_buffering off` as the notification stream (section 7e).

**Audio (AUDIO1, ADR 0005).** One shared audio conversation for the members of a live room, WebRTC between the browsers (audio only, a full mesh of at most 6; no recording, no mute, no video); the
server keeps who is in, hands out ICE servers and passes the signalling messages, and never sees the audio. The stream has one more event, `event: signal` `{from, kind, data}`, written in order and
never merged with snapshots; it goes to the member's newest open stream. A member's audio also ends when their last stream ends, and `audio/join` needs an open stream. Settings: `Rooms:Audio:IceServers` (a list; each entry `Urls`
(a list, or one comma-separated value in an environment variable) and, for a coturn of your own, `Secret`; STUN-only entries need none), `CredentialMinutes` (60), `MaxMembers` (6). **No entry (the default) = no audio**
(`audioAvailable` false, no button). A STUN-only list is enough to show the button; TURN adds a relay for networks that block direct connections. Public STUN shows the participants' IP addresses to its provider.
**Voice-room switch (AUDIO2).** A room opens with the voice room **off** (`audioOn` false); only the owner switches it (`audio/switch`). While it is off, `audio/join`, `audio/credentials` and `audio/signal` answer 409 `Room.AudioOff`; switching it off ends everybody's audio (each page sees `audioOn` false and its own `inAudio` false in the next snapshot and lets its microphone go). The flag lives only in the room in memory. `audioOn` is false whenever `audioAvailable` is false.

**Room chat (ROOMCHAT1, ADR 0006).** **Not saved:** the room keeps its last 200 messages in memory; they are gone when the room ends. Any member with an open stream may write (participants and guests).
The server cleans the text (line breaks kept as `\n`, more than two in a row become two; other control characters, bidi controls U+202A–202E and U+2066–2069, U+200B, U+FEFF, U+2028 and U+2029 removed; trimmed) and then checks it: not empty, at most 1000 characters; at most 5 messages per member in 10 seconds.
Each message is an `event: chat` `{id, memberId, name, guestNo, text, sentAt, replay}` on every open stream of the room, the sender's own included (the sender is the caller's member; `name`/`guestNo` as in
`participants`). A new stream writes its snapshot and then the room's kept messages, so a late joiner or a reload sees them, with `replay: true` (they were in the room before that stream opened; messages sent while it is open have `replay: false`); keep each message once by `id`. The web UI does not count replayed messages as unread on its first stream, but does after a reconnect (messages missed while away). Show the text as plain text (no HTML,
no clickable links). The text is never logged.

## 7h. Comment types and comment delete (built: K1a)

Rule tables: the K1a report (project archive) (P: write rights, S: settings, D: delete, E: edit and counts).

- **Types.** `Comment.Type`: `Note` (on an image only), `Comment`, `FinalAssessment`, `FollowUp` (on the case). `POST /api/cases/{id}/comments {text, documentId?, type?}`:
  a missing `type` is `Comment` on the case and `Note` on a document. Order of the checks: sign-in and account state, case visible (404), published
  (409 `Case.NotPublished`), document of the case (404), unknown type `400 Comment.UnknownType`, a type that does not fit the placement `400
  Comment.TypeNotAllowedHere`, not entitled `403`, not switched on `409 Comment.TypeNotActive` (admins included), then the text (400).
- **Who writes what.** Note and Comment: whoever may comment. FinalAssessment: the group's moderators, members whose **own group membership row** has
  `Consultant` and whose profile opt-in `IsConsultant` is on, home-community admins, system admins. FollowUp: the case sender (still an effective member),
  home-community admins, system admins. The type of a comment never changes by an edit; an edit or delete never re-checks the type rights.
- **What the case answers.** `GET /api/cases/{id}`: every comment has `type` (null for a removed one), `removed`, `removedBy` (`Author` | `Manager`),
  `canDelete`; `writableCommentTypes`: the case-level types the caller may write that are on for the group (empty when the case is not published); the
  UI shows a select when there are two or more. `commentCount` does not count removed comments (nor do `newComments`, unread and list activity).
- **Settings.** `PUT /api/groups/{id}/comment-types/{type} {active: true|false|null}` (group moderators, home-community admins, system admins; 404 for a group
  the caller does not see, then 403) and `PUT /api/communities/{id}/comment-types/{type} {active}` (community admins, system admins; 403 before the lookup);
  `type` is `Comment`, `FinalAssessment` or `FollowUp` (`Note`: 400). Defaults: Comment on, the other two off; the group value wins, then the community's.
  `GET /api/groups/{id}` has `commentTypes: [{type, own, effective}]`. Every writer bumps the aggregate's `Version`. Audited: `CommentTypeChanged`.
- **Delete.** `DELETE /api/cases/{id}/comments/{commentId}` → `200` with the tombstone. Moderators, community admins and system admins any time; an author
  only before their own lock (`409 Comment.Locked` after); others `403`; a hidden or invisible comment `404 Comment.NotFound`; case not published `409
  Case.NotPublished`; already removed `409 Comment.Removed` (edit and lock of a tombstone too). The text is emptied in the database; the comment stays in
  the thread (`removed: true`, `text: ""`, no type). Audited as `CommentRemoved` (comment id, who removed it: Author or Manager; no text). No notification.
  An imported comment also gets a `LegacyRemoval` of kind Comment, so a re-import never brings it back.

  A tombstone keeps the original postedOn (not the removal time) and the author id; the UI shows neither. Blind cases: an opinion its author removed before the lock never unlocks the others; a manager removal of a locked opinion keeps its author bonus. An empty writableCommentTypes on a published case means no type may be written by the caller there (the UI shows no box).


## 7i. Coding of comments (built: K1b; value sets corrected in K1c)

Rule tables: the K1b report (project archive) (P: post, S: settings, E: edit and delete, F: calculated forms), corrected by the K1c report (project archive) (V: value-set reads, S: settings, P and E: the write rule).

- **Value sets (K1c).** The server loads the ICD-O FHIR ValueSets and CodeSystems at startup from `ValueSets:Folder` (configuration only; `<folder>/ValueSet/*.json` and `<folder>/CodeSystem/*.json`; outside the
  repo, WHO licence). Without the folder the app starts, logs one warning and answers as below with an empty list. A value set is named by its file name without a language suffix (`icdo-morpho`, `icdo-topo`,
  `icdo-topo-bones`, `icdo-morpho-4`, `icdo-4-topo`); `icdo-morpho` and `icdo-morpho-de` are one set with a title per language. Defaults: `icdo-morpho`, `icdo-topo`.
  - `GET /api/value-sets?lang=de` -> `[{id, kind: "morphology"|"topography", title, languages[], codeCount}]` (title in `lang`, else English; `codeCount` added in VS1). Any signed-in user; rate-limited per user (`RateLimiting:ValueSets`).
  - `GET /api/admin/value-sets` (VS1; system admins and developers, else 403) -> `{setting: "ValueSets:Folder", folderName}`: the configured folder's last path segment only, never the full path (`null`: not set). The Administration > System > Value sets tab shows it when the list is empty. Rule table row `value-sets.folder`.
  - `GET /api/value-sets/{id}/codes?q=&parent=&lang=&skip=&take=` -> `{items: [{code, title, pickable, hasChildren, path[]}], total}`. `q` (at most 64 characters) searches the code prefix and the title at
    every level (`path` holds the titles above a topography hit); without `q`, `parent` absent lists the roots (a morphology set is flat: all its codes) and `parent=C92` the children. `take` at most 50 (default 25).
    Unknown set 404 `ValueSet.NotFound`; out-of-range query 400. A heading of the tree (a range such as `C91-C93`) has `pickable: false`.
  - `GET /api/value-sets/{id}/titles?codes=a,b&lang=` -> `{code: title}` for the codes the set holds (at most 50).
- **Settings.** `PUT /api/groups/{id}/settings` takes `morphologyField: {Comment|FinalAssessment|FollowUp: "inherit"|"on"|"off"}` (a type left out is untouched), `morphologyValueSet` and
  `topographyValueSet` (`null`/absent: untouched; `""`: back to inherit; else an id the catalog holds, of that kind: `400 ValueSet.Unknown`, only a changed id is checked). `PUT /api/communities/{id}` takes the same three
  (`""` there means the system default). A refused field refuses the whole request; every change bumps the version (S1). Reads: `GroupDto` and the settings answer carry per type `ownMorphology` (bool or null) and
  `effectiveMorphology` (bool) and `valueSets: {morphology, topography, effectiveMorphology, effectiveTopography}`; `CommunityDto` the same (`commentTypes[].type` as text). The old K1b `morphology` lists are gone;
  an old stored row loads (the lists are ignored and dropped on the next save). Effective: group's own, else the community's, else the default (off for the toggle). A Note has none.
- **Code on a comment.** `POST .../comments {..., morphologyCode?}`: allowed when the type's morphology field is on, the code is well formed (`dddd/b` or `ddddd/b`, optional letter, `b` one of 0 1 2 3 6 9:
  `400 Comment.MorphologyInvalid`) and, when the effective morphology value set is loaded, a member of it; otherwise `400 Comment.MorphologyNotAllowed` (also on a Note). When the effective set is not loaded
  (no folder, or its file is gone) only the pattern is checked. A blank code is no code. `PUT .../comments/{id} {text, morphologyCode?, response?}`: `morphologyCode` absent leaves it, `""` clears it, a code sets it
  (an unchanged code stays valid when the set or the switch has changed since); the edit rights are the ones of the text. `CommentDto.morphologyCode` (null on a tombstone and for every imported comment).
  `CaseDto.commentMorphology` lists the writable types whose field is on; `CaseDto.valueSets` the sets that count for the case's group (the body site picker uses `effectiveTopography`).
- **Forms.** `GET /api/cases/{id}/comment-forms?type=Comment|FinalAssessment|FollowUp` -> `{site, matchedAt, forms[]}` as the group's forms: the active questionnaires offered for the usage
  (main or additional, CTPL1; Comment: Annotation) that name the case's body site, nearest ICD-O level first, admin order; none: free text. `POST .../comments {..., form?: {questionnaireId, versionId?, response}}`
  attaches answers (the response is the QuestionnaireResponse JSON as text, 256 KB, untrusted): `409 Response.NotTheCommentForm`, `409 Response.VersionNotAllowed` (only the active version),
  `400 Response.Invalid`; with a form the text may be empty (`400 Comment.TextRequired` otherwise). An edit may replace the answers (`response`, same questionnaire and version); it cannot add or remove a form.
  `CommentDto.form` = `{questionnaireId, versionId, response}`; the forms themselves are in `CaseDto.commentForms` and `RevealedOpinionsDto.commentForms` (once per version:
  `{versionId, questionnaireId, name, versionNumber, textMode, templates, questionnaire}`). Draw the answers with `responseToText` / `CaseFormText`, never as HTML.
  **A case-description form as a comment (CTPL1):** a questionnaire whose main usage is `CaseDescription` and whose additional usages hold `Annotation` is a comment form like any other.
  The comment endpoint is the same for a person and a bot, and the answers are stored and checked as for every comment form (the active version, 32 KB). A comment changes the
  comment only: the `case-type` item is written through to the case's `caseType` by the **wizard** (§7d), never by a comment; the server's comment write touches no field of the case.
  The composer shows the form only on wide layouts (the phone writes free text).
- A delete removes the code and the answers with the text. Hidden blind opinions carry neither in any answer; the audit names the edited field (`Text`, `Morphology`, `Answers`), never its content.

## 7i. System page, read-only mode and version tokens (built: S1)

Rule tables: the S1 report (project archive) (V: version tokens, S: system settings, R: read-only, Q: retention, E: event log, P: Server page, C: community).

- **One atomic settings request per aggregate (X12).** Every settings save carries the version the page was loaded with; a stale one is
  `409 Conflict.Concurrency` and changes nothing; a missing one is `400 Settings.VersionRequired`. Any refused field refuses the whole request
  (nothing is saved, nothing audited). The answer carries the new version; use it for the next save.
  - **Group:** `PUT /api/groups/{id}/settings {version, name?, description?, blindOpinions?, caseTemplate?, caseTypes?, commentTypes?}`
    (`commentTypes`: `{Comment|FinalAssessment|FollowUp: "inherit"|"on"|"off"}`; a field that is left out is not touched) → `200 {version, name,
    description, blindOpinions, caseTemplate, caseTypes, commentTypes}`. `GET /api/groups/{id}` has `version`. Same people as every group
    setting. The per-field group PUTs (name, description, blind-opinions, case-template, case-types, comment-types) stay for tests and
    scripts and take no token; the panel does not use them. WIZ4: the group setting "Case wizard (Simple / Forms)" and its `PUT .../wizard-kind` are gone (one wizard for every group); `wizardKind` is no longer in the group answers, and a client that still sends it to the settings save is not refused (the property is ignored).
  - **Community:** `PUT /api/communities/{id}` takes `version` and, next to the old fields, `commentGraceMinutes` (0 to 10,080; null = the system
    default) and `storageProfile` (a configured profile id; null = the server default); every field present (a missing one is a 400). Slug, grace time
    and storage profile are the system admin's: a community admin who sends a different value gets `403`. `GET /api/communities/{id}` has `version`,
    `commentGraceMinutes`, `storageProfile` and `storageProfiles` (the configured ids; empty unless the caller may edit). Errors:
    `400 Community.StorageProfileUnknown | Community.InvalidCommentGrace`. New uploads of the community's cases go to its storage profile;
    existing files stay where they are. The `general-form` and `comment-types` PUTs and the system admin's `comment-grace-time` PUT stay; each moves the version.
  - **Profile:** `PUT /api/account/profile` and `PUT /api/users/{id}/profile` take `version`, the `ProfileDto.version` of the read (a timestamp token
    on the existing `ModifiedOn` column, as a string; `"0"` before the first save). Stale: `409 Conflict.Concurrency`.
  - **System settings:** `GET /api/admin/settings` and `PUT /api/admin/settings` (system admins) are one object:
    `{defaultCommunityId, contactAddress, draftRetentionDays (1..3650, 30), eventLogRetentionDays (1..3650, 365), readOnly, readOnlyMessage, activeLanguages
    (null = all; English always in), adminSetsImportedPasswords (PWSET1, default false), version, and since AI1a caseAssistEnabled, caseAssistModel, allowExternalAi (section 7t; optional in the PUT), and since REG1 openSignUp (default false; optional in the PUT: left out keeps the stored value), and since ERRLOG1 errorLogRetentionDays (7..365, 30; optional in the PUT: left out keeps the stored value; `400 Settings.ErrorLogRetention`), and since SIGNIN1 recordSignInAddress (default false; optional in the PUT: left out keeps the stored value; see the event log below)}`; the PUT takes every other field. Errors `400 Settings.ContactAddress | DraftRetention | EventLogRetention |
    ReadOnlyMessage | Languages | AdminSetsImportedPasswordsRequired`, `404 Community.NotFound`. Audited `SettingsChanged` with the field names only.
- **Status (anonymous):** `GET /api/system/status` → `{readOnly, readOnlyMessage, activeLanguages, contactAddress, uiBuild, version, commit, builtOn}` for the band, the language switcher, the Help page and the About page's build line (VERSION2: `version`, `commit` and `builtOn` are the server's build, the same as `GET /api/version`); nothing else. `uiBuild` (UPD1) is the id of the UI build the server serves (the content of `build-id.txt` in wwwroot, written by the UI build; null when no built UI is served, as behind the dev server). The page keeps the id it was built with; when the two differ, the server was updated since the page was loaded, and a thin bar offers a reload. The UI already asks this call every minute, so the hint needs no extra request. A failed load of a page part (the old file names are gone) reloads the page once; a second failure within a minute shows "The application was updated. Reload this page." instead.
- **Read-only mode:** while on, every write (not GET, HEAD, OPTIONS) under `/api` answers `503` ProblemDetails `System.ReadOnly` (`detail` = the message) before
  the endpoint runs, except for system admins and the sign-in routes (login, logout, legacy password). The CLI and background work are not blocked.
- **Retention:** one daily cleanup purges trashed drafts older than `draftRetentionDays` (audited `Purged`) and one deletes audit rows older than `eventLogRetentionDays`.
- **Event log** (system admins and developers): `POST /api/admin/events/search {search?, objectType?, from?, to?, page, pageSize (≤100)}` →
  `{items: [{id, occurredOn, objectType, objectId, action, by, bySystem, signIn?}], page, pageSize, totalCount}`, newest first; `POST /api/admin/events/counts
  {search?, from?, to?}` → `{all, byObjectType}`. No payload, except on a sign-in row (below).
- **Sign-ins in the event log** (SIGNIN1): rows with `objectType` `SignIn` (the UI chip "Sign-ins"; `objectId` and `by` are the account), actions `SignedIn` and `SignInFailed`,
  in the same table, swept with the same retention. Read by whoever reads the event log, nobody else. `signIn` is only on those rows:
  `{method, reason, address, capped}`. **The stored fields are exactly these** (inside the entry's existing json payload; no column):
  `SignedIn`: `Method` (`Password`, `LegacyPassword`, `PasswordChangeProof`, `Google`, `Oidc`, `DevicePairing`; no second-factor flag: there is no second step at
  sign-in, see `docs/design/admin-2fa.md`), `Address` (only while the setting below is on); `SignInFailed`: `Reason` (`WrongPassword`, `LockedOut` (the automatic lockout after
  wrong passwords), `LockedByAdmin`, `NotConfirmed`, `Banned`, `Disabled`, `TwoFactor`, `Refused`), `Address` (as above), `Capped` (only on the last row the cap allows). Plus the entry's own `occurredOn`, `userId` (the account) and `objectId` (the account).
  Never stored: a user agent, anything typed (an identifier, a password, a code), anything about an unknown account.
  **When an entry is written:** `SignedIn` when a cookie is about to be issued (password, the legacy password, the step with the proof after "password change required", Google, OpenID
  Connect) and when a device token is issued by pairing (`DevicePairing`). `SignInFailed` only for an account that exists: a wrong or empty password, a locked account (automatic lockout or an admin's lock), a banned,
  disabled or unconfirmed one (also through Google or OpenID Connect), and a wrong code at `POST /api/account/two-factor/verify`. An unknown identifier, a sign-in that must change its
  password first, a request with a device or API token, a refresh of the cookie, an upload link and a room guest write nothing. A burst is capped at 5 `SignInFailed` rows per account per
  minute; the fifth carries `Capped: true` and the failures after it, within the minute, are not listed (the audit table stays append-only; the per-address limit still counts them).
  **The network address** is recorded only while the system setting `recordSignInAddress` is on (Administration > System > Settings, "Record the network address of sign-ins"; default
  off; switching it **on** needs a verified admin session like `allowExternalAi` (`403 Admin.TwoFactorRequired | Admin.TwoFactorStepUpRequired`), off is free). It is the address `SignInAddress.Key` gives for the request: the remote end as ASP.NET sees it, a forwarded address only from the trusted
  proxies (`Hosting:TrustedProxies`, `Hosting:TrustedNetworks`), an IPv4-mapped IPv6 address as IPv4, any other IPv6 address as its /64 prefix. It is personal data, kept for the
  event-log retention; entries written while the setting was on keep it after the setting goes off, and age out with the retention.
- **Server page** (developers only): `GET /api/admin/server` → `{version, maxUploadBytes, paths: [{name, path, exists}], storageProfiles, defaultStorageProfile,
  config: [{key, value, secret, isSet}]}`; `config` is a fixed list of keys, a secret shows only the mask and whether it is set.

## 7j. Email sending (built: E1)

Rule tables: the E1 report (project archive) (M: outgoing settings and the secret, P: pause, L: log, B: bounce suspension, D: digest, K: blind, T: test mail). **System
admins only**, everything under `/api/admin/mail`.

- `GET /api/admin/mail/settings` → `{host, port, security (Auto|None|StartTls|Tls), userName, fromAddress, fromName, replyTo, passwordSet, passwordSetOn,
  passwordUnreadable, source (None|Settings|Configuration), sendingPaused, sendingPausedOn, sendingPausedBy, version}`. **The password is never returned**, nor
  anything derived from it. `PUT` (one full replacement; every field present, null = empty) takes `version` (the token of `/api/admin/settings`) and `password`
  (absent or null keeps the stored one, a text replaces it) or `clearPassword: true`; both together `400 Mail.PasswordBoth`. Host, sender and user all empty: the
  server's own `Mail:*` configuration is used. Errors `400 Mail.Host | Port | Security | FromAddress | ReplyTo | UserName | FromName | Password`, `409
  Conflict.Concurrency`. `passwordUnreadable`: the key ring that protected the password is gone; enter it again.
- `POST /api/admin/mail/pause` and `/resume` → `204` (idempotent; both move the settings version). `POST /api/admin/mail/send-now` → `{queued}`; `409 Mail.Paused` while paused.
- `GET /api/admin/mail/status` → `{source, paused, pausedOn, pausedBy, lastSentOn, queued, failedToday, suspendedAlerts}`.
- `POST /api/admin/mail/log/search {search?, state? (Queued|Sent|Failed), from?, to?, page, pageSize (<=100)}` → paged `{id, createdOn, finishedOn, type (Account|Admin alert|Notification), recipient, userId, userName, state, attempts, details}`;
  `POST /api/admin/mail/log/counts {search?, from?, to?}` → `{all, queued, sent, failed}`. Never a mail's text.
- `GET /api/admin/mail/suspended` → `[{userId, userName, address, since}]`; `POST /api/admin/mail/suspended/{userId}/restore` → `204` (`404` for an unknown user).
- `POST /api/admin/mail/test {message?}` → `{sentTo, milliseconds}`: a test mail to the caller's own address, sent directly (works while paused); the request names no recipient.
  `409 Mail.NotConfigured`; `503 Mail.TestFailed` (the SMTP status or the exception type only).

## 7k. Content: news, front page, pages, terms (built: CT1)

Rule table and tests: the CT1 report (project archive) (D, M, V, W, P). Texts are **Markdown, stored as typed**; the server renders nothing. The browser has ONE
renderer (`ui/src/content/sanitize.ts`, `renderMarkdown`, shown only by `MarkdownView.vue`): raw HTML off, no images, tag allow-list, links `http(s)`,
`mailto:` and relative only, other-origin links open in a new tab with `rel="noopener noreferrer"`.

- `GET /api/news?page&pageSize` (anonymous, 1 to 50, default 10) → `{items, page, pageSize, totalCount}`, `items`: `{id, title, body, publishedOn, pinned,
  audience (Public|SignedIn), communityId, communityName, version, authorName (always null here)}`; pinned first, then newest. **The server filters by who asks**:
  anonymous (and an account that cannot act): public news without a community; signed in: all news without a community plus those of the communities the caller
  is an effective member of; system admin: all. `totalCount` counts only what the caller may see. `GET /api/news/{id}` → one item, or `404 News.NotFound` (the
  same for hidden and missing).
- `GET /api/pages/{name}` (anonymous) → `{id, name, title, body, version, modifiedOn}` or `404 Page.NotFound` (missing and invalid names alike). The front page is the
  page named `front` (title = headline). No row: the UI shows its shipped texts.
- System admins only (403 for everyone else, before any lookup): `GET /api/admin/news?page&pageSize&sort(title|date)&desc&search&filter(all|pinned|public|signedIn|community)`
  (adds `authorName`), `GET /api/admin/news/counts?search`, `POST /api/admin/news {title, body, audience, communityId, pinned}` → `201`, `PUT /api/admin/news/{id}`
  (the same plus `version`; pin and unpin are this request), `DELETE /api/admin/news/{id}` → `204`; `GET /api/admin/pages` (all pages with their text),
  `POST /api/admin/pages {name, title, body}` → `201`, `PUT /api/admin/pages/{name} {version, title, body}` (`front` is created by its first save with version
  `"0"`), `DELETE /api/admin/pages/{name}` → `204`. Errors: `400 News.TitleRequired | TitleInvalid | TitleLength | BodyRequired | BodyInvalid | TextLength |
  AudienceUnknown | CommunityNeedsSignedIn`, `400 Page.NameInvalid | Reserved | TitleRequired | TitleInvalid | TitleLength | BodyRequired | BodyInvalid | TextLength`,
  `404 News.NotFound | Page.NotFound | Community.NotFound`, `409 Page.NameTaken`, `409 Conflict.Concurrency`, `400 Settings.VersionRequired`.
- Terms: unchanged endpoints; `GET /api/terms` (and the community list) now returns `acceptedBy` per version.

## 7l. Questionnaire links of communities and groups (built: QL1)

Questionnaires stay global; **links** say which of them a community and its groups offer, per usage (`CaseDescription`, `Annotation`, `FollowUp`,
`FinalAssessment`, enums by name; a link is valid for a questionnaire's main usage **or one of its additional usages**, CTPL1). Two real tables, `CommunityQuestionnaireLink` and `GroupQuestionnaireLink`: `{id, ownerId, questionnaireId,
usage, priority}` (the community's also `bodySiteFilter?`), unique on `(owner, questionnaire, usage)`, index on `(owner, usage)`.
The questionnaire row is never deleted while linked (`Restrict`; there is no delete command anyway). Rule table and tests: the QL1 report (project archive).

**The rule: override, not merge.** For one usage a group **with own links** uses only those; a group **without own links for that usage** inherits the
community's links for that usage. Per usage, so a group can override Annotation and inherit the rest. `EffectiveLinks(group, usage)` is the one
function every consumer uses (`GET /api/groups/{id}/forms`, `GET /api/cases/{id}/comment-forms`, the case response write, the comment write).
A community or group **with no links at all offers nothing** (one constant, `QuestionnaireLinkResolver.NoLinksOffersEverything`, flips it to the earlier
"every active questionnaire" behaviour). Offers are ordered by link `priority` (the list index), then the questionnaire's `SortOrder`, then name. A linked
questionnaire that is inactive stays linked and is not offered. Input always uses the **active version** (QL2, R41: the per-link version was removed; an existing response on an older version stays editable and displayable).
The W2 rules still apply inside the linked set: the nearest ICD-O level (C77.3, then C77) that names a linked
questionnaire wins; a questionnaire without body sites is not matched. The community's **General form** (W1) is a different slot (accepted for a response in every group, WIZ4; `GET /api/groups/{id}/forms` offers it, with `matchedAt` null, when no body-site form matches or there is no site) and is otherwise unchanged.

**Body site filter** (community links only, optional list of topography codes): it narrows the questionnaire's own `bodySites`. A link whose filter names
neither the case's code nor its three-character parent is dropped, then the questionnaire's sites decide as before (no or empty filter: no narrowing). A group
that overrides a usage has no filters, so it leaves the community's filters behind.

- `GET /api/communities/{id}/questionnaire-links` and `GET /api/groups/{id}/questionnaire-links` →
  `{ version, usages: [ { usage, links: [ { questionnaireId, name, active, currentVersion, bodySites, bodySiteFilter } ], inherits, inheritedLinks, choices } ] }`
  with all four usages. `links` are the owner's own, in priority order. `inherits` and `inheritedLinks` are set for a **group** only: `inherits` is true while the group has
  no links of its own for the usage, `inheritedLinks` are the community's (read only); both are `null` on a community. `choices` are the active questionnaires offered for the usage (main or additional)
  (`{id, name, currentVersion, bodySites}`), so the page needs no call to the admin list. `version` is the owner's settings version (the same counter as the other
  settings of that community or group).
- `PUT` on each: `{ version, usage, links: [ { questionnaireId, bodySiteFilter? } ] }` replaces the links of **one usage** in one call; the list order is the
  priority. Answers `200` with the same shape as the `GET` (the new `version` included). An empty list on a group goes back to inherited; on a community it leaves no links for
  the usage. `bodySiteFilter` is read for communities only. Order of checks: access (403 or 404), `version` (`400 Settings.VersionRequired`, `409 Conflict.Concurrency` when
  stale), then the list, which is checked completely before the first change.
  Errors: `400 QuestionnaireLink.UnknownUsage | TooManyLinks (50 per usage) | Duplicate | QuestionnaireNotFound | UsageMismatch (the link's usage must be the questionnaire's main usage or one of its additional usages) |
  BodySiteInvalid`, `409 QuestionnaireLink.Inactive` (a questionnaire that is already linked may be inactive and stay; a new one must be active).
- **Who:** community links: the community's admins and system admins (`Permission.EditCommunity`, like the General form; `403` before the target is looked up). Group links: the
  group's moderators, the home community's admins, system admins (`Permission.EditGroupSettings`; a member `403`, a group the caller does not see `404`, a banned account `403`).
  Reading uses the same rule: members see the **offers** through the form endpoints, never the setup. Authorization matrix rows: `communities.questionnaire-links.get|put`,
  `groups.questionnaire-links.get|put`.
- **Audit:** `QuestionnaireLinksChanged {usage, questionnaireIds}` on the community or the group; ids only, no names.
- **Concurrency:** a link edit moves the owner's `version` (and a stale `PUT` is `409`). `PUT /api/communities/{id}/general-form` takes no version but also moves it: on the community's
  Questionnaires tab, send the usage `PUT`s one after the other, each with the `version` the previous answer returned, and the General form last.
- **A questionnaire's usage** cannot change while it is linked: `PUT /api/admin/questionnaires/{id}/settings` answers `409 Questionnaire.UsageLinked` (main usage) or `409 Questionnaire.UsageInUse`
  (an additional usage, with the number of links), see "Main and additional usages" above. One helper decides "offered for usage U" (`Questionnaire.OffersFor` / `Questionnaire.Offering`):
  the link check, the effective-links fallback, the form matching, the link pickers' `choices` and the admin list filter use it. The community's General form stays `CaseDescription` main only.
- **Used by (system admins' list and detail):** `GET /api/admin/questionnaires` rows and `GET /api/admin/questionnaires/{id}` gain `usedBy: [ { kind (Community|Group), id, name, usage, communityId } ]`
  (`communityId` is the community itself, or the group's home community: the admin page of a group sits under it); the detail also has `usageCounts: [ { usage, communities, groups } ]` for all
  four usages. Counted in grouped queries for the whole page.
- **Creating a questionnaire (R37):** `POST /api/admin/questionnaires?usage=` reads the usage by name; when it is **missing the server stores `CaseDescription`**. The UI always sends it.

### 7l-2. Community questionnaires: list, preview and the community's own text (built: QCOMM1)

A community's admins see **every active questionnaire** (read only) and preview it with sample answers; for a questionnaire the community **links** they set
how its text reads in this community. They never upload, add versions, switch a questionnaire on or off or change its global settings (`Permission.ManageQuestionnaires`, §7b).

**The rule (one function, `QuestionnaireText.EffectiveText(questionnaire, communityLink?)`):** the community's own `textMode` where it has one, else the global one; the community's
own `templates` where it has them, else the global ones; each field falls back **on its own**. The deciding community is the **home community of the case's group**, also for a form
the group links itself (there is no override per group). The values sit on the community's link rows (`CommunityQuestionnaireLink.TextMode`, `TemplatesJson`; `null` = global, so
rows from before QCOMM1 are unchanged); all rows of one (community, questionnaire) pair carry the same values (a write sets all of them, a row added later for another usage copies them).
A questionnaire the community does **not** link reads with its global setting. Every place that sends or makes the readable text uses the effective values, in the **same fields as
before** (`textMode`, `templates`): `GET /api/cases/{id}/responses`, the case's `commentForms`, `GET /api/groups/{id}/forms`, `GET /api/cases/{id}/comment-forms`,
`GET /api/groups/{id}/general-form`, and the new-case mail (NOTIF4 rules unchanged, see "Notification filters and sources per group"). The template language rule (TPLLANG1) is unchanged.

- `GET /api/communities/{id}/questionnaires` → `{ version, items: [ { id, name, usage, alsoUsages, currentVersion, language, bodySites, textMode, templates, ownTextMode, ownTemplates,
  effectiveTextMode, linkedFor } ] }`, every active questionnaire by name. `textMode`/`templates` are the global ones, `ownTextMode`/`ownTemplates` the community's (`null`: none),
  `linkedFor` the usages the community links it for (empty: not linked, its text cannot be set here). `language` is the active version's FHIR `language` (or `null`). `version` is the community's settings version.
- `GET /api/communities/{id}/questionnaires/{questionnaireId}` → `{ version, questionnaire: <row as above>, effectiveTemplates, fhir }`: the preview. `fhir` is the active version's
  Questionnaire as JSON text; the page renders it with sample answers and makes the text with the effective values (nothing is stored). An inactive or unknown questionnaire: `404 Questionnaire.NotFound`.
- `PUT /api/communities/{id}/questionnaire-links/{questionnaireId}/text` `{ version, textMode, templates }` → `200` with the preview shape (new `version`). `textMode` blank or `null`
  and `templates` empty go back to the global setting. Templates follow the global rules (§7b Readable text): `400 Questionnaire.UnknownTextMode | TemplateLanguageInvalid |
  TemplateLanguageTwice | TemplateLength | TemplateInvalid`. Unknown placeholders are allowed (the UI warns; their line drops when the text is made). Order of checks: access, `version`
  (`400 Settings.VersionRequired`, `409 Conflict.Concurrency`), active questionnaire (`404 Questionnaire.NotFound`), values, link (`409 QuestionnaireLink.NotLinked`). It moves the
  community's `version` like a link `PUT` (send the link `PUT`s and this one with the version the previous answer returned).
- **Who:** the community's admins and system admins (`Permission.EditCommunity` of **that** community; `403` before anything is looked up). A questionnaire admin without a community right
  gets `403`. Authorization matrix rows: `communities.questionnaires.list|get`, `communities.questionnaire-links.text`.
- **Audit:** `QuestionnaireTextChanged {questionnaireId, textMode, templateLanguages}` on the community; never the template texts.

## 7m. Devices and sign-in with a device token (built: MOB1)

A phone is paired with an account on the web page "My devices" and then signs in with a **device token**: `Authorization: Bearer <token>`. Decision and
reasons: `docs/adr/0002-device-token-bearer-sign-in.md`. Settings: `Mobile:*` (`deploy/RUNBOOK.md`).

| Call | Who | Answers |
|---|---|---|
| `POST /api/devices/pairing-codes` | a signed-in **web session** (cookie); a device token is refused | `{code, expiresOn, expiresInSeconds, server, pairingUri}`, `Cache-Control: no-store`. The code has 8 symbols from `A-H J-N P-Z 2-9`, is used once, lives 5 minutes and belongs to the account that made it; a new code replaces the account's earlier one. `server` is `App:PublicBaseUrl` without the closing slash; `pairingUri` is `ipath://pair?server=<server, URL-encoded>&code=<code>` (the QR code). 409 `Device.LimitReached` when the account has `Mobile:MaxDevicesPerAccount` active devices; 429 per user (default 10 per 10 minutes) |
| `POST /api/devices/pair` `{code, deviceName?}` | **anonymous** (the app has no session yet); no cookie; from the app's origin | `{deviceId, token, displayName}`, `Cache-Control: no-store`. **The token is in this answer only**; the server keeps its SHA-256. `displayName` is the account's full name, else its user name (may be null). A wrong, a used and an expired code, and a code whose account can no longer act, all give the same `400 Pairing.CodeInvalid` (code and spaces and case: "abcd 2345" works). The code is used up by a try that passes; 409 `Device.LimitReached` when the limit was reached meanwhile (the code is gone then); 429 per client address (default 10 per minute, wrong codes count). `deviceName`: control characters removed, 60 characters at most, empty becomes "Mobile device". The account gets a mail (device name, time, link to "My devices"; no token or code) and an audit entry (`Device` `Paired` / `Removed`, device id and name) |
| `GET /api/devices` | web session | The caller's own devices, newest first, removed ones left out: `[{id, name, pairedOn, lastUsedOn (null: never), expired}]`. `expired`: unused for `Mobile:TokenUnusedDays` (counted from `lastUsedOn`, else `pairedOn`); an expired device is refused and does not count for the limit, but is listed so the person can remove it |
| `DELETE /api/devices/{id}` | web session, own device only | 204; 404 `Device.NotFound` for another account's, a removed or an unknown id. The device's token and its open live stream end at once. **Allowed while the site is read-only** (a security action); creating a code and pairing are blocked then (503 `System.ReadOnly`) |
| `GET /api/devices/self` | a device (also answers a browser: 404) | The calling device's own row, same shape as the list, plus **`pushOn`** (PUSH1: whether this server uses push now; the app asks Firebase for a token only then). Never the push token |
| `PUT /api/devices/self/push-token` `{token}` | a device (PUSH1; a browser gets 404, no token 401/403) | 204. Stores the phone's Firebase registration token on **the calling device's own row** (the token's device claim; no id in the route). `409 Push.Off` when push is off on the server (nothing is stored), `400 Push.TokenInvalid` (20 to 512 characters: letters, digits, `:` `-` `_`), `404 Device.NotFound`, `429`. The same token on an older row of the same phone is taken from that row. Never returned by any call. Section 7v |
| `DELETE /api/devices/self/push-token` | a device (PUSH1) | 204. Clears the calling device's token. Always allowed (also while push is off or the site is read-only) |
| `DELETE /api/devices/self` | a device (MOB2: the app's "unpair"; a browser session gets 404) | 204. Removes the calling device and only it: the id is the token's own device claim, nothing in the request names a device, so a device cannot remove another one (`DELETE /api/devices/{id}` and `GET /api/devices` stay `403 Device.NotAllowed` for a token). Its token and open stream end at once; a second call with the dead token is 401. Allowed while the site is read-only and **before the terms are accepted** (it only ends access). CORS allows the method for the app's origin |
| `GET /api/version` | anonymous, cheap | `{apiVersion, minimumAppVersion, commit, builtOn}` and nothing else. **VERSION2:** `commit` is the short commit hash of the image build (lower-case hex, up to 40 characters; `"unknown"` when the image was built without the build argument) and `builtOn` the UTC build time (ISO 8601, `null` when not given); both come from the image's build arguments, invalid values are dropped. The two older fields are unchanged. `apiVersion` is the **server version** `X.Y.Z` (set once in `Directory.Build.props`, no commit hash or other suffix); the app may compare it with its own version later. `minimumAppVersion` is a **mobile app** version (`Mobile:MinimumAppVersion`, `"0"` = no limit) |

**What a device token may call (default deny).** Only endpoints marked `AllowedForDevices`; the committed list is
`test/iPath.Api.Tests/Conventions/DeviceAllowedEndpoints.txt` and a convention test fails, naming the endpoint, when the marked set differs from it. Today:
`GET /api/groups`, `/api/groups/{id}`, `/api/groups/{id}/counts`, `/api/groups/{id}/cases`, `GET /api/cases` (the lists), `/api/cases/counts`, `/api/cases/{id}`
(with its comments), `POST /api/cases/{id}/comments`, `POST /api/cases/{id}/visit` and `POST /api/groups/{id}/cases/read` (so the "new" counts clear), `GET /api/account/me` (read-only identity), `GET /api/images/{id}` and its thumbnails, `GET /api/files/{id}` (MOB2: for a device only a slide, by byte range, which is what the viewer reads a pyramid TIFF / SVS with; any other attachment is 404 for a token), `GET /api/files/{id}/dzi` and `/dzi_files/{level}/{tile}`,
`GET /api/notifications/unread-count`, `GET /api/notifications/stream`, **(MOB8)** `GET /api/notifications` (the bell list), `POST /api/notifications/{id}/read`, `POST /api/notifications/read-all`, `GET /api/tasks/mine`, `GET /api/tasks/waiting-count`, `POST /api/tasks/{id}/accept`, `POST /api/tasks/{id}/decline` and `POST /api/tasks/{id}/return` (the same handlers and rules as for a cookie: the device acts as its account; `complete`, `cancel`, assign, take, follow-up, the group's task desk, deleting a message and the notification settings stay `403 Device.NotAllowed`), `GET /api/devices/self`, `DELETE /api/devices/self` (MOB2) and `GET /api/version`. **Every other endpoint answers
`403` `Device.NotAllowed` to a bearer request**, anonymous ones included (a device cannot sign out, register, pair or create a code) and whether or not the
token is valid. Not reachable with a token: admin, account changes (password, profile, sign-out), creating codes, listing or removing devices, uploads,
case create/edit/publish, import, rooms, feedback, sending, replying to and deleting messages, communities, memberships, comment forms. **A device does read the text of the account's own in-app messages, read-only, through the bell list `GET /api/notifications`** (`NotificationDto.Text`; MOB8); sending, replying and deleting stay refused.

**Rules of the bearer scheme.**
- **Caching.** For a bearer request the image, thumbnail, file, descriptor and tile endpoints answer `Cache-Control: private, no-store` (no ETag); a cookie request is unchanged.
- A bearer request is one **without** the `__Host-iPath` cookie. With a cookie and a token, the cookie counts and the token is ignored (CSRF rule included).
- Every request reads the device and the account from the database. A refusal is `401` with a problem body whose `code` says why (MOB2, so the app can show the right screen): `Device.Removed`, `Device.Expired` (unused for `Mobile:TokenUnusedDays`), `Device.Refused` (an unknown or malformed token, and an account that can no longer act: one answer). A request without a token, and every refusal of an endpoint the device may not reach, is unchanged. Refused with `401`: unknown, malformed or removed token; a device unused for too long;
  an account that is banned, disabled, not confirmed, locked by an admin or not yet taken over; a deleted account (its devices go with it). Roles are read per request as for a cookie; the
  terms gate answers `403 Account.TermsRequired` as for a cookie. The signed-in own password change does **not** end a device, nor does a browser sign-out. **A password reset by link, an admin setting the password and the break-glass reset remove all of the account's devices** (and close their streams); the "password changed" mail says so. Everything a device does is audited with `deviceId` in the payload. A principal with the device claim is also refused (`403 Device.NotAllowed`) on any unmarked endpoint after authentication.
- `lastUsedOn` is written at most every 5 minutes.
- **CSRF and CORS.** A bearer request from the app's origin skips the cookie's origin check; the pairing call alone is let through for an origin in `Mobile:AllowedOrigins`
  without a token. CORS: those origins only, methods GET, POST and DELETE (DELETE for `/api/devices/self`), request headers `Authorization`, `Content-Type` and `Range`, readable response headers `Content-Range`, `Accept-Ranges` and `Retry-After`, no credentials.
- **Not to be confused with API tokens (7o).** A bearer value that starts with `ipt_` is an API token, judged by its own scheme; every other bearer value is a device token as described here.
- **Live stream.** `GET /api/notifications/stream` works with the token. The account's check at every heartbeat also looks at the device: a removed or expired device, and an account
  that can no longer act, end the stream within one heartbeat (removal at once). A stream carries a source key (the device id): a new stream of the same device replaces
  the earlier one (the old one is told `replaced`), so a phone on a bad link holds one stream; the browser's stream is untouched and the 5 streams per account stay.
  A browser sign-out ends the browser's streams, not a device's. Opening a stream is counted per device (default 10 a minute), not against the browser's budget.

## 7n. The phone's sync and client-chosen comment ids (built: MOB3, server part)

Design, the table of every visibility event and the reasons: the MOB3 design note (project archive) and `docs/adr/0003-phone-sync-overlap-position-visible-ids.md`. Marked `AllowedForDevices` (22nd entry of the list) and
`AllowedWhileReadOnly`; the cookie may call it too. Rate limit `sync` (default 120 a minute per account). Settings: `Mobile:SyncOverlapSeconds` (300), `Mobile:SyncActivityDays` (60).

**`POST /api/sync`** with a JSON body, every field optional:

| Field | Meaning |
|---|---|
| `position` | The opaque `position` of the last finished sync; missing = first sync (all of the scope, paged). Invalid: `400 Sync.InvalidPosition`. |
| `cursor` | The `cursor` of the previous page of this sync (send the same `position`, `viewed` and `limit` again, **identical on every page**: they are bound into the cursor and a page that changes one is `400 Sync.InvalidCursor`). |
| `limit` | Cases per page, 1..50, default 25. |
| `visibleHash` | The `visible.hash` of the last list the phone got; the list is left out when it is still the same. |
| `viewed` | At most 200 ids the phone holds only because they were opened. They are refreshed like the scope. |
| `ids` | **Fetch mode**, at most 50: the case answers for exactly these ids, nothing else is looked at. |
| (both lists too long) | `400 Sync.TooManyIds` |

Answer `{serverTime, position, cursor, cases, visible, gone}`, `Cache-Control: private, no-store`:
- `cases`: the **same case answer as `GET /api/cases/{id}`** (with the comments the caller sees now, tombstones included) but without `commentForms`, `valueSets`, `writableCommentTypes`, `commentMorphology`. The phone replaces a case and its comments as a whole.
- `cursor`: more pages follow, ask again with it. `position`: on the last page only; store it and send it next time. Cases are paged by id; a case sent on an earlier page is not repeated.
- `visible` (first page of a normal call): `{hash, ids}` of the scope the caller may see now; `ids` is null when `visibleHash` equals `hash`. The phone deletes every held case not in `ids` and not in its `viewed` set, and fetches the ids it lacks with `ids`.
- `gone`: `viewed` (or fetched) ids the caller may not see or that do not exist; all look the same.

The scope is per call and inside the case page's access filter: published cases only; the caller's own and commented cases with activity in the last 60 days; the new cases of the caller's own groups inside `Cases:NewWindowDays`; the `viewed` ids.
A case is sent when its row, one of its comments, its group or community, or the profile of its owner or a comment author changed since the position (minus 5 minutes of overlap), or when a grace time ended (a draft of the caller's own is in the answer; another's draft never; the end of a grace time publishes the comment, CGRACE1). **A case is therefore sometimes sent again unchanged: the phone's upsert by id must be idempotent.**
Compression: only the first sync (no `position`) and fetch by `ids`, only for a bearer request that sends `Accept-Encoding: gzip`; an incremental sync and every cookie request are never compressed (ADR 0003, addendum). A case that stops being published during the call is left out. Documents and files of a case are watched too; an import's delete of one is not (known gap).

**`POST /api/cases/{id}/comments`** takes an optional `id` (a GUID chosen by the phone). Unused: the comment gets that id. The same id again, by the same author on the same case: the existing comment, `201`, nothing else happens
(the retry's text is ignored). Any other match: `404 Comment.NotFound`, as for an unknown comment; a case the caller may not see: `404 Case.NotFound`; an empty id: `400 Comment.IdInvalid`.

## 7o. API tokens (built: TOKEN1, TOKEN2, TOKEN3)

A personal access token with scopes lets a **script** call a short, committed list of endpoints as an account an admin chooses (the *subject*: the admin itself, or since TOKEN2 another account), without a cookie. Design and reasons:
the API tokens design note (project archive), decision record `docs/adr/0004-api-tokens-with-scopes.md`. The first user is the questionnaire upload script, the second a test account that reads and writes cases (TOKEN2). Tokens are for non-browser clients only; iPath is used by people, a token is a way for a script to act as one account, not an account type.

**Format.** `ipt_` + 43 characters of base64url (256 random bits), 47 characters in all. Scanner pattern for a repository's secret scanning: `ipt_[A-Za-z0-9_-]{43}`. Only the SHA-256 of the token
is stored. The list shows `displayPrefix` (`ipt_` and the first 8 characters) so a token can be recognised; the token itself is in the answer of the create call only.

**Scheme rule.** `Authorization: Bearer ipt_...` **without** the `__Host-iPath` cookie is an API token request; any other bearer value is a device token (7m); a request with a cookie is a cookie request and
the token is never read (so a cookie session is never upgraded by a token header, and a token never signs anyone in: no `Set-Cookie` comes out of a token request). No `Origin` header is the normal case (a script);
a foreign `Origin`, the phone app's too, gets `403 Request.CrossOrigin`, and there is no CORS entry. A token write while the site is read-only is `503 System.ReadOnly` (a token is not the admin at the keyboard).
The terms gate applies to the subject's account.

**Scopes.** `<area>:<action>`, action `read` or `write`; `write` does not imply `read`. Each endpoint declares exactly one scope (`AllowedForTokens`); an endpoint without one answers `403 ApiToken.NotAllowed` to a token
(before the token is looked at), and one the token lacks the scope for answers `403 ApiToken.ScopeMissing`. The committed list is `test/iPath.Api.Tests/Conventions/ApiTokenEndpoints.txt`; a convention test fails
when the marked set differs. The rights are the **intersection**: the token must hold the scope **and** the **subject's** own rights (role, community, group) must allow the call, read per request. A token never adds a right: a subject who is a plain member gets what a plain member gets, narrowed to the scopes.

| Scope | Endpoints |
|---|---|
| `questionnaires:read` | `GET /api/admin/questionnaires`, `/{id}`, `/{id}/versions`, `/{id}/download` |
| `questionnaires:write` | `POST /api/admin/questionnaires`, `POST /{id}/versions`, `PUT /{id}/settings`, `PUT /{id}/active` |
| `community-questionnaires:read` | `GET /api/communities/{id}/questionnaire-links`, `GET /api/communities/{id}/general-form`, `GET /api/communities/{id}/questionnaires`, `/{questionnaireId}` (QCOMM1) |
| `community-questionnaires:write` | `PUT /api/communities/{id}/questionnaire-links`, `PUT /api/communities/{id}/general-form`, `PUT /api/communities/{id}/questionnaire-links/{questionnaireId}/text` (QCOMM1) |
| `community-value-sets:read` | `GET /api/communities/{id}/value-sets` |
| `community-value-sets:write` | `PUT /api/communities/{id}/value-sets` |
| `cases:read` (TOKEN2) | `GET /api/cases/{id}`, `/{id}/responses`, `/{id}/comment-forms`; `GET /api/cases` (search over the caller's groups); `GET /api/groups`, `/{id}`, `/{id}/cases`, `/{id}/forms`, `/{id}/general-form`; `GET /api/images/{id}`, `/{id}/thumbnails/{size}`; `GET /api/files/{id}`, `/{id}/preview`, `/{id}/dzi`, `/{id}/dzi_files/{level}/{tile}`; `GET /api/value-sets`, `/{id}/codes`, `/{id}/titles` |
| `cases:write` (TOKEN2) | `POST /api/groups/{id}/cases` (start a draft); `PUT /api/cases/{id}` (fields), `/{id}/body-site`, `/{id}/responses/{questionnaireId}`, `/{id}/images/order`, `/{id}/folders/{folderId}/order`, `/{id}/documents/{documentId}`; `POST /api/cases/{id}/publish`, `/unpublish`, `/images`, `/folders`; `DELETE /api/cases/{id}` (discard), `/{id}/responses/{questionnaireId}`, `/{id}/images/{imageId}`, `/{id}/folders/{folderId}` |
| `comments:write` (TOKEN2) | `POST /api/cases/{id}/comments` (text, or `form: {questionnaireId, versionId, response}`), `PUT` and `DELETE /api/cases/{id}/comments/{commentId}` |

Each of the case endpoints still asks its own handler as the subject (visibility, case rights, blind-opinion rules: a token never reveals a hidden comment), so `cases:write` on a plain member edits that member's own cases only and on a group's
moderator the group's cases. **`comments:write` is for the subject's own comments**: edit and delete by a token never use a moderator's power over another person's comment (`403`), whatever the subject may do with a cookie.
The questionnaire definitions a case or comment form needs come with `GET /api/groups/{id}/forms`, `/general-form`, `GET /api/cases/{id}/responses` and `/comment-forms` (there is no separate questionnaire call for non-admins).

Never reachable with a token: the token endpoints themselves, account and session, users and roles, messages, notifications and the notification stream, communities, memberships, the rest of the case page (visit, neighbours, lock, reveal hidden opinions, counts), sync, and everything else not in the table.

**Value sets of a community** (new, token-sized): `GET /api/communities/{id}/value-sets` answers `{version, morphology, topography, effectiveMorphology, effectiveTopography}` (`null`: the default).
`PUT` with `{version, morphology, topography}`: `null` = unchanged, `""` = back to the default, an id of the catalog sets it; `version` is the community's settings version of the read (`409 Conflict.Concurrency`
when stale, `400 Settings.VersionRequired` when missing). Needs `EditCommunity` (system admin or that community's admin). The web UI keeps using `PUT /api/communities/{id}`.

**The token endpoints** (system admin, web session only; a token cannot reach them):

| Call | Answers |
|---|---|
| `GET /api/admin/api-tokens/scopes` | `[{name, isReadOnly}]` |
| `GET /api/admin/api-tokens?includeRevoked=false` | all tokens, newest first: `[{id, name, displayPrefix, scopes[], createdOn, createdBy{id, displayName}, actsAs{id, displayName}, expiresOn, lastUsedOn, revokedOn, revokeReason, state}]`; `createdBy` is the admin, `actsAs` the subject; `state`: `Active`, `Expired`, `Revoked`, `Dormant` (the subject cannot act right now) |
| `POST /api/admin/api-tokens` `{name, scopes[], expiresInDays, accountId?}` | `201 {id, name, displayPrefix, scopes, expiresOn, token}`, `Cache-Control: no-store`. `accountId` is the subject (null or missing: the caller). The subject must be able to act (`User.ActRefusal` and the terms gate: `400 ApiToken.SubjectCannotAct`), must exist (`400 ApiToken.SubjectNotFound`) and must not be a system admin other than the caller (`400 ApiToken.SubjectIsAdmin`). `expiresInDays`: 30, 90, 365 or `null` (no expiry). At most 10 active tokens per subject (`409 ApiToken.LimitReached`), a name once among the subject's active ones (`409 ApiToken.NameTaken`); `400 ApiToken.NameInvalid`, `ApiToken.ScopesInvalid`, `ApiToken.ExpiryInvalid`. Blocked while read-only. The creator (not the subject) gets a mail (name, scopes, who it acts as, time, link; never the token) |
| `DELETE /api/admin/api-tokens/{id}` | `204`, idempotent; any system admin may revoke any token; `404 ApiToken.NotFound`. Allowed while read-only |
| `GET /api/admin/api-tokens/usage?period=7d` (TOKEN3) | `period`: `7d` (default), `30d` or `90d`, else `400 ApiToken.PeriodInvalid`. `{period, from, to, rows[], total{reads, writes, refused}}`; `from`..`to` are UTC days, both included, `to` is today. One row per token that is not revoked, and per revoked token that was called in the period: `{id, name, displayPrefix, actsAs{id, displayName}, createdBy{id, displayName}, lastUsedOn, state, reads, writes, refused, unused}`, most called first. `unused`: no call at all in the period (the UI shows "unused"; nothing is revoked by itself). Read only: no step-up, allowed in read-only mode |
| `GET /api/admin/api-tokens/{id}/log?page=1&pageSize=25` (TOKEN3) | The token's actions, newest first, `{items[], page, pageSize, totalCount}` (page size 1 to 100, else `400`; `404 ApiToken.NotFound`). Item: `{id, occurredOn, kind, method, route, status, reason, action, objectType, objectId}`. `kind` `Used`: a call (`method`, route **pattern**, `status`), as the sampled `Used` audit entry records it (see below); `Refused`: a refusal of a token that exists (`reason`); `Change`: an audit entry that a write of the token caused (`action`, `objectType`, `objectId`: what it changed, never the content). Ids and route patterns only: no body, no query, no case text, no address |

**Refusals.** `401 ApiToken.Refused` (with `WWW-Authenticate: Bearer`) for an unknown, malformed, revoked or expired token, for a subject who cannot act, and for a creator who is no longer a system admin (or, for a token of another account, a subject who has become one): one answer for all, the audit says
which. `429 ApiToken.Throttled` (`Retry-After`) after `RateLimiting:ApiTokenFailures:PermitLimit` (20) refused tokens within `Window` (10 minutes) from one client address, before the database is asked.

**Life of a token.** The **subject is locked or banned** by an admin: its tokens are revoked in the same save (`SubjectDisabled`); unlocking does not revive them. A subject that cannot act for another reason (address not confirmed, a status set outside the
admin commands) is refused while it lasts and shown as `Dormant`. The **creator is locked or banned**: the tokens it made for other accounts are revoked too (`CreatorDisabled`). The **subject is made a system admin** (a token never acts as an admin other than its creator): revoked (`SubjectNowAdmin`). Deleted account (subject or creator): its tokens are deleted.
The account **loses the Admin role**: the tokens that act as it are revoked (`RoleRemoved`) and so are the tokens it made for other accounts (`CreatorRoleRemoved`: a de-admined person leaves no working key behind); a new grant does not revive them.
A password reset by link and the break-glass reset revoke the tokens that act as the account and those it made (`Recovery`). Own password change: no effect.
`lastUsedOn` is written at most every 5 minutes.

**Audit** (ObjectType `ApiToken`, ObjectId the token id; never the token or its hash): `Created` (actor: the creator; name, displayPrefix, scopes, expiresOn, subject), `Revoked` (name, reason), `Used` (one per token, method, route pattern and status within 5 minutes, for requests that passed
authentication; actor: the subject; name, scope, method, the route **pattern**, status; kept in memory, so a restart writes the first request of each key again), `Refused` (name, reason `Revoked`, `Expired`, `AccountCannotAct`, `NotAdmin`, `CreatorNotAdmin`, `SubjectIsAdmin`; only for a token that exists). A change made with a token (an upload, a link or
value-set change, a case or comment edit) is the subject's and carries `apiTokenId` and `apiTokenName` in its own audit entry.

**Use counts** (TOKEN3). Every request that passed authentication with a token is counted per token and UTC day by the status it ended with: `refused` for `401`, `403` and `429` (a `403` the endpoint's own authorizer gives counts too; the refusal of a token that exists, e.g. revoked, is counted by the authenticator), else `reads` for `GET`/`HEAD` and `writes` for every other method. A call to an endpoint that has no token scope at all is refused before the
token is looked at, so it is neither counted nor audited, like an unknown token. The counts are exact (unlike `Used`, which is sampled) and are kept 400 days. They are collected in memory and written to the table once a minute and at a clean shutdown: the list can be up to a minute behind, and a crash or a kill loses at most the last minute. The log reads the audit table (`Change` items are found by the `apiTokenId` in the entry's payload), so it goes back as far as the event log retention allows.

**My API tokens (ACCT1, the Security page `/account/security`).** Two calls for the signed-in web session of any account, under `/api/account`; no device or API-token mark (a token or device gets `403 ApiToken.NotAllowed` / `Device.NotAllowed`), rate limit `account`.
`GET /api/account/api-tokens` lists the tokens whose **subject is the caller** (the account they act as; tokens the caller made for someone else are not in it) that are not revoked, newest first: `[{id, name, displayPrefix, scopes[], createdOn, createdBy, expiresOn, lastUsedOn, state}]`, `state` is `Active` or `Expired` (a caller who passes the authorizer can act, so no token of theirs is paused). `createdBy` is the display name of the admin who made the token for the caller, `null` when the caller made it. Never the token or its hash, and no revoke fields.
`DELETE /api/account/api-tokens/{id}` revokes one of them (`204`; repeating it is `204` and changes nothing); an id that is unknown, another account's, or one the caller only made for someone else is `404 ApiToken.NotFound`. It works while the site is read-only. The revoke is audited as `Revoked` (ObjectType `ApiToken`; reason `Owner`, actor the caller). When the token was made by someone else (an admin made it for the caller), that admin gets a short mail (template `ApiTokenRevokedBySubject`: token name, the person, the time, a link to the token list; never the token), once, because their script stops; a token the caller made themself sends no mail.
Creating a token stays with the system admins (`POST /api/admin/api-tokens`, step-up as above).

## SUMTPL1: summary line and automatic title templates

Two server-rendered templates with placeholders `{title}`, `{subtitle}`, `{accession}`, `{bodySite}`, `{bodySiteCode}`, `{caseType}`, `{laterality}`, `{position}`, `{boneSegment}`, `{materialKind}`, `{age}`, `{sex}` (`title` is not allowed in the title template). Unknown placeholders are refused. Empty fields disappear with their ` · ` separator, empty `()` disappears, whitespace collapses; the summary subject is at most 120 characters including `New case: ` (title shortened first, then the end cut with `…`); the automatic title is at most 120 characters. Defaults: summary `{title} · {bodySite} ({bodySiteCode}) · {materialKind} · {age} {sex}`, title `{bodySite} · {materialKind} · {age} {sex}`; questionnaire fields are found by `item.code` (LOINC 30525-0 age, LOINC 46098-0 sex, `urn:ipath:form-tag` / `materialKind`). `caseTitleInMailSubject` is retired: a stored OFF behaves as the summary default without `{title}`.

- `GET /api/admin/settings` / `PUT` add `summaryTemplate` and `titleTemplate` (system defaults).
- `GET /api/communities/{id}` / `PUT` add `summaryTemplate` and `titleTemplate` (community overrides; empty clears, null untouched).
- `GET /api/cases/{id}/title-suggestion?lang=` — editor: the rendered automatic title for the case in the language asked (web wizard last page).
- `POST /api/case-template-preview` `{communityId?, summaryTemplate?, titleTemplate?, lang}` — system admin (no community) or community editor: `{summary, title}` for the newest case of the community or a sample.
- The new-case mail subject uses the effective summary template per recipient language and the same server renderer; old queued mails without a summary keep the old fixed rule.

## BSQ1: body site qualifiers

Optional qualifiers on a case's body site (laterality, position, bone segment). They come from the FHIR CodeSystem supplements and `icdo-qual-<axis>` ValueSets under `ValueSets:Folder`; there is no per-community or per-group qualifier setting. The axes applicable to a body site are inherited through the ICD-O parent hierarchy; a stored qualifier whose terminology has disappeared is still readable and shown by its raw code, and is only validated on a later qualifier edit.

- `GET /api/groups/{id}/body-site-qualifiers?site=&lang=` — anyone who sees the group: `[{axis, title, options: [{code, system, display}]}]`, in the inherited order; empty without a site or qualifiers. `site` must be an ICD-O topography code (400 `Case.BodySiteInvalid`); `lang` is two lower-case letters (400 `ValueSet.BadLanguage`).
- `PUT /api/cases/{id}/body-site` — `{version, code, qualifiers?: [{axis, code, system}]}`. `qualifiers` omitted keeps the stored list filtered to the new site's axes; `[]` clears them. An explicit list is refused with `400 Case.BodySiteQualifierInvalid` for an unknown/non-applicable axis, an unknown code or system, or two values for one axis. Changing the site drops qualifiers whose axis no longer applies. `CaseDto` and list rows carry `bodySiteQualifiers` (list rows add the resolved `title` in the asked language). Saving qualifiers is the normal case-edit path, so `ModifiedOn` moves for the device delta sync; `case.json` carries the qualifiers inside `bodySite`.

## 7p. Two-factor authentication for system admins (built: ADMIN2FA1)

Authenticator-app codes (RFC 6238; any app) for **system admins**, and one code **per session** to unlock the sensitive admin functions. The sign-in does not change. Design, threat and limits: `docs/design/admin-2fa.md`.
All routes are for a signed-in system admin's or questionnaire admin's (QROLE1, §7b) **own** account (any other signed-in caller: `403 Authorization.Forbidden`), cookie sessions only (no device or API token scope). Secrets and recovery codes come with `Cache-Control: no-store`.

| Call | Body | Answer |
|---|---|---|
| `GET /api/account/two-factor` | | `{enabled, enabledOn, recoveryCodesLeft, setupPending, verified, verifiedUntil}`. `verified`: this session has shown a code (the UI opens the code dialog when it is false and a sensitive call needs it). |
| `POST /api/account/two-factor/setup` | `{password?, code}` (`code` only when 2FA is on; `password` is ignored for an account without a local password) | `{secret, uri, expiresOn}`: the Base32 secret and the `otpauth://` address for the QR code, shown **once**, valid 15 minutes. Nothing is on yet. Wrong password `400 Account.PasswordMismatch`; an account without a local password needs a Google/OIDC sign-in in this session no older than 10 minutes, else `409 Admin.TwoFactorRecentSignInRequired`; 2FA on and the code wrong or missing `403 Admin.TwoFactorCodeInvalid`. |
| `POST /api/account/two-factor/confirm` | `{code}` | `{recoveryCodes: [10 strings]}`, shown **once**. Switches 2FA on (a second set-up replaces the first); the confirming session is verified, the others of the account are not. `409 Admin.TwoFactorNoSetupPending`. Mail "switched on", audit `TwoFactorEnabled`. |
| `POST /api/account/two-factor/verify` | `{code}`: the 6 digits, or a recovery code (spaces, hyphens, case do not matter) | `{verifiedUntil}`. Marks **this session** verified. `403 Admin.TwoFactorCodeInvalid` (wrong, replayed, or a recovery code already used), `403 Admin.TwoFactorRequired` (not set up), `429 Admin.TwoFactorThrottled` (5 wrong codes in 15 minutes pause the account's code checks; `retryAfterSeconds`). |
| `POST /api/account/two-factor/disable` | `{password?, code}` | `204`. Ends every verified session of the account. Mail "switched off", audit `TwoFactorDisabled`. Password and recent external sign-in rules as for `setup`. |
| `POST /api/account/two-factor/recovery-codes` | `{code}` | `{recoveryCodes}`: ten new codes, the old ones stop working. Audit `RecoveryCodesRegenerated`. |

**Sensitive functions** (all answer `403 Admin.TwoFactorRequired` when 2FA is not set up and `403 Admin.TwoFactorStepUpRequired` when it is but this session has not shown a code; the UI then opens the code dialog and repeats the call once): set a user's password; change another person's email address (`PUT /api/admin/users/{id}/email`); grant or revoke the `Admin` role; create an API token (revoking stays free); save the outgoing mail settings (`PUT /api/admin/mail/settings`, reading stays free); save or remove a mailbox of the mail import (`PUT` and `DELETE /api/admin/email-import/mailboxes/{id}`, section 7t; reading, checking and fetching stay free); save or remove a storage profile, choose the storage default, check a storage profile as typed (7r; reading and assigning communities stay free); save a sign-in provider (`PUT /api/admin/sign-in-providers/{google|oidc}`, reading and the check stay free, section 7q); save the push settings (`PUT /api/admin/push`, reading stays free, section 7v); a system admin's change of their **own** email address (`POST /api/account/email/change`, EMAIL3; the other accounts need no code; the route is not under `/api/admin`, so it has no row in the endpoint table of the convention test);
`PUT /api/admin/settings` when it switches `adminSetsImportedPasswords` on, switches `allowExternalAi` (case assist, 7t) on, switches `recordSignInAddress` (SIGNIN1, 7i) on, or shortens `eventLogRetentionDays`. The code check is the one guard `IAdminStepUp`, called first by each handler.
The UI (ADMIN2FA2) also asks the status call (`GET /api/account/two-factor`) when such a form or dialog **opens**: not set up, the form is not shown (notice with a link to the Security page (`/account/security`, ACCT1; the block moved there from the profile)); set up but not verified, the code dialog comes first; the 403 answers above remain the late path (the typed values stay, the save is repeated after the code).
**The mark** ends with sign-out, session expiry, a password change, a ban or lock, 2FA switched off or set up again, loss of the Admin role, and after at most 12 hours (`Authentication:TwoFactorVerifiedMaxAge`). A second session of the same admin is not verified. A code works once.
Device tokens and API tokens are never verified sessions. New error codes: `Admin.TwoFactorRequired`, `Admin.TwoFactorStepUpRequired`, `Admin.TwoFactorCodeInvalid`, `Admin.TwoFactorThrottled`, `Admin.TwoFactorRecentSignInRequired`, `Admin.TwoFactorNoSetupPending`, `Admin.TwoFactorNotEnabled`.
Audit actions (object `User`, no values): `TwoFactorEnabled`, `TwoFactorDisabled`, `RecoveryCodeUsed`, `RecoveryCodesRegenerated`, `TwoFactorBlocked`.

## 7q. Sign-in providers: Google and OpenID Connect in the admin area (built: GOOGLE1)

**System admins only** (`403` for everyone else, `401` anonymous), everything under `/api/admin/sign-in-providers`. The same pattern as the mail settings (7j):
the settings object is the one of `GET /api/admin/settings` (its `version` token), the secret is write-only, saving is a sensitive admin function (7p).

- `GET /api/admin/sign-in-providers` → `{google, oidc, version}`; each provider `{id, enabled, clientId, authority, displayName, secretSet, secretSetOn,
  secretUnreadable, source (None|Settings|Configuration), active, redirectUri}` (`authority` and `displayName` are the OpenID Connect ones, null for Google).
  **The secret is never returned**, nor anything derived from it. `redirectUri`: what to register at the provider (built from `App:PublicBaseUrl`).
  `secretUnreadable`: the key ring that protected it is gone; enter it again. `active`: the sign-in page offers it now.
- **Source.** Once anything is saved for a provider (a client id, an authority, a secret, or `enabled`), `source` is `Settings` and the saved values are the
  only ones used: a switched-off provider stays off, the `Authentication:*` configuration does not take over. A provider with nothing saved uses the
  configuration (`Configuration`, so an install made before this setting is untouched), else `None`. Saving an emptied block (no id, no authority, no secret,
  off) goes back to the configuration. A switched-on provider whose secret cannot be read is `None`, not active.
- `PUT /api/admin/sign-in-providers/google` `{version, enabled, clientId, clientSecret?, clearSecret?}` and `PUT .../oidc` `{version, enabled, authority,
  clientId, displayName?, clientSecret?, clearSecret?}` → the whole `GET` answer (new `version`). One full replacement of that provider's fields (null = empty);
  `clientSecret` absent or null keeps the stored one, a text replaces it, `clearSecret: true` drops it. Takes effect **at once**, without a restart (the
  handlers read their options from the settings; see the design note below). `409 Conflict.Concurrency` for a stale `version`, `400 Settings.VersionRequired`
  for none; nothing is saved on any refusal. Needs the verified session (`403 Admin.TwoFactorRequired | Admin.TwoFactorStepUpRequired`).
- Errors `400`: `Auth.ProviderClientId` (1 to 200 visible ASCII characters, no blanks), `Auth.ProviderClientSecret` (1 to 500, same), `Auth.ProviderSecretBoth`
  (a secret and `clearSecret`), `Auth.ProviderSecretRequired` (the client id or the authority changed while a secret is saved: send a new one or clear it, it is
  never carried to another client or server), `Auth.ProviderAuthority` (an absolute `https://` address without user name, query or fragment; `http://` only
  where the server's `Authentication:Oidc:RequireHttpsMetadata=false` allows it), `Auth.ProviderDisplayName` (at most 50), `Auth.ProviderIncomplete`
  (`enabled` without client id, secret or, for OpenID Connect, authority).
- `POST /api/admin/sign-in-providers/{google|oidc}/check` → `{ok, code, message}`: one GET of the provider's discovery document (Google's own address, or
  `<authority>/.well-known/openid-configuration`) with the saved values (also while switched off); it signs nobody in and does not test the client id or the
  secret. `code`: `Ok`, `HttpStatus`, `MetadataInvalid`, `CertificateNotTrusted` (the server does not trust the provider's certificate: mount the CA, see the
  RUNBOOK), `Unreachable`, `Timeout`; `message` is an English sentence, the UI maps the code. `409 Auth.ProviderNotConfigured` (nothing to check),
  `404 Auth.ProviderUnknown`. Rate limited like the test mail (one per ten seconds per admin and route).
- Audit `SignInProviderChanged` (object `Settings`): `{provider, fields, enabled}`; `fields` names what changed (`Enabled`, `ClientId`, `Authority`, `DisplayName`,
  `Secret`), never a value. The Server page (`GET /api/admin/server`) lists `SignIn:Google:Source` and `SignIn:Oidc:Source` and, as a secret entry,
  `SignIn:<provider>:SettingsSecret` (set or not, masked).
- Accounts that signed in with a provider keep their link when it is switched off or its secret is removed; they can still use a password or "forgot password".
- **Mechanism.** Both handlers are registered at start, always. A scheme provider (`DynamicAuthenticationSchemeProvider`) hides a provider that is not active;
  the handler options come from `SignInProviderCatalog`, a snapshot of the effective values that `PUT` invalidates after the commit and that is re-read at
  most every 60 seconds (one process, ADR 0001). A provider that is off has no start, no callback and no entry in `external-providers`.

## 7r. Tasks: asking a person to review a case or add its follow-up (built: TASK1a, TASK1b, TASK1d; screens: TASK1c, TASK1d)

Plan and decisions: the TASK1 brief (project archive); the rule tables (who may do what, the state table) are in the TASK1a report (project archive) and the tests are driven from them. TASK1a built the **manual** flows; TASK1b the automatic assignment and the timeout job ("Automatic assignment" below); the screens are TASK1c (the TASK1c report (project archive)). Cookie sessions only, except (MOB8, the phone app) `GET /api/tasks/mine`, `GET /api/tasks/waiting-count` and `POST /api/tasks/{id}/accept`, `/decline` and `/return`, which a device may also call (ADR 0002, addendum MOB8); no route is marked for API tokens. Every route first asks the authorizer (`401` not signed in, `403` an account that cannot act).

**A task** has a type (`DiagnosticReview` or `FollowUp`), a mode (`Self`: the person took it, or the owner asked for a follow-up; `Auto`: the server proposed it (TASK1b); `Moderator`: proposed by a moderator;
`Direct`: decided by a moderator), a state, the assignee and the assigner (null for an automatic proposal, or when the assigner's account is gone), an optional note and deadline, the attempt number, the stamps, and the reason of a decline, return or cancel.

| State | Meaning | Leaves by |
|---|---|---|
| `Proposed` | waits for the assignee | accept -> `Accepted`; decline -> `Declined`; expire (the hourly job) -> `Expired`; cancel -> `Cancelled` |
| `Accepted` | the assignee works on it | complete -> `Completed`; return -> `Returned`; cancel -> `Cancelled` |
| `Completed`, `Declined`, `Expired`, `Returned`, `Cancelled` | closed, final; the case is free again (a new task may be made) | - |

`Direct` and `Self` tasks start `Accepted`. **At most one open task (`Proposed` or `Accepted`) of one type per case** (`409 Task.AlreadyOpen`; a unique index holds the same line). A follow-up may run beside a review.
There is one transition table in the code (`TaskTransitions`); an action it does not allow is `409 Task.NotInThisState` and changes nothing.

| Call | Who | Answer |
|---|---|---|
| `POST /api/cases/{id}/tasks` `{type, assigneeId, direct, note?, deadline?}` | the group's **moderators** and the **system admin** | `201 TaskDto`. `direct` false: a proposal (`Proposed`, only where the strategy allows it, else `409 Task.StrategyDoesNotAllow`); true: assigned (`Accepted`, always allowed). `type` is `DiagnosticReview` or `FollowUp`. The assignee must be eligible (`409 Task.AssigneeNotEligible`): can act, an effective member of the group, and for a review not the case owner and **available as consultant in the group** (a moderator of the group counts) , for a follow-up the case owner. `409 Task.CaseNotPublished`. 400: `Task.TypeInvalid`, `Task.AssigneeRequired`, `Task.NoteInvalid` (500 characters), `Task.DeadlineInvalid` (not in the future, or beyond a year) |
| `GET /api/cases/{id}/task-candidates` | the group's **moderators** and the system admin | `{candidates: [{userId, name, organisation, match, openReviewTasks, lastGivenOn, excluded, isModerator}]}`: the people a review of this case can be given to, for the Assign dialog. **The automatic assignment's ranking code** (`CandidatePool.Describe`), so the order is the same: first the people not excluded (`match` `specialist`: the profile's default body-site filter holds the case's site or one above it; `generalist`: no filter; then `other`: a consultant whose filter does not match, the automatic assignment never picks them but a moderator may; then `moderator`: a moderator who is no consultant), inside a class fewest `openReviewTasks` (Proposed or Accepted, any group), then least recently `lastGivenOn` (null: never), then id; then the excluded ones in the same order with `excluded`: `owner`, `openTask` (the assignee of the case's open review task), `declined` (declined, returned or let an earlier task of this case expire). A moderator who is also an available consultant shows with their consultant `match`; `isModerator` says so. `name` is first and family name, else the user name. Excluded people may still be assigned by a moderator (except the owner: `Task.AssigneeNotEligible`). 404 for someone who does not see the case, 403 for a member, `409 Task.CaseNotPublished`. A follow-up has one candidate, the owner |
| `POST /api/cases/{id}/tasks/take` | an available consultant of the group, not the owner, under `SelfService` or `SelfOrModerated`, **who did not decline, return or let an earlier review task of this case expire** (the automatic ranking's exclusion; a moderator can still assign them) | `201 TaskDto`, a review, mode `Self`, `Accepted`. `403` for anybody else who sees the case; `409 Task.StrategyDoesNotAllow` / `Task.AlreadyOpen` / `Task.CaseNotPublished` / `Task.AssigneeNotEligible` (the earlier giver-back) |
| `POST /api/cases/{id}/tasks/follow-up` `{note?}` | the case **owner** (still an effective member) | `201 TaskDto`: a `FollowUp` task for the owner themself (mode `Self`, `Accepted`), completed by the follow-up comment or "Done". `403` for anybody else who sees the case |
| `POST /api/tasks/{id}/accept` | the assignee | `200 TaskDto` |
| `POST /api/tasks/{id}/decline` `{reason?}` | the assignee | `200 TaskDto`. The reason is optional; a decline costs nothing and is not counted |
| `POST /api/tasks/{id}/return` `{reason}` | the assignee | `200 TaskDto`. `400 Task.ReasonRequired` without a reason; `Task.ReasonInvalid` over 500 characters |
| `POST /api/tasks/{id}/complete` | the assignee | `200 TaskDto` ("Done") |
| `POST /api/tasks/{id}/cancel` `{reason?}` | the group's moderators and the system admin | `200 TaskDto`, from `Proposed` or `Accepted` |
| `GET /api/tasks/mine?tab=waiting\|inProgress\|done&page=&pageSize=` | the caller | `{page: {items: [TaskRowDto], page, pageSize, totalCount}, counts: {waiting, inProgress, done}}`, newest first. `waiting` and `inProgress` list only tasks the person may still act on; `done` every closed task of theirs. 400 for another `tab` or a bad page (1 to 100 per page) |
| `GET /api/tasks/waiting-count` | the caller | `{waiting}`: tasks proposed to me that I may still act on, for the bell menu's badge ("n tasks waiting for me"). The same number is `tasksWaiting` in `GET /api/notifications/unread-count` and in the stream's `count` event, **left out while it is 0** (so nothing changes for a person without tasks); it is not part of `total`. Ask again on a bell event of kind `TaskProposed` or `TaskAssigned` |
| `GET /api/groups/{id}/tasks?view=open\|unassigned\|history&page=&pageSize=` | the group's moderators and the system admin | paged `[TaskRowDto]`. `open`: proposed or accepted. `history`: closed, newest first. `unassigned`: published cases with no open and no completed review task (oldest first); the row has no `task`, but `lastState` and `attempts` (the closed review tasks before). Every row has `autoStatus` (below). 404 `Group.NotFound` for a group the caller does not see, 403 for a member |

**Answers.** `TaskDto`: `{id, caseId, type, mode, state, assignee: {userId, userName, city}, assigner | null, note, reason, deadline, attempt, createdOn, acceptedOn, closedOn, actions[]}`; `actions` are what the caller may do with it now
(`Accept`, `Decline`, `Complete`, `Return` for the assignee while they still may act; `Cancel` for a moderator). `TaskRowDto`: `{task | null, case: {caseId, groupId, title, bodySiteCode, groupName, owner, publishedOn}, lastState, attempts, autoStatus}`;
the case's title, body site, group name and owner appear only while the caller sees the case now (a closed task of a case the person left names nothing). Notes and reasons are shown to the people who work with the task, never on the case page.

**Task state on the case.** `GET /api/cases/{id}` has `tasks: {open: [{id, type, mode, state, assignee, attempt, createdOn, deadline, myActions[]}], can: {assign, take, requestFollowUp}}` for everyone who sees the case (published cases only; not in the phone's sync).
No note, no reason, no comment. `can.assign`: a moderator or system admin may start a task; `can.take`: "Take this case" is offered (false for someone who gave this case back before); `can.requestFollowUp`: the owner may ask for a follow-up. Each is false while an open task of that type exists. A task never reveals comments.

**Who may act (the one rule).** An assignee acts only while they can act, are still an **effective member** of the group and the case is published: a person who left, was removed or banned keeps the row but no rights; the task leaves their lists and the count, and
the answer is `404` (they no longer see the case). A moderator or the system admin can still cancel it. Everyone else who sees the case gets `403 Authorization.Forbidden` (also a moderator accepting for somebody else); whoever does not see the case, and an unknown id, get `404 Task.NotFound` / `Case.NotFound` with the same body.

**Completion by comment.** A `FinalAssessment` comment by the assignee completes the open `DiagnosticReview` task, a `FollowUp` comment by the assignee the open `FollowUp` task, in the comment's own save. A task still `Proposed` is accepted first, through the table.
In a blind case the task is completed too, but no `TaskCompleted` notification is written.

**Group and community settings** (inherited like the comment types: the group's own value, else the community's, else the default). `strategy` (`None` default, `SelfService`, `AutoAssign`, `Moderated`, `SelfOrModerated`), `timeoutHours` (default 24, 1 to 720), `maxAttempts` (default 3, 1 to 20).
`None`: no tasks except a moderator's direct assignment. A proposal is allowed under `Moderated`, `SelfOrModerated` and `AutoAssign`; "Take this case" under `SelfService` and `SelfOrModerated`. `AutoAssign` makes the server propose published cases ("Automatic assignment" below); `timeoutHours` is the deadline of such a proposal and `maxAttempts` the number of candidates tried per case.

| Call | Answer |
|---|---|
| `GET /api/groups/{id}` | has `tasks: {strategy, effectiveStrategy, timeoutHours, effectiveTimeoutHours, maxAttempts, effectiveMaxAttempts}` (own value or null, and the one that counts; the strategy is its name as a string) |
| `PUT /api/groups/{id}/settings` with `tasks: {strategy, timeoutHours, maxAttempts}` | the settings panel's Save; the block sets all three together, `null` (or `"inherit"` for the strategy) returns a value to the community's; the answer has the same `tasks`. Moderators of the group, home-community admins and the system admin, as for every group setting; a bad value is 400 `Task.StrategyInvalid` / `Task.TimeoutInvalid` / `Task.MaxAttemptsInvalid` and nothing of the request is saved |
| `PUT /api/communities/{id}/task-settings` `{strategy, timeoutHours, maxAttempts}` | the same `tasks` shape (own values and the effective ones); null returns a value to the default. System admins and admins of that community. `CommunityDto.tasks` carries it for those who may edit |

**Bell.** New kinds in the list and the stream's `notification` event (ids and kind only): `TaskProposed`, `TaskAssigned` (direct), `TaskDeclined`, `TaskReturned`, `TaskCompleted`, `TaskExpired` (a proposal passed its deadline), `TaskCancelled` (a moderator cancelled it) and `TaskUnassigned` (the server has nobody left for a case); see "Automatic assignment" for who is told. They count as case events (chip "Cases") in the unread count; `text` is null, the
UI words them by `kind`, with the actor, the case title and the group (only while the reader sees the case). Who is told: proposal and direct assignment: the assignee; decline and return: the assigner when somebody else assigned it and still moderates the group, otherwise every moderator of the group;
done: the assigner when somebody else assigned it, otherwise the case owner (for a review). Never the actor; only people who can act and see the case now; no row for accept; no daily-summary line for a task event (the summary counts `CaseNew` and `CaseComment` only). **Mail (TASKMAIL1):** none by default; a person who switched on "Email me about tasks" (`emailTaskAlerts`, section 7e notification settings) gets one mail per task bell row they receive, written in the same save as the row, with the event in plain words, the group and community names, a proposal's deadline and a link to the case, never the case title, a person, a note or reason, or a body site. The same gates as the daily summary apply (can act, alerts not suspended, has an address, sending not paused, a sender set up), with one difference: the summary is delayed while sending is paused or no sender is set up, a task mail is **lost, not delayed, by design** (no burst of stale mails when sending resumes or a server is configured later); the bell row stays.
The badge: `tasksWaiting` of the unread count (see above) or `GET /api/tasks/waiting-count`.

New error codes: `Task.NotFound`, `Task.NotInThisState`, `Task.AlreadyOpen`, `Task.StrategyDoesNotAllow`, `Task.CaseNotPublished`, `Task.AssigneeNotEligible`, `Task.NotAllowed`, `Task.TypeInvalid`, `Task.AssigneeRequired`, `Task.ReasonRequired`, `Task.ReasonInvalid`, `Task.NoteInvalid`, `Task.DeadlineInvalid`, `Task.StrategyInvalid`, `Task.TimeoutInvalid`, `Task.MaxAttemptsInvalid`, `Task.ViewInvalid`.
Audit (object `Task`, ids and states only): `Created`, `Accept`, `Decline`, `Complete`, `Return`, `Cancel`; group and community: `TaskSettingsChanged`.

### Automatic assignment (TASK1b)

Only under the group's strategy `AutoAssign`; every other strategy never makes an automatic task. Changing the strategy touches no open task (an open proposal stays and can still be answered or expire). Rule tables: the TASK1b report (project archive).

**Candidates and ranking** (one function for every trigger). A candidate is an effective member of the group who is **available as consultant in this group** (the row's flag, the profile's opt-in, not banned), can act, is not the case's owner, has no open task on the case and is not
someone who declined, returned or let an earlier task of this case expire. A moderator without the consultant flag is assignable by hand, never automatically. **Expertise is the profile's default body-site filter** (`/api/users/me/notification-settings`) and nothing else (not the per-group
notification filter): a person whose filter holds the case's body site or one above it is a *matching specialist*; a person with an empty filter is a *generalist*; a person whose filter does not match is no candidate. A case without a body site goes to generalists only.
Order: matching specialists, then generalists; inside a class the fewest open review tasks (`Proposed` or `Accepted`, in any group), then the least recently given a review (never first), then the user id.

**Triggers.** All run in the save of the action that starts them, so a failure of the assignment never fails that action (it is logged and the case stays as it is):
the **first publication** (attempt 1); a **decline** or a **return** of an automatic or moderator-proposed review task; an **expiry** of such a task. Each makes a `Proposed` task (mode `Auto`, no assigner, `attempt` = the highest attempt of the case + 1, deadline = now + `timeoutHours`) for the best candidate and
tells the assignee (`TaskProposed`, no actor). A moderator's proposal that is declined or expires starts the automatic assignment only under `AutoAssign`; a task a moderator decided (`Direct`) or a person took (`Self`) that is returned does not (a moderator decides again). At `maxAttempts`, or when no candidate is left,
nothing more is proposed and **every moderator of the group who can act is told once** with `TaskUnassigned` (no actor; not the person who has just declined or returned); the case stays unassigned. A case with no candidate at all tells the moderators at once on publication.

**Timeout job.** Hourly (and once at start-up), `TaskTimeoutJob` expires every `Proposed` task whose deadline has passed (state `Expired`, no closer), tells the assigner (a moderator who proposed it and still moderates) or else every moderator (`TaskExpired`, no actor) and moves on as above, **in one save per task**, so a crash
leaves either all of it or nothing. Restart safe and idempotent: a task that is no longer `Proposed` is skipped, the version token and the unique open-task index stop two writers, a failing task is logged and tried again next run, at most 200 tasks per run. An accepted task never expires; a moderator's proposal without a deadline never does.

**`autoStatus`** on every row of the group's task desk (`GET /api/groups/{id}/tasks`): `waiting` (an open `Proposed` automatic task: the server waits for the assignee; `open` view), `exhausted` (an unassigned case whose attempts or candidates are used up after at least one task), `noCandidate` (an unassigned case that never had a task and
for which the group has no candidate now), `none` otherwise (also for every strategy but `AutoAssign`). Read when asked from the task data and the group's current consultants (not stored): a candidate who becomes available later turns `noCandidate` into `none`.

**`TaskCancelled`**: a moderator cancels a `Proposed` or `Accepted` task: the assignee is told (never the actor, nobody who cannot act). Subject `task.cancelled`. `TaskUnassigned` has the subject `task.unassigned`.

## 7s. Storage profiles (built: STORE1)

Where originals are kept, editable by **system admins** (`ManageStorage`; everyone else `403`, anonymous `401`) in Admin > System > Storage. Profiles of the environment (`Files:Profiles:*`) are listed read-only (`source: "configuration"`); profiles made here live in the settings json (`source: "settings"`), secrets Data Protection encrypted, never returned. A change is live at once (no restart); it only decides where **new** files go, a read always goes by the profile named on the file's row.
Every call that changes something answers the whole settings object:

`{profiles: [{id, type, source, fields: {name: value}, secretSet, secretSetOn, secretUnreadable, status, isDefault, canBeDefault, blobs, communities: [{id, name}], sync, uploads}], defaultProfile, defaultSource: "configuration"|"settings", types: [{name, fields: [{name, required, kind: "Text"|"Path"|"Flag", maxLength}], hasSecret, needsPlacement, locationFields}], allCommunities: [{id, name, storageProfile}], version}`

`status`: `ready`, `SecretUnreadable` (the key ring changed: enter the key again), `SecretMissing`, `TypeUnknown`. `canBeDefault`: ready and the type does not need a placement. `blobs`: stored files that name the profile. `sync` (Google Drive only): `{pending, failed, lastError}` of the folder renames and removals still owed to Drive and (STORE3) of the `case.json` writes waiting (changed cases and cases never written) and failed (retried).
Types: `FileSystem` (field `root`, an absolute folder outside the server's own file area) and `GoogleDrive` (fields `userToActAs`, `rootFolderId`, and the switch `writeCaseJson` (kind `Flag`: the string `"true"`/`"false"`, **absent = on**; STORE3: write a `case.json` backup into every case folder, see `docs/design/case-json-backup.md`; the type normalises it to `"true"`/`"false"`); secret = the service account JSON key). A field of kind `Flag` is shown as a checkbox. The type list is open: a type is a registration (S3 follows in STORE2).

| Call | Body | Answer |
|---|---|---|
| `GET /api/admin/storage` | | the settings object |
| `PUT /api/admin/storage/profiles/{id}` | `{version, type, fields, secret, clearSecret}` | the settings object. New or replace; `secret` null keeps the stored one. **Sensitive.** `400` id (lower-case letters, digits, `-`), reserved id, unknown type, a field, secret missing/invalid, the type of an existing profile changed, another profile on the same location; `409 Storage.ExistsInConfiguration`; `409 Storage.InUse` when a **location field** (folder, root folder id) changes while stored files or communities use the profile (members `blobs`, `communities`); `409 Conflict.Concurrency` stale `version`. |
| `DELETE /api/admin/storage/profiles/{id}?version=` | | the settings object. **Sensitive.** `409 Storage.InUse` (counts named), `409 Storage.IsDefault`, `409 Storage.FromConfiguration`, `404 Storage.NotFound`. |
| `PUT /api/admin/storage/default` | `{version, profileId}` (`null` = back to the configuration's default) | the settings object. **Sensitive.** `400` unknown or not ready, or a type that needs a placement (Google Drive cannot be the server default). A chosen default that stops being usable falls back to the configuration's default (logged). |
| `PUT /api/admin/storage/profiles/{id}/communities` | `{communityIds}` | the settings object. The full list of communities using the profile: listed ones get it (their `storageProfile`, the same value the community's own edit page shows), ones not listed go back to the server default; two or more communities may share a profile (keys are made from case and file ids, so they never collide). No version. `400` unknown community or a profile that is not ready, `404` unknown profile. Audited as the community edit it is. |
| `POST /api/admin/storage/profiles/{id}/check` | | `{ok, reason, message}`: authenticate, write a tiny object, read it, delete it. A saved or configured profile; `404` unknown. |
| `POST /api/admin/storage/check` | `{id, type, fields, secret}` | the same for what is typed in the editor, before saving; no secret sent = the stored one of that profile. **Sensitive.** |

Check `reason`: `Ok`, `WriteFailed`, `ReadMismatch`, `KeyInvalid`, `UserInvalid`, `DelegationMissing`, `AuthFailed`, `ApiNotEnabled`, `AccessDenied`, `FolderNotFound`, `FolderNotWritable`, `QuotaExceeded`, `RateLimited`, `Unavailable`, `SecretUnreadable`, `TypeUnknown`, `Failed`; `message` is one safe line (no key, no token).
`uploads` (STORE4, every profile): `{pending, oldestOn, failed}` of the originals that were saved on the server first and are not stored in the profile yet (see below); `pending` counts the failed ones too, `oldestOn` is when the oldest arrived (null when none), `failed` those flagged after eight failed tries. The Storage tab shows it as one line "Pending uploads: n, oldest: age, failed: n" while `pending > 0`.
An **upload** to a profile that keeps its files in a remote store (Google Drive) is **write-behind** (STORE4): the original is saved in a local spool, the image row is created at once (`201`, as before, with the same body) and the upload to the profile runs in the background (a few seconds later, retried with pauses). The picture, its thumbnails and the viewer are served from the local copy from the first moment, so the case page behaves exactly as before, only faster. **No image state is exposed to the UI** (nothing in the case or image DTOs changed): the only places that say a file is not in its profile yet are `uploads` above and the admin's Storage tab. The answer `503 Storage.WriteFailed` of an upload now comes only from the spool itself (reason `SpoolFull`: the local upload area is full or its disk is nearly full); what Drive says (limits, quota, down) is the background job's business, shown as `uploads.failed` and in the log, never to the uploading user. The local profile and any profile whose store is a plain folder write directly as before; an upload also goes the direct way while the spool has no room. Thumbnails are always made and kept on the server (`Files:Root/thumbnails`), never in a profile. A **read** from a remote store that is down answers like a missing file (the placeholder).
**Google Drive layout and trust:** files are stored as root / community / group / "yyyy-MM-dd - case title" / original file name (names made safe; a taken name gets a short id), the folders are renamed when the community, group or case is renamed, a case's folder is removed with the case. iPath is the only writer and creates no sharing: **iPath's access rules do not apply to what people open in Drive.**
Audit (`SystemSettings` object): `StorageProfileChanged` `{profileId, type, action: Added|Changed|Removed, fields (names only), secretChanged}`, `StorageDefaultChanged` `{oldProfile, newProfile}`. No value, no key.

## 7t. Case assist: suggestions for a draft (built: AI1a server, AI1b wizard and admin)

When a group has case assist on, the wizard asks the server for suggestions for the sender's **own draft**: a body site, the questionnaire and answers. The server sends the draft's **title, subtitle, case type and text** (never user names, e-mail addresses, group or sender; the patient line may be left out) and, if asked, one downscaled picture to a model, validates every value, and returns what is left. **Nothing of the answer is stored.** A person always confirms (the wizard prefills and marks). Design: the case assist design note (project archive); prompt version `v4`.

`POST /api/cases/{id}/assist` with body `{imageIds?: [guid]}` (at most `Ai:MaxImages`, default 1; pictures or slides of this case), optional query `questionnaireId` (skip the classify step and fill that form; it must be offered for the draft's saved body site) and `lang` (language of the body site titles, default `en`). A cookie session only (no device or API token).

| Status | Code | When |
|---|---|---|
| `200` | | `{source: "local"\|"cloud", bodySite: {code}\|null, form: {questionnaireId, versionId}\|null, response: <FHIR QuestionnaireResponse>\|null, imagesUsed}`. `source` is the provider's `External` flag (cloud = outside the organisation's network). `response` holds only the filled items (answered items inside their group items, no question text) and belongs to `form`; `form` is set when several forms matched the site (the model's valid pick, else the first of them), or when `response` is set. Empty input (no title, subtitle, case type or text) answers `200` with all nulls and makes no call. |
| `404` | `Case.NotFound` | not the caller's own draft: another user's draft (a system admin too), a published, unpublished or removed case, a trashed draft, an unknown id |
| `409` | `Assist.Off` | system setting off, group switch off, no usable provider, or the chosen provider is external while "Allow external AI providers" is off (the audit entry says `ExternalNotAllowed`) |
| `400` | `Assist.TooManyImages`, `Assist.ImageNotOfCase`, `Assist.FormNotOffered` | |
| `422` | `Assist.LeakCheck` | the text looks like it holds an e-mail address, phone number, Swiss insurance number, birth date or a salutation with a name; **no call is made**; the audit entry has the count per pattern only |
| `429` | rate limit | `RateLimiting:CaseAssist` (default 6 a minute per user); `Assist.TooManyAtOnce` for a third call at once |
| `503` | `Assist.Unavailable` | daily cap reached (`Ai:DailyCalls` 300 or `Ai:DailyTokens` 1 500 000 counted from today's audit entries), or every model call failed (timeout, 429, 503, refused, truncated or unparsable answer) |

Apart from the leak check the UI treats every non-200 the same ("No AI suggestions this time").

**Steps** (two model calls, a time budget of `Ai:TimeoutSeconds` = 60 s, or the provider's own `TimeoutSeconds`; the second is skipped with less than 5 s left): 1 classify (body site as a code of the effective topography set, **three-character group codes included**; the questionnaire among the group's case-description forms), 2 fill (the questions of the form's active version). The form is chosen by the product from the body site (`FormMatching` walks up from a sub-site to its group code, then the community's General form; the wizard's own rule): with one matching form that one, with several the model's valid pick, and **without a valid pick the first of them, the form the wizard shows by default** (AI1b). A value survives only when: confidence is at least `Ai:MinConfidence` (0.7), a **verbatim evidence quote** is found in the text that was sent (case and spacing do not matter), the value has the item's type and a choice value is one of the options, a date is a real `yyyy-mm-dd`, an `enableWhen` row holds (checked on the surviving answers), the first answer per item wins. Everything else is dropped and counted, never shown.

**Providers** (environment, never in the repository; section `Ai`): `Ai__Providers__<name>__Kind` (`openai`, `gemini`; `fake` in Development and the tests only), `__BaseUrl` (https; http to a loopback address; http to a private-network address only with `Ai__AllowPrivateHttp=true`; Gemini has a default), `__ApiKey` or `__ApiKeyFile` (the file wins), `__Model`, `__StructuredOutput` (default true: `json_schema`; false: `json_object` plus the schema in the instructions), `__Vision` (default false; Gemini true), `__ExtraBody` (a JSON object merged into every OpenAI-compatible request), `__External` (**default true**: any provider outside the organisation's network; false only for a local model; Gemini is always external), `__Thinking` (Gemini only, a thinking level), `__TimeoutSeconds` (5 to 120, replaces `Ai__TimeoutSeconds` for this provider). The table of all keys is in `deploy/RUNBOOK.md` ("Case assist"). `Ai__DefaultProvider` (else the first usable one). `Ai__AllowPrivateHttp` (default false). A provider that is wrong in any way is left out with one warning, and the admin settings say why (`caseAssistProviders`). Limits: `Ai__MinConfidence`, `__MaxItems` (80), `__MaxTextChars` (6000), `__MaxImages` (1), `__ImageEdge` (768), `__TimeoutSeconds` (60), `__DailyCalls`, `__DailyTokens`, `__MaxSiteCandidates` (600; above it only the three-character codes are offered). Example values: `https://api.example.org/v1`.

**Settings** (no new column; the settings JSON):
- System (`GET`/`PUT /api/admin/settings`, system admins): `caseAssistEnabled` (default false), `caseAssistModel` (a provider name; null or empty = `Ai__DefaultProvider`; only a usable provider is accepted: `400 Settings.CaseAssistModelUnknown`), **`allowExternalAi`** (default false). A field that is left out of the PUT keeps its stored value. **Sensitive:** switching `allowExternalAi` from off to on needs a verified admin session (`403 Admin.TwoFactorRequired | TwoFactorStepUpRequired`, section 7p; `PUT /api/admin/settings` is already in `SensitiveAdminEndpoints.txt` as `settings.weakening`); switching it off is free. The GET also answers `caseAssistModels: [{name, model, external}]` (the usable providers, for the drop-down), `caseAssistDefaultModel`, `caseAssistToday: {calls, tokens, maxCalls, maxTokens}` and (AI1b) **`caseAssistProviders: [{name, kind, model, external, unencrypted, usable, problem}]`**: every configured provider in the order of the configuration, read only. `problem` is a fixed text that says why a provider is not used (never a value of the configuration); `unencrypted` is plain http to a private-network address; no key and no address is ever answered. The daily cap is read only (server configuration); the settings page shows `caseAssistToday`.
- Group (`PUT /api/groups/{id}/settings`, **system admins only**: anyone else who sends them gets `403`): `caseAssist` (default false) and `caseAssistModel` (empty = the system's choice). `GroupDto` answers `caseAssistSetting: {on, model}` and `GroupSettingsDto` (the answer of the PUT) answers the same object as **`caseAssist`** (the UI renames it, because `GroupDto.caseAssist` is the effective flag); `GroupDto.caseAssist` is the effective flag for the wizard: system on, group on, a usable provider, and (for an external provider) "Allow external AI providers" on.

**The wizard (AI1b).** `GroupDto.caseAssist` decides. For such a group the pages are Case, Images, and **one page for body site and questionnaire** (the picker, with the suggestion preselected and marked "suggested by AI" or shown as a chip, and below it the questionnaires that match the marked site, with the suggested answers in a box of chips), which carries Publish; other groups keep Case, Body site, Questionnaire, Images and publish. Run A starts when page 1 is left (the free text has at least 30 non-blank characters beyond the group's template; the checkbox "Don't use AI for this case" is off), run B (with the first picture) when the first image has uploaded, run C is "Try again" after a failure; at most three runs in all; a run that comes back after a newer one is dropped; a suggestion fills only fields the user has not touched; leaving the page confirms (nothing records that an answer came from AI). The AI line (all pages) shows running, found (what), nothing, skipped by the leak check, failed with "Try again", and whether a **local** or a **cloud** provider read the case (from `source`). Nothing blocks Next or Publish.

**Audit:** one entry per model call and per refusal before a call; Action `CaseAssist`, object `Case` (the draft's id), user the caller. Payload `{groupId, step: "classify"|"fill"|null, provider, model, modelVersion, promptVersion, external, inputTokens, outputTokens, images, ms, outcome (Ok, Timeout, RateLimited, Unavailable, Refused, Unusable, LeakCheck, ExternalNotAllowed), kept: {site, form, answers}, dropped, leakHits}`. No text, no code, no answer, no picture. Logs carry no request or response body (the provider's error body is read and discarded); keys travel in headers only.

## 7u. Mail import: cases from e-mail (built: EMAILIN1)

**System admins only** (`403` for everyone else, `401` anonymous), everything under `/api/admin/email-import`. Admin > System > Mail import. A message sent to a configured IMAP mailbox becomes a case of the sender. Mailboxes are kept in the settings JSON (like the storage profiles; the `version` token of `GET /api/admin/settings` is the one used here too), the password is write-only, saving and removing are sensitive admin functions (7p).

- `GET /api/admin/email-import` → `{mailboxes, groups, running, version}`. A mailbox: `{id, name, host, port, security (Auto|StartTls|Tls), userName, passwordSet, passwordSetOn, passwordUnreadable, folder, quarantineFolder, afterImport (Delete|Move), processedFolder, defaultGroupId, defaultGroupName, lookBackDays, publishDirectly, requireSenderCheck, maxAttachmentMb, maxAttachments, enabled, status}`; `status` is `{lastRunOn, lastResult ("Ok" or a code), lastMessages}` kept in memory (null after a restart). `groups`: every group, for the choice of the default group (`{id, name, community}`). **The password is never returned.**
- `PUT /api/admin/email-import/mailboxes/{id}` `{version, name, host, port, security, userName, folder?, quarantineFolder?, afterImport, processedFolder?, defaultGroupId, lookBackDays, publishDirectly, requireSenderCheck, maxAttachmentMb, maxAttachments, enabled, password?, clearPassword?}` → the whole `GET` answer (new `version`). One full replacement; `password` absent or null keeps the stored one. `{id}`: lower-case letters, digits, `-`, at most 40; at most 10 mailboxes. `400` codes `Mailbox.IdInvalid | TooMany | Name | Host | Port | Security` (never `None`: the password is not sent in the clear) `| UserName | Folder | AfterImport | ProcessedFolderRequired | Group | GroupNotFound | LookBack | MaxAttachmentMb | MaxAttachments | Flags | Password | PasswordBoth | PasswordRequired` (an enabled mailbox needs a password; a changed host, port, security or user name needs it again); `409 Conflict.Concurrency`, `400 Settings.VersionRequired`. Needs the verified session (`403 Admin.TwoFactorRequired | Admin.TwoFactorStepUpRequired`). Audit `MailboxChanged` (object `Settings`): `{mailboxId, action, fields, passwordChanged}`, names only.
- `DELETE /api/admin/email-import/mailboxes/{id}?version=` → the `GET` answer; `404 Mailbox.NotFound`. Sensitive. The log rows stay.
- `POST /api/admin/email-import/mailboxes/{id}/check` → `{ok, code, messages}`: connects with the saved values, opens the folder and counts it. `code`: `Ok`, `Unreachable`, `CertificateNotTrusted`, `AuthenticationFailed`, `FolderNotFound`, `Timeout`, `NoPassword`, `SecretUnreadable`, `Failed`. Rate limited like the test mail. A mailbox as typed is not checked (save first).
- `POST /api/admin/email-import/fetch` → `202 {started: true}`; the import host runs a pass now (`409 Mailbox.Busy` while one is running). The result shows in the log and the mailboxes' `status`.
- `POST /api/admin/email-import/log/search` `{mailboxId?, status?, page, pageSize}` → paged rows `{id, mailboxId, sender, status, reason, caseId, files, filesSkipped, attempts, createdOn, processedOn}`; `POST .../log/counts` `{mailboxId?}` → `{all, byStatus}`. **No subject, text or file name is ever stored or returned.** Statuses: `Published`, `Draft` (`reason`: `DraftOnly`, `Case.ContentRequired`, ...), `Retrying`, `Rejected` (`NotAllowedInGroup`, `GroupMissing`, `Empty`, a case error code), `UnknownSender`, `SenderNotVerified`, `Ignored` (`AutoSubmitted`, `Precedence`, `AutoReply`, `EmptyReturnPath`, `Bounce`, `Gone`), `Failed` (an exception type, `MessageTooLarge`). A published row with reason `NoAuthenticationResults`: the provider added no header, so the SPF/DKIM check could not be made.

**What a message becomes.** The run (every `EmailImport:IntervalMinutes`, default 5, and at "Fetch now"; at most `EmailImport:MaxMessagesPerRun`, default 25, per mailbox and run; nothing while the site is read-only) lists the folder's messages of the last `lookBackDays`. Per message, in order:

| Step | Result |
|---|---|
| A row for this mailbox and Message-ID (hash) is final | nothing is imported; the message is only deleted or moved again |
| Delivery report, `Auto-Submitted` other than `no`, `Precedence: bulk/junk/list/auto_reply`, `X-Autoreply`, empty `Return-Path`, "out of office" subject, `mailer-daemon`/`postmaster` sender | `Ignored`. A permanent no-such-address report (`5.1.1/2/3/6/10`) for an address we mailed in the last 14 days switches that account's alerts off (the sender's own bounce rule); other reports change nothing |
| From address matches no (or two) active, confirmed account that can act | `UnknownSender`: dropped, no reply, no quarantine |
| `requireSenderCheck` and the topmost `Authentication-Results` has no `spf=pass` or `dkim=pass` for the From domain | `SenderNotVerified`: no case, no reply. No such header at all: not refused (the check cannot work), noted in the row |
| Group: the first `[name]` of the subject names a group (case does not matter) the sender may start cases in, else the mailbox's default group | the tag is taken out of the title; the confirmation says when the tag matched nothing usable |
| The sender may not start cases in that group, or the group is gone | `Rejected`, reply with the reason |
| No subject, no text, no attachment | `Rejected` `Empty`, reply |
| Otherwise | a case is made as the sender through the normal handlers: `StartCase` (title = subject, at most 200 characters; description = plain text of the body, HTML reduced to text, nothing fetched; at most 200,000), `UploadCaseImage` per attachment (the normal upload rules, quotas and storage profile, spool included), then `PublishCase` when `publishDirectly` (first-publication notifications, task auto-assignment, live event and case.json queue as always). Publication refused (`Case.ContentRequired` for a message with files only, ...) or `publishDirectly` off: `Draft` |
| An attachment over the mailbox's limit, over the message total (200 MB), over the count, or refused by the upload rules | left out, named in the confirmation, counted in `filesSkipped` |
| An exception (storage down, ...) | `Retrying` (the half-made draft is discarded); after 3 attempts `Failed`, moved to the quarantine folder (never deleted); a poison message never blocks the others |

The confirmation mail (`EmailImportConfirmation`, English, to the account's address) says published, draft or not imported, with the case link, the group, the skipped files and a short reason; never the case text. It is queued in the same save as the final log row. The same rules in code: `EmailImportRules`, `EmailImportRunner`. In a request the current user is always the signed-in one; the importer's "acting as" scope (`ActingAs`) is read only where there is no HTTP request.

## 7v. Push notifications with the app closed (built: PUSH1)

Optional and **off by default**. A system admin switches it on in Administration > System > Push (the block says: *Push only works with an app that was built with the google-services.json of the same Firebase project.
The published iPath app carries the iPath project's file, so an installation that uses the published app needs that project's key.*). Off or not usable: no token is stored, no connection is opened, nothing breaks.

- `GET /api/admin/push` (system admins; `no-store`) → `{enabled, projectId, projectIdSource (None|Settings|Configuration), keySet, keySetOn, keySource, state, version}`. `state`: `Off`, `KeyMissing` (switched on, project id or key
  absent), `KeyUnreadable` (a key is there but cannot be used: the key ring is gone, the file cannot be read, it is no service-account key), `On`. **The key is never returned**, nor anything derived from it (no e-mail, no id, no part).
- `PUT /api/admin/push` `{version, enabled, projectId?, serviceAccountKey?, clearKey?}` → the whole `GET` answer. **Sensitive admin function** (7p; `push.settings.save` in `SensitiveAdminEndpoints.txt`; the UI checks 2FA when the tab opens).
  `serviceAccountKey` is the text of the Firebase service-account JSON file: absent or null keeps the stored key, a text replaces it, `clearKey: true` drops it. `400`: `Push.ProjectId` (4 to 40 lowercase letters, digits, hyphens),
  `Push.Key` (not a service-account key: `type` `service_account`, a client e-mail, a private key that loads; the answer never repeats a part of the text), `Push.KeyBoth`, `Push.Incomplete` (switching on needs the project id and the key,
  from the settings or the configuration); `409 Conflict.Concurrency` (stale `version`); `403` for everyone but system admins. Audit: `PushSettingsChanged {fields, enabled}`, field names only (never the project id or the key).
- **Stored** like the other admin-entered secrets: flat fields in the settings JSON, the key encrypted with the ASP.NET Data Protection key ring (`IPushKeyProtector`, its own purpose `iPath.Push.FcmServiceAccountKey.v1`; the SMTP password and the sign-in and storage secrets still share another one). It is therefore in every database dump and backup, with the key ring (`deploy/RUNBOOK.md`).
- **Configuration** `Push:Fcm:ProjectId` and `Push:Fcm:ServiceAccountKeyFile` (a path; environment `Push__Fcm__ProjectId`, `Push__Fcm__ServiceAccountKeyFile`) are the fallback for a value the admin has not saved; what is saved wins (GOOGLE1's
  rule). **The switch is never read from the configuration**: push is on only when an admin switched it on (unlike a configured Google client id, which alone activates sign-in).
- **The send.** A bell row that has committed (any writer; after the commit, inside someone else's transaction nothing is sent) becomes one **data-only** message (no `notification` block) per active device of its owner that has a token:
  `{"kind": "<NotificationKind>", "id": "<bell row id>"}` and nothing else (ADR 0001), `android.collapse_key` = the kind, `priority` high, `ttl` 3600 s. At most one push per device per 10 s (the rest are not sent), only for accounts that can act, never
  for a removed or expired device (an expired device loses its token when push finds it). FCM answers 404 `UNREGISTERED`, a 400 that names the registration token, or 403 `SENDER_ID_MISMATCH`: the token is cleared. Any other failure is logged by status
  and counted (`ipath.push.messages` by kind and outcome), never retried. The bell row, the request and the live stream never wait for it: the work runs apart, from a bounded queue (a lost push is fine, a second one is fine).
- **The phone** shows "New task in iPath" or "New activity in iPath" (chosen by the kind) from its own service while the app is closed; content only after the person opens the app, through the usual endpoints.
- A token is also cleared with its device (removal by the owner, the app's unpair, a password reset by link, an admin's password, the break-glass reset: all go through `Device.Remove`) and is never in `case.json`, an export, an audit payload, a log line or telemetry.
- Outbound connections of the server: `docs/outbound-calls.md`.

## 7w. Upload links for the slide converter (built: UPLINK1)

A person who may add files to a case makes a **link** on the case page; the slide converter (a desktop program, CONV3) is given the link, sends slides to that one case and checks them. A link is a ticket, a fourth way in next to the cookie, the
device token and the API token: `Authorization: Bearer ipu_<43 base64url characters>` (256 random bits; scanner pattern `ipu_[A-Za-z0-9_-]{43}`). Decision record: ADR 0002 and ADR 0004 (UPLINK1 amendments); the plan: the slide converter plan (project archive) section 5.

**The link** is `https://<server>/upload#<ticket>`. The ticket is in the fragment, which a browser never sends, so the static page `/upload` (the UI route that explains the link; it loads nothing from outside and never reads the fragment) cannot receive it and no access log can hold it.
Only the SHA-256 of the ticket is stored (table `UploadLinks`, no foreign keys); the ticket is in the create answer only.

**Scheme rule.** `Authorization: Bearer ipu_...` **without** the `__Host-iPath` cookie is a link request; a request with a cookie is a cookie request and the ticket is never read. Any other bearer value keeps its old meaning (`ipt_` an API token, everything else a device token).
No `Set-Cookie` comes out of a link request. No `Origin` is the normal case (a desktop program); a foreign `Origin` gets `403 Request.CrossOrigin`, and there is no CORS entry. In read-only mode a link writes nothing (`503 System.ReadOnly`), also when its creator is a system admin.

**No rights of its own.** Every request acts as the link's **creator**, read from the database each time: the creator's account must be able to act (`User.ActRefusal`, the terms gate), and the creator must still be allowed to add files to the link's case (the check of the upload endpoint: sees the case, is one of its editors, the case still takes
files). The per-user limits (upload rate, simultaneous uploads, stored and daily bytes) are the creator's. **Default deny:** only the routes in `test/iPath.Api.Tests/Conventions/UploadLinkAllowedEndpoints.txt` (a conventions test compares the marked endpoints with the list both ways, and sends a valid ticket to every other endpoint expecting `403 UploadLink.NotAllowed`):

| Call | What it does for a link |
|---|---|
| `POST /api/cases/{id}/images` (multipart, one file) | only when `{id}` is the link's case (`403 UploadLink.WrongCase`, whatever the case is); **only slides**: a file that is neither a TIFF nor a zip by its first bytes (a picture, a PDF) is refused at once, `422 UploadLink.SlidesOnly`, before anything is stored or counted; a TIFF or zip is stored and classified and must be `Wsi` (`kind` `"Wsi"` in the answer), else `422 UploadLink.SlidesOnly` and the stored file is removed again, nothing is left behind. A refused upload gives its bytes back to the creator's daily quota. The link is checked again while a long upload streams (every 64 MiB or 30 s) and before the file is stored: a revoked, expired or no longer qualifying link ends it with `401 UploadLink.Refused`. The answer is the stored-file object (§7.4) with `sha256` |
| `GET /api/upload-link/self` | `{caseId, caseCreatedOn, ownerName, expiresOn, canUpload, slideUploadEnabled, caseRef, caseTitle, groupName}` (`slideUploadEnabled`, WSI1: Slide Scan upload is on for the case's group right now, §7y): the id of the one case the link is bound to (UPRES1: the converter needs it to open the case in the browser and it is no new secret), when the case was created and by whom (the owner's display name), when the link ends. **`caseTitle` and `groupName` (UPLOAD2, decision of 4 Dec 2026: the title IS shown, reversing the earlier "never the title")**: plain text, the stored title cut at 200 characters, `caseTitle` is `null` while the case has none; whoever holds a live link can read them (a title can identify a patient in real use: an accepted risk, see ADR 0004; the link dialog tells the creator; a dead link gets only `401`). `caseRef`: a short stable reference of the case, **the last 8 hex characters of the case id** (the first 8 of a UUIDv7 are a timestamp with about 65 s resolution, so cases made in the same minute share them; the last 8 come from random bits), for a client with several open cases: "case of 4 Dec #1a2b3c4d". **Never** the description or any other case text. `canUpload` is `true` whenever the answer comes (a link that may not upload is refused with `401`) |
| `GET /api/upload-limits` | `{maxFileBytes, maxFilesPerCase, maxConcurrentUploads, bytesLeftToday, storedBytesLeft, chunkBytes}` (G3): the limits of the creator's own uploads (`Files:MaxUploadBytes`, `Files:MaxImagesPerCase`, `Files:MaxConcurrentUploadsPerUser`; `bytesLeftToday` and `storedBytesLeft` are `null` when no such quota is set; `chunkBytes` is the chunk size every new resumable upload uses, `Files:UploadChunkBytes`, §7x: a client reads it here and never hard-codes it). One route for a link, for an API token with `cases:read` and for a cookie session. No case or group data |

Verifying a slide needs no extra call: the upload answer's `sha256` is the hash the server computed over the bytes it stored (G4). Everything else (read the case, comments, groups, other cases, delete, admin, account, the case page's link endpoints below, `/api/files/{id}`) is `403 UploadLink.NotAllowed` for a link, before the ticket is looked at.

**Refusals.** `401 UploadLink.Refused` (with `WWW-Authenticate: Bearer`) for an unknown, malformed, revoked or expired ticket, for a creator who can no longer act or upload to the case, for a case that is gone, removed or trashed: one answer for all, the audit says which. `429 UploadLink.Throttled` (`Retry-After`) after `RateLimiting:ApiTokenFailures:PermitLimit` (20) unknown tickets
within `Window` (10 minutes) from one client address, before the database is asked (the same numbers as for API tokens, a counter of its own). A ticket that exists but is dead is not counted (its holder is no guesser).

**Rate limits.** The upload shares the creator's upload bucket; making a link and the two reads (`self`, `upload-limits`) have a bucket of their own per link (per user without a link), so polling them never uses up the upload budget. A creator who must accept the terms is answered `401 UploadLink.Refused` to a link, not `403 Account.TermsRequired`.

**Life of a link.** (WSI1: while Slide Scan upload is off for the case's group a link is refused with `403 Slides.NotEnabled` at every use but is not revoked, so it works again when the setting is switched on; §7y.) A link whose creator or case stopped qualifying is revoked in the table at its next use (reason `CreatorCannotAct`, `CannotUploadToCase`, `CreatorGone`) and a case that is removed, trashed or deleted deletes its links in the same save, so undoing the cause never revives a link. Lifetime `Uploads:LinkLifetimeHours` (default 24, at most 168; a larger value is capped, one warning at start; no admin UI). It ends when it expires (refused from exactly that instant), is revoked, the case is withdrawn, removed, trashed or deleted, the creator loses the right to add files to the case (group or community membership, role), the creator is locked, banned,
disabled or cannot act, a recovery step runs for the creator's account (a reset by link, an admin setting the password, the break-glass reset: they also revoke the account's links, `Recovery`), an admin locks or bans the creator (`CreatorDisabled`), the case is deleted (its links are deleted with it), or the creator's account is deleted. The daily cleanup deletes the links of cases that do not exist, were removed or are trashed drafts, the links of accounts that do not exist, and links that died more than 7 days ago. `lastUsedOn` is written at most every 5 minutes.

**The case page's endpoints** (a cookie session only: no device, API token or link mark; all `Cache-Control: no-store`):

| Call | Answers |
|---|---|
| `POST /api/cases/{id}/upload-links` | `201 {id, ticket, url, expiresOn}`; the ticket and the url (`<App:PublicBaseUrl>/upload#<ticket>`) are in this answer only. Needs the right to add files to the case: `404` for a case the caller does not see, `403 Slides.NotEnabled` while Slide Scan upload is off for the case's group (§7y; a link only uploads slides), `403` for a reader who is no editor (a plain member who is not the owner), `409 Case.InvalidTransition` when the case takes no files. At most 10 active links per case (`409 UploadLink.LimitReached`). Blocked while read-only |
| `GET /api/cases/{id}/upload-links` | `[{id, displayPrefix, createdOn, expiresOn, lastUsedOn, createdBy{id, displayName}, mine}]`, newest first, active links only; never the ticket or its hash. Same right as above (the creator, the owner while a member, the group's moderators, the community's admins, a system admin) |
| `DELETE /api/cases/{id}/upload-links/{linkId}` | `204`, idempotent. The same right as above: **the creator, or anyone who may add files to the case**, may revoke; a link of another case is `404 UploadLink.NotFound`. Allowed while read-only (it only ends access) |

**Audit** (ObjectType `UploadLink`, ObjectId the link id; never the ticket or its hash): `Created` (the creator; case id, displayPrefix, expiresOn), `Revoked` (case id, reason `User`, `CreatorDisabled`, `Recovery`; the actor is who did it), `Refused` (reason `Revoked`, `Expired`, `CreatorGone`, `CreatorCannotAct`, `CannotUploadToCase`; once per link and reason in five minutes; only for a link that exists).
What a link adds to a case is the creator's own audit entry (`ImageAdded`) with `"via": "upload link"` and `uploadLinkId` in the payload.

## 7x. Resumable chunked upload (built: UPRES1)

`POST /api/cases/{id}/images` is one request: a broken connection restarts a multi-GB upload from zero. The resumable upload sends the file in fixed-size **chunks**, can say which chunks it has, and checks the whole file at the end. The file is then stored by **the same code as the normal upload** (classification, thumbnails and tiles, the storage profiles and the STORE4 spool, the per-case limits, the audit), so a file that comes out of `complete` is the file a `POST .../images` of the same bytes would have made. Nothing here is for a browser yet (the web UI keeps the single `POST`); the first client is the slide converter (CONV3).

**Who may use it.** A cookie session (writes carry the usual origin check), an API token with `cases:write`, and an upload link (§7w) **for the link's case only**; never a device token. The routes are in `UploadLinkAllowedEndpoints.txt` and `ApiTokenEndpoints.txt`. The right to add files to the case (`UploadLinkAccess`, the check the normal upload makes) is asked again **at every call**, not only at the start: a write call (start excepted, chunk, complete) that finds it gone (the owner left the group, the case was withdrawn, removed or trashed) is answered as the normal upload would answer (`404`, `403`, `409 Case.InvalidTransition`) and **removes the upload's chunks**; the status read (`GET`) answers the same and deletes nothing (the sweep does). A blocked site (read-only mode) refuses the writes (`503 System.ReadOnly`).

**An upload belongs to its creator and its case**, not to the credential that started it. The creator's own cookie session, an `ipt_` token with `cases:write`, and **any live link of the same creator for the same case** may continue it (`GET`, chunk `PUT`, `complete`, `DELETE`). Another user, a link of another creator, and a link of another case get `404 Upload.NotFound` (the answer for an id that does not exist). A dead or revoked link cannot continue anything: its own sign-in refuses the request (`401 UploadLink.Refused`) before the upload is looked at. The upload lives its own time (`Files:UploadSessionHours`, 48 h) whatever the link lives (24 h), so a long batch goes on with a fresh link. The upload id is a random GUID and **is not a credential**.

| Call | What it does |
|---|---|
| `POST /api/cases/{id}/uploads` body `{fileName, size, sha256, parentId?, maxChunkBytes?}` | `201 {uploadId, chunkSize, chunkCount, expiresOn}`, `Location: /api/uploads/{uploadId}`. **`maxChunkBytes` (CHUNK1, optional, a positive whole number of bytes)** is a hint for a client behind a proxy that refuses large bodies (HTTP `413` on a piece): the session's `chunkSize` is the smaller of `Files:UploadChunkBytes` and the hint, **never below 1 MiB**. A hint of 3 MiB on an 8 MiB server gives 3 MiB; a hint above the server's size is ignored (the server's size wins); a hint **below 1 MiB is raised to 1 MiB** (no error: the client asked for the smallest piece); `0`, a negative number, text or a fraction is `400` (`Upload.ChunkHintInvalid` for zero and negative). No hint: the server's size, as before. **The client must use `chunkSize` from this answer** (a server older than CHUNK1 ignores the hint and answers its own size, so compare `chunkSize` with what was asked for). The size is fixed for the life of the session (kept in its manifest): chunk validation (`Content-Length`, index), the status read, `complete` and the sweep all use the session's size, never the setting, so a later change of `Files:UploadChunkBytes` does not touch a session that exists. The same call serves the upload-link route (`POST /api/cases/{id}/uploads` with an `ipu_` ticket). `GET /api/upload-limits` still tells the server's size (`chunkBytes`), not a session's. `sha256` is the SHA-256 of the **whole finished file**, 64 hex characters (either case). Checks, before anything is stored, with the normal upload's errors: `Image.FileNameInvalid`, `Image.TooLarge` (size over `Files:MaxUploadBytes`), `Case.TooManyImages`, `Document.ParentNotAFolderOfTheCase`, `Upload.QuotaExceeded` (stored or daily quota, for the declared size), `Upload.TooManyAtOnce` (429, the creator's slots, shared with the normal upload); and the new `400 Upload.SizeInvalid` (size below 1), `400 Upload.HashInvalid`, `413 Upload.PendingLimit` (what the user has declared in unfinished uploads would pass `Files:MaxPendingUploadBytesPerUser`, or 50 open uploads), `503 Upload.StorageFull` (all users' open uploads together would pass `Files:MaxPendingUploadBytesTotal`, or the disk would drop below the spool's `MinFreeBytes` for the declared size plus what other open uploads have declared and not written yet) |
| `PUT /api/uploads/{uploadId}/chunks/{index}` | body = the chunk's bytes, `Content-Type: application/octet-stream` (anything else: `415`), `Content-Length` **required** and equal to the chunk's length (`chunkSize`, the last chunk the rest), header `X-Chunk-Sha256: <hex>`. `204` when stored. The body is streamed to a temporary file and hashed while it arrives, then renamed into place (atomic). `409 Upload.ChunkHashMismatch` (nothing kept), `400 Upload.ChunkLengthInvalid`, `400 Upload.ChunkHashInvalid`, `400 Upload.ChunkIndexInvalid` (outside `0..chunkCount-1`), `408 Upload.ChunkTooSlow` (UPLOAD2: a request that has received **no byte for `Files:UploadChunkIdleSeconds`, default 30 s,** is ended at once, and so is one that does not keep up with 32 KiB/s (at least one minute allowed, the outer limit); nothing kept, the temp file is removed, the upload's lock and the user's slot are given back, so the client's retry of the same index and a following `complete` do not wait for the stalled request), `409 Upload.Busy` (complete or abort is running on this upload), `409 Upload.AlreadyCompleted`, `429 Upload.TooManyAtOnce`. **The same index again** is accepted whatever it holds (the same bytes: harmless; other bytes with their own hash replace the chunk). For an upload link, a first chunk that is neither a TIFF (also SVS) nor a zip is refused at once: `422 UploadLink.SlidesOnly`, the upload is removed |
| `GET /api/uploads/{uploadId}` | `{size, chunkSize, chunkCount, received: [indexes], expiresOn, completed, fileId}`: which chunks the server has (counted from the files on disk with the right length, so a server restart loses nothing). After `complete` `completed` is true, `fileId` is the stored file and every index counts as received |
| `POST /api/uploads/{uploadId}/complete` | checks all chunks are there (`409 Upload.Incomplete` with `missing`, the upload is kept) and that the disk has room to store the file beside its chunks (`503 Upload.StorageFull`, kept), streams them in order through the normal upload, **verifies the whole-file SHA-256 against the declared one** (`409 Upload.HashMismatch`, nothing stored, the upload is over) and answers `201` with the stored-file object (§7.4, with `sha256` and `kind`) like `POST .../images`. **Keep the `id` of that answer** (`fileId` in the status): it is the stored file, and a later status read says it again only until the upload expires. The upload is held alone until the commit is done: a second call meanwhile gets `409 Upload.Busy`, and the work runs on the application's own token, so a client or proxy that gives up the connection does not undo it: retry (after `Busy`) and the answer is the stored file. **Idempotent:** completing again returns the same file (`201`), never a second copy. A link refuses a non-slide here (`422 UploadLink.SlidesOnly`). **UPLOAD2:** when chunk requests of the upload are still running, `complete` waits up to 5 seconds for them to end before it answers `409 Upload.Busy` (a stalled one ends by itself after the idle time; another `complete` or an abort holding the upload is `Busy` at once). **What happens to the upload when `complete` is refused is a fixed list.** *Kept until it expires, so the call can be repeated (also with a new link):* `Slides.NotEnabled` (Slide Scan upload is switched off, §7y: switched on again, the same upload goes on), `Storage.*` (the store failed, `503`), `Upload.QuotaExceeded` (stored and daily), `Case.TooManyImages`, `UploadLink.Refused` (the link ended while the file was stored), `Upload.StorageFull`, `Upload.Busy`, `Upload.Incomplete`, and any code not named below. *Removed (nothing can cure them):* `Upload.HashMismatch`, `UploadLink.SlidesOnly`, `Image.Unreadable`, `Image.TooManyPixels`, `Image.TooLarge`, `Image.FileNameInvalid`, `Document.ParentNotAFolderOfTheCase`, a case or right that is gone. A refusal gives the bytes back to the day's quota either way |
| `DELETE /api/uploads/{uploadId}` | `204`; aborts and removes the chunks. Needs the owner only (taking own data away needs no right). `409 Upload.Busy` when a chunk or complete is running |

**Where the chunks live.** A temp area of its own, `Files:UploadSessionsFolder` (default `<Files:Root>/uploads`), beside the STORE4 spool and not inside it (the spool counts and sweeps everything under it for the write-behind uploads); it must not lie inside or contain the cache, the thumbnails, the spool or a storage profile root (a configuration that does is refused at start). One folder per upload **named by the upload id only** (owner-only, mode 0700/0600): a `manifest.json` (written to a temporary name and renamed; it holds the file name, size, whole-file hash, the owner and case ids, the chunk size and the expiry, **never in a log or a table**) and the chunk files. No database table. The state is the folder, so a restart loses nothing. **The hourly sweep** (at start and every hour, `UploadSessionSweep`) removes folders whose upload expired, that have no readable manifest and are older than an hour (a crash), whose case does not exist or was removed or trashed, whose owner does not exist or cannot act, or whose owner may no longer add files to the case (a folder without a manifest goes only when it holds nothing but the files this area writes); it also removes temporary files older than an hour and the chunks of an upload whose file is stored. A folder in use is left to the next run.

**Settings** (config only): `Files:UploadChunkBytes` (default 8 MiB, 1 to 64 MiB; a value outside stops the start), `Files:MaxPendingUploadBytesPerUser` (default two times `Files:MaxUploadBytes`), `Files:MaxPendingUploadBytesTotal` (default five times `Files:MaxUploadBytes`, all users together, `0` = off), `Files:UploadSessionHours` (default 48, 1 to 168), `Files:UploadChunkIdleSeconds` (UPLOAD2, default 30, 5 to 300: a chunk request with no byte for that long is ended), `Files:UploadSessionsFolder`, `RateLimiting:UploadChunks:PermitLimit` / `:Window` (default 1200 per minute per user, a bucket of its own: a 4 GB file in 8 MiB chunks is 512 calls). A session keeps the chunk size it was started with.

**Slots and slow clients.** Start, chunk and complete take one of the creator's upload slots (`Files:MaxConcurrentUploadsPerUser`, shared with the normal upload) while they run; a slow chunk is cut off by its time budget and gives the slot back, so a trickling client cannot hold the slots. Asking which chunks are there holds none. **Logs and audit:** a log line never carries a file name or a hash (the folder is the id); the file that results is the creator's own `ImageAdded` entry, with `via: upload link` and the link id when a link made the call.

## 7y. Slide Scan upload is switched on per community or group (built: WSI1)

A file that the server classifies as a slide (kind `Wsi`: a pyramid TIFF or SVS, a `.dzi.zip`) is stored only where **Slide Scan upload** is on. **Default: off.** The word in every user text is "Slide Scan"; `Wsi` stays the technical kind.

**MRXS and VSI count by file type (WSI2b).** They are not TIFF-based, so the app keeps them as plain files (no viewer, nothing else changes), but for this switch a new upload counts as a slide scan when its file name ends in `.mrxs` or `.vsi` (any case), or when it is a zip that holds a `.mrxs`/`.vsi` entry, a `Slidedat.ini` or `.ets` entries (entry names only, nothing extracted); it is refused with the same `403 Slides.NotEnabled` on every route below. A loose `.dat`, `.ini` or `.ets` file is not gated.

**The setting.** Community: on or off (a new community starts off). Group: `inherit` (default), `on` or `off`. The group's own value counts, else the community's. Stored in the settings JSON (no column; an absent property reads as off / inherit).

| Where | Call | Notes |
|---|---|---|
| Community, read | `GET /api/communities/{id}` | `slideScanUpload: true or false`, only for those who may edit the community (system admin, the community's admins); `null` for others |
| Community, write | `PUT /api/communities/{id}` with `slideScanUpload: true or false` | the community's one settings request: carries `version` (`409 Conflict.Concurrency` for a stale page, `400 Settings.VersionRequired` without), a request that leaves the field out does not touch it. The version moves like any settings save |
| Group, read | `GET /api/groups/{id}` and the answer of the settings save | `slideScan: {own, effective, community}`: the group's own value (`null`: inherits), the value that counts, the community's own value |
| Group, write | `PUT /api/groups/{id}/settings` with `slideScan: "inherit" or "on" or "off"` | any other text `400 Settings.SlideScanInvalid`. Same version rule. **A group moderator may only take it away from the group**: `inherit` or `off`, never `on`, and never a change that would raise the value that counts (for example `inherit` where the community is on and an admin set the group `off`): `403 Authorization.Forbidden`, and then nothing of the request is saved. The community's admins and system admins set all three, so the opt-in `on` for a group, which has an effect only while the community is off, is theirs. **A moderator who set `off` while the community is on cannot undo it** (`inherit` would raise the value): only an admin can |

Audit: the community change is a community `Edited` entry with the field `SlideScanUpload` (`On`/`Off`); the group's is `SlideScanChanged` (old, new). The one-time update below writes no audit entries.

**What it gates.** Every route that stores a new file reads the setting **when it is called**, never at the start of something longer, so switching it off works at the next call:

| Route | Off means |
|---|---|
| `POST /api/cases/{id}/images` (browser, API token, e-mail import) | after the content classified the file as `Wsi`: the stored file is removed again, the day's quota is given back, `403 Slides.NotEnabled`. Pictures and other files are not affected |
| upload link (`ipu_`): `POST .../images` | refused before the body is read (a link only ever uploads slides): `403 Slides.NotEnabled`. The link is **not** revoked: every use gets `403 Slides.NotEnabled` and it works again when the setting is switched back on (revoking exists for a leaked link: `DELETE .../upload-links/{linkId}`) (use `slideUploadEnabled` in `GET /api/upload-link/self` to know before the first chunk) |
| `POST /api/cases/{id}/upload-links` | no link is made: `403 Slides.NotEnabled` |
| chunked upload through a link: start, every chunk, complete | `403 Slides.NotEnabled` at the call (start: no session is made; chunk: nothing is written; complete: nothing is stored, no quota is counted). **The session is kept** until it expires (`Slides.NotEnabled` is on the KEEP side of the list in §7x) and goes on when the setting is on again |
| chunked upload by the creator's own cookie or token | start and chunks are accepted (the content, not the name, says whether it is a slide); `complete` refuses a file that classifies as `Wsi` exactly like the browser upload and **keeps the session** |

Existing slides stay viewable, downloadable, deletable, and keep their tiles. Nothing is checked when a file is read, moved or deleted, and the setting changes nothing already stored. The code is stable (`Slides.NotEnabled`, `403`); the plain message is "Slide Scan upload is not switched on for this community or group. Ask your administrator." Not gated, on purpose: the legacy import and its re-runs, the admin file reclassification (`File` to `Wsi` of an existing file), the dev/demo seed (they store no new upload; the import never writes the setting).

**Imported slides.** The legacy import stores no `Wsi` (only `Image`, `File`, `Folder`, `ExternalSlide`); old slides become `Wsi` when `reclassify-files --apply` runs. That command switches Slide Scan upload **on** for the community of every document it changes to `Wsi`, **only where the setting was never set** (the JSON property is absent: an explicit on or off is never touched), moves the community's settings version and writes one audit entry per community (`SlideScanSwitchedOn`, via `CLI`, with the operator); it prints the number of communities switched on. A dry run switches nothing.

**One-time update.** The migration `WSI1SlideScanSettings` (Sqlite and Postgres, one set-based statement) switches the setting **on for every community that already holds at least one stored `Wsi` file in a live case of one of its groups** (a case that is not removed and not in the trash; a `Wsi` document with its file row), and moves the version of those communities' settings. It touches **only a community whose property is still absent**: a value an administrator already set (for example on a database that ran this branch earlier) is never overwritten. Every other existing community, and every new one, starts off. After the update an administrator switches it on for any community that uses slides but held none yet.

## 7y2. Show case type and show subtitle, per community with a group override (built: CFIELD1)

Two switches decide whether the case wizard and the case edit form offer a **case type** and a **subtitle**. Default: on. When one is off the field is not shown when creating or editing a case; the value a case already has stays and is shown in the case view. Only the forms change, not the server: a client that sends a case type or a subtitle anyway (the mobile app, an API client) is not refused and nothing is ignored, cleared or rewritten, and a case created without a case type simply has none (case type was never required). Stored in the settings JSON (no column, no migration; an absent property reads as on / inherit).

**The setting.** Community: on or off. Group: `inherit` (default), `on` or `off`. The group's own value counts, else the community's.

| Where | Call | Notes |
|---|---|---|
| Community, read | `GET /api/communities/{id}` | `showCaseType`, `showSubtitle` (`true`/`false`), only for those who may edit the community; `null` for others |
| Community, write | `PUT /api/communities/{id}` with `showCaseType` and/or `showSubtitle` (`true`/`false`) | the community's one settings request (version rule as everywhere: `409 Conflict.Concurrency`); a field left out is not touched |
| Group, read (wizard, mobile app) | `GET /api/groups/{id}` | **`showCaseType`, `showSubtitle`: the effective values, already resolved** (booleans, always present); clients do not resolve the inheritance. `caseFields: {showCaseType: {own, effective, community}, showSubtitle: {...}}` is the same for the settings page (`own`: the group's value, `null` inherits; `community`: what inherit comes to) |
| Group, write | `PUT /api/groups/{id}/settings` with `showCaseType` and/or `showSubtitle`: `"inherit"`, `"on"` or `"off"` | any other text `400 Settings.CaseFieldInvalid` (nothing of the request is saved). Same version rule. Whoever may edit the group settings (moderators included) may set both. The answer carries `caseFields` |
| Case, read | `GET /api/cases/{id}` | `showCaseType`, `showSubtitle`: the effective values of the case's group, so the edit form needs no second request |

Audit: the community change is an `Edited` entry with the field `ShowCaseType` / `ShowSubtitle` (`On`/`Off`); the group's is `CaseFieldChanged` (field, old, new).

**Notifications.** In a group where the case type is hidden, a person's case-type ("method") filter lets every case pass (there is no case type to filter on); the body-site filter is unchanged. The AI assist input and the mail subjects keep their own rules (a hidden field is just empty).

## 7z. Developer > Errors: the server's error log (built: ERRLOG1)

The web host stores its **Error and Fatal** log events (and unhandled exceptions of the request pipeline) in the table `ErrorLogEntries`. The page `/dev/errors` ("Developer > Errors" in the sidebar) is for the **Developer role only** (an administrator is not one by being one; the route answers "not found" to everyone else, the endpoints `403` / `401`). Desktop only.

| Call | Answer |
|---|---|
| `POST /api/errors/search` `{level?: "Error" or "Fatal", text?, from?, to?, page, pageSize}` | `{items: [{id, occurredOn, level, message, exceptionType, requestMethod, requestPath, count}], page, pageSize, totalCount}`, newest first. `text`: part of the message, the exception type or the path (case-insensitive, at most 100 characters). `from` included, `to` excluded. `400 ErrorLog.InvalidLevel` for any other level. |
| `GET /api/errors/{id}` | the row plus `stackTrace` (inner exceptions included), `traceId`, `userId` (null when nobody was signed in, or the account is gone), `appVersion`. `404 ErrorLog.NotFound` |

**What a row holds, and what it never holds.**
- `message`: for an event of this application (logger category `iPath.*`) the rendered log message, after the existing message-payload redaction; for any other source (the framework, a library) the **unrendered message template**, never its property values (the Wolverine failure line is rendered: its payload is already a type name). Then masked: e-mail addresses become `[email]`, runs of seven or more digits (also split by single spaces, dots or dashes; GUIDs stay) become `[number]`. At most 4096 characters, cut with a marker after the masking.
- `stackTrace`: for the exception and every inner exception (an `AggregateException`'s too) its type, then its text, then its stack trace; masked the same way, at most 16384 characters. The **text** (`Exception.Message`) is stored only for the exception types of this application (assembly `iPath.*`) and a short list of framework types with fixed texts (`InvalidOperationException`, `NotSupportedException`, `NotImplementedException`, `TimeoutException`, `OperationCanceledException`, `TaskCanceledException`, `ObjectDisposedException`, `ArgumentNullException`, exact types only); every other type (parse, argument, key, IO, JSON, URI, third-party) is stored as its type name alone, because its message can hold a value somebody typed ("The input string 'x' was not in a correct format"). A **database exception** (Postgres, Sqlite, MySql) is described by its type, error code, SQLSTATE, constraint and table names **only**: never its message, `Detail`, `Hint`, `Where` or `Data`, which can carry the key value of a unique violation. An exception's `Data` dictionary is never read.
- `requestMethod` and `requestPath`: the **route template** of the endpoint that matched (`/api/cases/{id}`, a parameter that names a secret shows as `{token}`), or the fixed text `(unmatched)`. Never the raw path, the query string, a body, a header or a cookie. The one rule is `ErrorLogRequestPath`.
- Never written: request bodies, headers, cookies, tokens, the query string.

**Caps.** The same error (level, message, stack trace) within a minute of the row that stored it only raises that row's `count`. **Not stored at all** (and no part of the 20-a-minute budget): a client that went away (a cancelled request, an aborted upload, a request body that ended early, a reset connection) and, inside a request, the conflicts the API answers as 409 (unique-key and foreign-key violations, concurrency conflicts). At most 20 new rows per clock minute (`ErrorLog:MaxRowsPerMinute`, 1..600); the rest are counted in one summary row of that minute ("The error log row cap for this minute was reached…"), together with what the full in-memory queue refused (`ErrorLog:QueueCapacity`, default 1000). Writing happens off the request path (bounded queue, one background writer); a failing write is reported on the console only and never reaches a request. The table keeps at most **20,000 rows** (`ErrorLog:MaxRows`, the newest; about 400 MB at the largest row): when the writer starts a new minute it deletes the oldest rows beyond the cap, and the daily cleanup does the same. New errors are never refused because of the cap: the oldest go instead. The retention setting is therefore an upper bound: in a storm the oldest rows can go sooner than 30 days.

**Retention.** The daily cleanup (`ErrorLogRetention`) deletes rows older than the system setting `errorLogRetentionDays` (30 by default, 7..365; Admin > System > Settings) and beyond the row cap (20,000), and clears `userId` where the account is gone (the table has no foreign key). The table is **not** in `case.json`, the legacy import or any export; the command-line hosts (import, reclassify, move, create-admin, seed, grant-role, codegen, database commands) have no sink and never write to it.
