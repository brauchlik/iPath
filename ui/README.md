# iPath UI

The browser UI of iPath: Vue 3 (`<script setup>`), TypeScript (strict), Vite, vue-router and vue-i18n. No component library and no
state library; the CSS tokens and breakpoints come from the design mockups `08-landing-home.html` and `05-login.html` (phone ≤ 560 px, tablet ≤ 960 px), light
and dark follow the system setting (`prefers-color-scheme`).

Iteration 1 (sprints U1, U1.1): the public landing with sign-in and (sample) news, registration on a page of its own, "check your
mail", the confirm-email link, the home page after sign-in with the pending applications, and the developer tools `/dev`.

UI P1: the signed-in shell (sidebar with "my groups"; a rail on the tablet, a ☰ drawer on the phone), the case list per group
(`/groups/{id}`, `?page=`), and the case view (`/cases/{id}`: facts, description, gallery with a full-screen viewer, discussion
with a comment form). Anything the API answers with 404 shows the ordinary "page not found" at the same address. `LegacyHtml`
descriptions pass the server's allow-list once more in the browser (DOMPurify) before `v-html`; terms are rendered as Markdown
(markdown-it with raw HTML off, then DOMPurify).

## Requirements

Node 22 or newer (`engines`). Tested on Node 26; on Node 22 LTS expected to work, not tested. `npm test` needs no flags: on Node 25+ the
Vitest config turns off Node's own Web Storage (`--no-experimental-webstorage` for the test workers) so jsdom's `localStorage` is used.

## Start everything: `dev.ps1` (repo root)

Needs PowerShell 7, the .NET 10 SDK, Node 22+ with npm, and Podman.

```powershell
./dev.ps1          # -Fresh: empty development database; -Demo: also run seed-demo (once DEMO1 is merged); -DryRun: only print the plan
```

One script does everything, including the UI packages. Ports can be moved with `-ApiPort`, `-UiPort`, `-MailpitSmtpPort`, `-MailpitHttpPort` (a second checkout).

The script

0. checks that ports 5080 and 5173 are free; if not it stops with "stop the running stack first (Ctrl+C in its window)" and never kills anything. Then it compares a hash of
   `ui/package-lock.json` with `ui/node_modules/.ipath-lock-hash` and runs `npm ci` when the stamp is missing or different or `node_modules` is damaged (after a merge that added packages, nothing to do by hand);
1. starts a Mailpit container (`ipath-mailpit`, SMTP 1025, web 8025) unless a Mailpit already answers on 8025;
2. builds the Api and runs `seed-dev` (idempotent: a confirmed admin with the roles Admin and Developer, the default community "iPath" open for registration, terms v1);
3. starts the Api in Development on `http://localhost:5080` with Sqlite (`ui/.dev/ipath-dev.db`) and
   `App__PublicBaseUrl=http://localhost:5173/` (without that, every POST through the proxy is refused with `403 Request.CrossOrigin`,
   and the mail links would point at the Api);
4. starts Vite on `http://localhost:5173`, which proxies `/api` to the Api (`vite.config.ts`, B1's settings: only `target`);
5. prints a summary (the URLs, which seeds ran, whether the packages were reinstalled). **Ctrl+C** stops the Api, Vite, and the Mailpit container if the script started it.

The seeded admin's email, user name and password are `Seed:Admin:*` in `src/iPath.Api/appsettings.Development.json`. A development
database seeded before U1.1 keeps its admin without the Developer role (seed-dev never changes an existing account); add it with
`dotnet run --project src/iPath.Api -- grant-role admin@ipath.localhost Developer`, or start again with `-Fresh`.

## Developer tools: `/dev`

Only for accounts with the Developer role (others get "page not found"; the entry is in the avatar menu). Plain tables on the
existing API, desktop only: the default community's applications with **Grant**, users (search, give/take Admin and Developer,
lock/unlock), and the mail queue. The server checks every call; a refusal shows as a notice (for example "needs the Admin role").

## Commands (in `ui/`)

| Command | What it does |
|---|---|
| `npm run dev` | Vite dev server (needs the Api on 5080, see above) |
| `npm run lint` | the key check, ESLint, and `vue-tsc` (type check) |
| `npm run build` | the key check, `vue-tsc`, and the production build into `dist/` |
| `npm test` | Vitest (API wrapper, password rules, error messages, language choice, link fragment, key check) |
| `npm run e2e` | Playwright in Chromium and Firefox (`npx playwright install chromium firefox` once) |

`npm run e2e` starts its own Api (fresh Sqlite file in `e2e/.run/`, built into `artifacts/e2e/` at the repo root, `seed-dev`, port 5090) and its own Vite (port 5183), so it can
run next to `dev.ps1`; `IPATH_E2E_API_PORT` and `IPATH_E2E_UI_PORT` move the pair (two runs at once, e.g. from two worktrees). It uses a Mailpit on 8025 if one runs, otherwise starts one with Podman and removes it afterwards.
Screenshots for the design review: set `IPATH_SCREENS_DIR` to a folder outside the repo and run
`npx playwright test screens --project=chromium`.

## Texts and languages

- Every visible text comes from `src/locales/*.json` through vue-i18n, with **explicit keys** (`t('account.login.email')`), grouped
  `common.*`, `account.*`, `news.*` (sample news until the news backend exists), `shell.*`, `dev.*` (English only; de/fr fall
  back), and `error.<API code>` (one key per API error code).
- The files are **flat JSON** (`"account.login.email": "Email"`), the format Weblate edits. `en.json` is the source.
- **`de.json` and `fr.json` are an AI draft** (marked `"_meta.status": "draft"`), for the maintainer to review. Missing keys fall back to English.
- vue-i18n message syntax applies: `{name}` is a placeholder; a literal `@`, `{`, `}` or `|` must be written as `{'@'}` etc.
- **The key check** (`scripts/check-i18n.mjs`, run by `lint` and `build`) fails when the code uses a key that `en.json` lacks, when a
  key is built at run time (write keys out literally), when a value is not a string, or when a key is the prefix of another. It lists
  keys missing in `de.json`/`fr.json`, keys with other placeholders than English, and unused English keys, without failing.
- The language switcher (English / Deutsch / Français) sits top right while signed out and in the avatar menu when signed in. First
  visit: the browser language if it is one of the three, else English. The choice is kept in `localStorage` (`ipath.locale`) only;
  the page works when storage is blocked. `<html lang>` follows the choice.

## Rules the code keeps

- All calls go through `src/api/http.ts`: same origin, `/api/...` paths only, JSON, `credentials: "same-origin"`. It returns
  `{ ok: true, data }` or `{ ok: false, status, code, errors }`; pages switch on `code` and never show the server's text.
- The confirm link's `#userId=…&token=…` is read and removed from the address bar before the router starts (`src/account/linkFragment.ts`);
  no token is ever put into a URL, and nothing sensitive goes into `localStorage`.
- Synthetic data only in tests (`example.com` addresses, made-up names).
