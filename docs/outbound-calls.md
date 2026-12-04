# Outbound connections of the iPath server

What the server connects to on its own, which of them are **off until someone switches them on**, and where each is documented. This list starts with PUSH1 (3 Dec 2026); older calls are listed from their own sections,
not exhaustively verified here. A reviewer checks it against the code: the one place that opens each connection is named.

| Connection | Host | Off by default? | Documented in | Code |
|---|---|---|---|---|
| **Push (Firebase Cloud Messaging), PUSH1** | `fcm.googleapis.com` (`POST /v1/projects/<project id>/messages:send`) **and** `oauth2.googleapis.com` (`POST /token`, the OAuth2 token for the service account) | **Yes.** Nothing is called until an admin switches push on and enters the key (Administration > System > Push); with push off there is no outbound call and no stored token (the dispatcher may still see a bell row go by: before the first read of the settings, and again after each 60 s expiry, it looks the state up once; it queues nothing and calls nothing) | admin area (2FA), or `Push__Fcm__ProjectId` / `Push__Fcm__ServiceAccountKeyFile` as the fallback for the values; the switch only in the admin area | `FcmPushSender` (the only code that calls these hosts) |
| Outgoing mail | the SMTP server of the mail settings | needs a server | `deploy/RUNBOOK.md` (mail) | the mail sender |
| Mail import | the IMAP server of a mailbox | no mailbox, no call | `deploy/RUNBOOK.md` (EMAILIN1) | the mail import |
| Google and OpenID Connect sign-in | `accounts.google.com`, the provider's authority | no provider, no call | `deploy/RUNBOOK.md` (sign-in) | the authentication handlers, `SignInProviderCheck` |
| Google Drive storage | Google's Drive API | only a storage profile of that type | `deploy/RUNBOOK.md` (STORE1) | the Drive storage type |
| Case assist (AI) | the configured providers | off until a system admin switches it on | `deploy/RUNBOOK.md` (AI1a, AI1b) | case assist |
| Telemetry (OTLP) | the collector named by `OTEL_EXPORTER_OTLP_*` | off unless `OpenTelemetry:Enabled` | `deploy/RUNBOOK.md` (telemetry) | OpenTelemetry setup |

## Push (PUSH1): exactly what is sent

- **Hosts, fixed in code:** `https://oauth2.googleapis.com/token` and `https://fcm.googleapis.com/v1/projects/<project id>/messages:send`. The token address inside a service-account key file is **not** used, the project id is validated
  (4 to 40 lowercase letters, digits, hyphens) where it is saved and where it is read from the configuration, redirects are not followed, the timeout is 5 seconds, there is no retry. (The brief spoke of one new host; Google's service-account
  sign-in needs the second one, the same one the official `Google.Apis.Auth` package would call.)
- **To `oauth2.googleapis.com`:** a signed JWT (the service account's e-mail, the one scope `https://www.googleapis.com/auth/firebase.messaging`, the audience above), signed with the key; nothing about iPath.
- **To `fcm.googleapis.com`:** the access token, the phone's registration token, and `{"kind", "id"}` of a bell row: the kind of the event (for example `TaskProposed`) and the id of the bell row. **Never** a title, name, group, body site, count or text.
- **From the phone (not the server):** an app built with `google-services.json` talks to Firebase (`firebaseinstallations.googleapis.com`, `fcmtoken.googleapis.com` and Google's FCM connection `mtalk.google.com`) to get its registration token and to receive messages. Firebase auto-init is **off** in the manifest (`firebase_messaging_auto_init_enabled`, `firebase_analytics_collection_enabled` false), and the app calls `register()` (which turns it on) only when the server says push is on and the phone's notification permission is granted; with push off the phone does not contact Firebase. A build without the file has no Firebase at all. (The host names are Firebase's documented ones, not observed here.)
- **When:** after a bell row has committed, for each active phone of its owner that registered a token, at most one push per phone per 10 seconds.
