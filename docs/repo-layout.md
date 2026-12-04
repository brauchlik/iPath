# Repository layout

| Folder | What lives there |
|---|---|
| `src/` | The server (ASP.NET Core API and its libraries); `iPath.slnx` lists the projects |
| `ui/` | The web UI (Vue, Vite); has its own `package.json` and `package-lock.json` |
| `test/` | .NET tests and the test server |
| `deploy/` | Deployment files, runbook, publish script; `deploy/demo/` the demo host (reset script, override file) |
| `docs/` | Documentation: ground rules, ADRs, API notes, testing, design (principles, mockups). Sprint briefs and reports are not kept here (see [ground-rules.md](ground-rules.md)) |
| `apps/mobile/` | The mobile app (Capacitor, Vue; MOB2). Own `package.json` and lockfile, see its README |
| `apps/desktop/` | Reserved for the desktop app (later) |
| `apps/slide-converter/` | The slide converter (Photino desktop app, .NET). Own solution, own packages and version, not in `iPath.slnx`; see its README |
| `tools/` | Repository scripts: `check-private-strings.sh` (see [check-private-strings.md](check-private-strings.md)), `check-doc-links.sh` (relative links and `docs/...` paths in the Markdown files must exist) |

The server image (`Dockerfile`) is built from `src/` and `ui/` only; `apps/` is excluded by `.dockerignore`.

## Release tags

One tag per part, so each part is released on its own:

- `server-vX.Y.Z`: the server, with the web UI built into it
- `web-vX.Y.Z`: only if the web UI is ever released apart from the server
- `mobile-vX.Y.Z`: the mobile app
- `desktop-vX.Y.Z`: the desktop app
- `slide-converter-vX.Y.Z`: the slide converter (`apps/slide-converter`); released by hand on GitHub Releases, see `apps/slide-converter/RELEASING.md`

No tags are created by this layout; the scheme is the rule for when releases start.

## Versions and tags

Each part keeps its version in one file, and a tag is made only when that file already says the tag's `X.Y.Z`:

| Part | Where the version is set | Shown |
|---|---|---|
| Server (with the web UI) | `<Version>` in `Directory.Build.props` (plain `X.Y.Z`, no commit suffix) | `GET /api/version` (`apiVersion`) and the anonymous `GET /health` |
| Mobile app | `version` in `apps/mobile/package.json` (`X.Y.Z`, minor and patch below 100); `android/app/build.gradle` reads it: `versionName` = the text, `versionCode` = major*10000 + minor*100 + patch | the app's settings and status screens; the APK |
| Slide converter | `<Version>` in `apps/slide-converter/Directory.Build.props` (`X.Y.Z`) | the program's assembly version (set by pack.sh) and the release |

`npm run lint` in `apps/mobile` fails when `build.gradle` has a literal `versionName` or `versionCode` again.

## CI

There is no CI today. The rule for a later CI: it builds and tests per folder, and a change under one folder runs only that folder's jobs (`src/` and `test/` for the server, `ui/` for the web UI, `apps/mobile/`, `apps/desktop/`, `apps/slide-converter/`).

## Shared code

`apps/mobile` shares components, the API client and helpers with `ui/` without copies (decided in MOB2): **no npm workspace**. The app imports from `ui/src` by a path alias (`@ui`: Vite alias and tsconfig `paths`) and keeps its own lockfile; `ui/`'s build, `dev.ps1` and the Dockerfile are unchanged. Where a phone screen needs another layout, the shared component gets a prop for it. See `apps/mobile/README.md`; a root workspace was considered and not added (the app keeps its own lockfile).
