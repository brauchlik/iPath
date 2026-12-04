# apps/mobile: the iPath app (Capacitor, Vue 3 + TypeScript)

The mobile app (MOB2: online, MOB3: offline copy; Android first). Pages ship inside the app; it signs in with a **device token** (`Authorization: Bearer`) from a pairing code
made on the web page "My devices" (ADR 0002, `docs/api-for-ui.md` 7m). Plan: the MOB2 brief (project archive) and the mobile plan outside the repo.
The folder is not part of the server image (see `.dockerignore`) and is built and tested on its own, see [docs/repo-layout.md](../../docs/repo-layout.md).

## Layout

| Path | What |
|---|---|
| `src/platform/` | The one small interface to the native parts (`types.ts`): secure storage (Keystore on Android, Keychain on iOS), the QR scanner (camera preview in the app's own screen, `jsqr`, no Google scanner), the app lifecycle, the encrypted database (SQLCipher through `@capacitor-community/sqlite`), private image files, the phone's own unlock (biometrics/PIN). `capacitor.ts` is the phone, `web.ts` a browser stand-in for tests (token and an in-memory sql.js database, both gone with the page) |
| `src/offline/` | The offline copy (MOB3): schema and store (SQL once, over the platform's database), the sync engine (docs/api-for-ui.md 7n, ADR 0003), scheduler (one sync at a time, 429 back-off), outbox with the app's comment ids, image cache and vault (AES-GCM files), the lock and wipe rules (`manager.ts`, `policy.ts`) |
| `src/session/` | Pairing text (QR / typed), redeem call, the pairing in secure storage, the connection state (ready, removed, expired, too old, terms, unreachable), app version check |
| `src/live/` | The live stream read with `fetch` (EventSource cannot send headers) and its rules for a flaky link: closed in the background, back-off, `replaced`, 429, 503; a `counts-reset` (memberships changed, or only the read state: mark-read raises it too) makes the copy fetch the group list, with a debounce and a random delay of up to 3 s (`offline/followUp.ts`), and store it and sync only if the list changed, syncs at least 60 s apart (`offline/minInterval.ts`, `offline/groupList.ts`, `manager.onCountsReset`) |
| `src/data/` | The one data layer between screens and server: the copy first, the server behind it (`offlineData.ts`, lists in `localLists.ts`); network-only when the copy is not open |
| `src/screens/` | Pair, home, list, case (with the viewer), status, settings, open-source licences (APPLIC: `THIRD-PARTY-NOTICES.md` of the repository root, read at build time into the screen's own chunk). With a file open the case screen is the web's image page on a phone (VIEW1-APP): the viewer, then "This image" (that file's comments, the box, and for a slide the "Save view with comment" box, ticked) as a section under the strip, then "Other comments" read-only; full screen has no comment box. The outbox row keeps a slide comment's area and 150 px picture (`outbox.view_region`, schema version 2) |
| `src/notices/` | Local system notifications while the app runs (MOB8): the live stream's new bell row (id and kind) becomes "New task" / "3 new comments" (kind and count only, never case text), one Android channel, `@capacitor/local-notifications`, the permission asked once when the stream is first up, the "Notifications on this phone" switch (secure storage). The screens `TasksScreen` (My tasks: Accept, Decline, Return) and `NotificationsScreen` (the bell list) are online only |
| `e2e/` | Smoke and screen tests against a stand-in server (`e2e/stub.mjs`) on private ports |
| `android/` | The Android project (Capacitor 8.6.2, AGP 8.13.0, Gradle 8.14.3, compileSdk/targetSdk 36, minSdk 24) |

**Sharing with `ui/`:** no npm workspace. The app imports shared components, the API client and helpers from `ui/src` by the path alias `@ui` (Vite alias and tsconfig
`paths`) and has its **own lockfile**. Packages the shared files import are resolved from this folder's `node_modules` (`resolve.dedupe`). Where a phone screen needs
another layout or behaviour, the shared component in `ui/` has a prop for it (`CaseListRow` `phoneLayout`, `CaseList` `loader` / `noDrafts`, `CaseDiscussion` `phone` / `post`),
and the API client has a transport (`ui/src/api/transport.ts`: server address and token header; the web UI keeps the defaults).

## Commands

```
npm ci                 # own lockfile
npm run lint           # i18n check, eslint, vue-tsc
npm test               # vitest: platform interface, store, sync engine, scheduler, outbox, image cache, lock and wipe rules, data layer, pairing, connection, stream and back-off, token handling
npm run build          # production web build (dist/)
npm run e2e            # Playwright: Chromium (all specs, the stand-in server speaks the real sync contract) and WebKit (smoke, incl. reading the copy offline); builds an "e2e" mode app and starts the stand-in server, ports 5391 and 5392
npm run e2e:real       # Playwright, Chromium, against the REAL Api (e2e/real: Sqlite + seed-dev, ports 5791 and 5392); `e2e:real:noslash` runs it with App:PublicBaseUrl without a trailing slash
npm run apk:debug      # (also android:debug) "debugapk" web build (tester settings on) + cap sync + debug APK
npm run apk:release    # production web build + cap sync + assembleRelease (unsigned: there is no release key here)
npm run android:sync   # production web build + cap sync only
```

`e2e/real/realserver.spec.ts` (MOB7B) pairs the app with the real Api through a made-up public https host: Playwright's `page.route` sends the page's requests for that host to the Api on its local port
(`route.fetch`, the answers untouched), as the deployment's proxy does, so the addresses the server hands out and the origin the app talks to agree, as on a phone. It needs the .NET SDK (see
[docs/testing.md](../../docs/testing.md)) and runs on its own, never with the smoke tests. In the test builds (the "e2e" mode and the debug APK) a tile whose picture cannot be shown names the reason
(`no address`, `address refused`, `HTTP <status>`, `network error`, `cache`) and the settings screen shows the last one; a production build has neither (`src/diagnostics/pictureDiagnostics.ts`).

The "e2e" build mode (`VITE_IPATH_ALLOW_HTTP=1`) is the only one that lets the app pair with a plain-http server; a production build accepts https only.
`npm run e2e` needs Playwright's browsers (`npx playwright install chromium webkit`); one test needs the `vips` command line and is skipped without it.

On a Linux host WebKit usually cannot start (missing system libraries) and `vips` is not installed: run the WebKit smoke, and the Chromium project with `libvips-tools`, in Playwright's
container image with the whole worktree mounted (the app imports `../ui`). The commands are in the "Linux" section of [docs/testing.md](../../docs/testing.md).

## Android debug APK

Needs JDK 21 (`JAVA_HOME`), the Android SDK (platform 36, build-tools 35 or 36) and a git-ignored `android/local.properties` with `sdk.dir=C:/path/to/Android/Sdk`.

```
npm ci
npm run android:debug
```

The APK is `android/app/build/outputs/apk/debug/app-debug.apk`, signed with the SDK's debug key. **There is no release key here** and the build never creates one. Before the first
release build see the MOB2 report (project archive) ("not done").

### On Linux: the build container

A Linux machine needs neither JDK, Android SDK nor Node 22 on the host: a rootless Podman container has all three (`container/Containerfile`: JDK 21, Node 22, Android SDK platform 36 and
build-tools 36.0.0, all pinned, downloads checked by hash). One command from anywhere in the repository:

```bash
apps/mobile/scripts/apk-container.sh debug      # "debugapk" web build + debug APK
apps/mobile/scripts/apk-container.sh release    # production web build + UNSIGNED release APK (no key in the container)
apps/mobile/scripts/apk-container.sh image      # only build the image
```

The first run builds the image (about a minute), the first APK takes about two minutes more; later runs reuse the Gradle and npm caches in the named volumes `ipath-android-gradle` and
`ipath-android-npm`. The whole repository (worktree) is mounted, because the app imports `../ui`, and `npm ci` runs inside the container. No port is published; the container
needs internet access for the npm and Gradle downloads on its first run. The container runs as the calling user (`--userns=keep-id`), so the files it writes are yours.
The finished APK is copied to `apps/mobile/apk-out/` (git-ignored) as `ipath-<version>-<debug|release-unsigned>-<short commit>[-dirty].apk` (`-dirty`: uncommitted changes in the tree),
and its path is the last line printed. Set `IPATH_ANDROID_IMAGE` to use another image tag after changing the Containerfile (bump the tag, `:1` is the default).

**App version.** Change the app's version only in `package.json` (`version`, `X.Y.Z`, minor and patch below 100): `android/app/build.gradle` takes `versionName` from it and derives `versionCode` as major*10000 + minor*100 + patch (0.2.7 gives 207), and `npm run lint` fails on a literal in `build.gradle`.

**Push notifications (optional, PUSH1).** If the Firebase client configuration `google-services.json` exists, `apk-container.sh` builds with it (debug and release). The file is never in a repository: the script reads `~/.config/ipath/firebase/google-services.json` (or the file named by `IPATH_GOOGLE_SERVICES_JSON`), checks it on the host (valid JSON, a client entry), mounts it read-only into the container, copies it to `android/app/google-services.json` after `npm ci` and just before Gradle, and removes the copy again when the build ends. Without the file the build still works and push is off; `IPATH_NO_FIREBASE=1` builds without it even when it exists. The server's FCM key is not part of any build (an administrator enters it in the admin area).

**Test server with its own certificate (debug only).** Set `IPATH_DEBUG_TRUST_CERT=/path/to/example.org.pem` (a PEM or DER certificate file) before `apk-container.sh debug` or `npm run android:debug`: the debug APK then also trusts that one certificate (generated into `android/app/build/` by `android/app/build.gradle`, never committed), while a release APK never carries extra trust (every non-debug variant runs `verify<Variant>StrictTransport`, which fails the build if it does). The Android WebView matches the host name only against the certificate's subject alternative names (not the CN), so the certificate must list the test server's host name there.

### Push with the app closed (PUSH1, optional): building with `google-services.json`

Push (Firebase Cloud Messaging) is optional. A build **without** the file is a normal build with push off: it builds, runs and shows the live banner and the app's own notifications while it
runs. A build **with** the file can also be woken by the server when the app is closed, if the installation's admin switched push on (Administration > System > Push) with the key of
the **same Firebase project**. The published iPath app carries the iPath project's file, so an installation that uses the published app needs that project's key.

- `google-services.json` is **never committed** (it is git-ignored in `apps/mobile/.gitignore` and `android/.gitignore`; a test checks `git check-ignore`). It lives on the build machine outside every repository.
- The build copies it to `apps/mobile/android/app/google-services.json` just before Gradle runs and deletes that copy when the build is done (the build container does this for the APK build). With the
  file present, `android/app/build.gradle` applies the `com.google.gms.google-services` plugin (the plugin's classpath is in `android/build.gradle`, version 4.4.4); without it the plugin is skipped and
  Gradle prints "this build has push notifications off".
- The server's key (the service-account JSON) never touches the build machine: it is entered in the admin form of the installation that sends.
- **Phone-side Firebase hosts.** A build with the file contacts Firebase (`firebaseinstallations.googleapis.com`, `fcmtoken.googleapis.com`, `mtalk.google.com`) only after `register()`: the manifest turns Firebase auto-init off (`firebase_messaging_auto_init_enabled`, `firebase_analytics_collection_enabled`), and the app registers only when the server's `GET /api/devices/self` says `pushOn` and the notification permission is granted. See `docs/outbound-calls.md`.
- Package name `org.ipathnetwork.app` is the one the Firebase Android app must be registered with.
- Nothing else changes in the build: `@capacitor/push-notifications` is a normal dependency (`npm ci`, `npx cap sync android`, already committed), the manifest replaces the plugin's messaging service by the app's own
  (`IPathMessagingService`, which shows "New task in iPath" / "New activity in iPath" and nothing else while the app is closed), and `WAKE_LOCK` is no longer removed from the merged manifest.

## Security rules the code keeps

- The token lives only in Keystore-backed secure storage and in memory while the app runs; never in the web view's storage, a URL, a log or an error text (tests check each).
- Every request, image, tile and the live stream carry the header (`transport.ts`, `MediaImage`, OpenSeadragon `ajaxHeaders`, `FetchEventStream`); a small fetch wrapper adds it to calls to the
  paired server's own address that lack it (geotiff-tilesource reads a TIFF twice and sets headers on one read only) and never touches another host.
- https only; the server address comes from the pairing code and is shown before pairing; one server per app; "Unpair" removes only this device (`DELETE /api/devices/self`) and deletes local data.
- Comment drafts stay in memory; a comment that is sent waits in the outbox of the encrypted database. No case text, token or key in the web view's storage (a test checks the source).
- The offline copy: SQLCipher database (key made on first use, held by the plugin in Keystore/Keychain; the plugin's encryption switch is on for both platforms, so it cannot open a plain file), images as AES-GCM files with a key in secure storage, slides never stored, full images about a week, one size cap. Wiped when the device is removed or expired, on unpair and "remove from this phone"; locked (unreadable) after 30 days without a sync or when the server refuses the device, until a sync confirms it; **wiped by the app itself after 90 days without a successful sync** (`policy.selfWipeDays`, by the highest time seen: a clock that jumps back or a damaged date only locks; warning from day 76 in the freshness bar and on the lock screen; the wipe goes through `manager.wipeData` and ends the pairing, and the pairing screen says why, `wipenotice` in secure storage holds only whether unsent comments went too); optional app lock with the phone's unlock.
- The web build writes `build-kind.txt` (production, debugapk, e2e) into its output; `scripts/build-apk.mjs` and a Gradle check on `preReleaseBuild` refuse a release made from anything but the production build, and the lock-after and self-wipe settings of a test build can only shorten the 30 and 90 days.
- The `Device.Refused` lock is app level (the database stays openable with its key, the lock hides it and drops memory): a rooted phone is outside what the lock protects.
- Release builds set FLAG_SECURE (no screenshots, no recent-apps thumbnail); the debug APK does not, so a tester can take screenshots. Backups and device transfer are excluded.
- Test-only settings (`__DEBUG_TOOLS__`: the lock-after-minutes and self-wipe-after-minutes fields, `components/DebugSettings.vue`, imported only in a branch that is false in the production build) exist in the development, e2e and debug-APK builds, never in `npm run build`.
