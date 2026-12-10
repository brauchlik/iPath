# AGENTS.md — instructions for coding agents

## What iPath is

iPath is a telepathology platform for discussing cases (images, whole-slide images, comments, questionnaires) in groups and communities.
It is one .NET 10 process: an ASP.NET Core API that also serves the Vue web UI, plus a Capacitor mobile app.
The folder layout is in [docs/repo-layout.md](docs/repo-layout.md); do not guess it.

## Read before working

- docs/ground-rules.md — architecture, code, data, tests, process.
- docs/repo-layout.md — what lives where.
- docs/testing.md — the test runs (check run, merge run, volume tests).
- docs/check-private-strings.md — `tools/check-private-strings.sh`: run it before every merge; nothing private may be in the tree.
- docs/api-for-ui.md — the API surface the UI consumes.
- docs/adr/ — architecture decision records.

## Data and secrets

- Real (legacy) data never goes into the repo: no commits, fixtures, tests, logs, screenshots, reports or messages. Counts and ids only.
- Case text never goes to an outside service.
- iPath stores no patient names. Demos never invent any.
- ICD-O value sets are never committed (WHO licence); they live in a git-ignored folder.
- No credentials in the repo. Configuration comes from environment variables or untracked files; examples use obviously fake values (example.org).
- Third-party code or text only with a compatible licence, noted in THIRD-PARTY-NOTICES.md.

## Git

- One branch per sprint: sprint/<name>.
- Each parallel sprint gets its own worktree in a sibling folder outside the repo.
- Never use `git stash`: the stash ref is shared by all worktrees of a repo. Use a temporary commit or a patch file.
- Nothing destructive to git history without the maintainer.
- Push only after a secrets scan, and only by the role that merges.

## Design rules

- Data-structure changes (entities, fields, migrations) are agreed with the maintainers first, because the legacy import depends on them.
- Live events and push payloads carry ids and kind only (ADR 0001).
  The case room's own stream is the exception, for the members of that room only: audio signalling (ADR 0005) and the room chat (ADR 0006).
- Telemetry carries no case text, mail addresses, tokens or SQL parameter values.
- Keep it simple. Build nothing ahead. One reusable component per thing.

## The development stack

- Never touch a dev stack, its ports or its database that is not yours.
- The dev stack is started by `dev.ps1`; an agent never starts or stops it.
- Tests use their own ports and containers.
- Shut down what you start.

## Commands

- Build: `dotnet build iPath.slnx`
- Check run: `dotnet test --project test/iPath.Api.Tests --filter-not-class "*.Postgres*"`
- Merge run: `dotnet test --project test/iPath.Api.Tests`
- Web UI (in ui/) and mobile app (in apps/mobile/), same scripts in both: `npm ci`, `npm run lint`, `npx vitest run`, `npm run build`

## Process documents

- Team roles, sprint briefs, sprint reports and reviews are not part of this repository. They live in the project's internal archive; ask the maintainer.
- One review per sprint. Sprint reports say what was NOT verified.
- Rule tables that tests are driven from are quoted in the code as "see the <SPRINT> report (project archive)".
