# Running the tests

Test projects: `test/iPath.Api.Tests` (integration, Testcontainers), `test/iPath.Domain.Tests`, `test/iPath.Similarity.Tests`.
Runner: xUnit v3 on Microsoft.Testing.Platform. Always plain `dotnet test --project <path>` from PowerShell.

## Per-test duration report

A `dotnet test` run of `iPath.Api.Tests` writes a TRX report next to the test binary, in a folder git ignores:
`test\iPath.Api.Tests\bin\Debug\net10.0\TestResults\iPath.Api.Tests.trx` (the xUnit runner's own `--report-xunit-trx`; no extra package).
The next run of the same project overwrites it. The report is switched on in the project file (`TestingPlatformCommandLineArguments`),
so do not pass `--report-xunit-trx` on the command line as well: the runner rejects the duplicate option (exit code 5, no test runs).

```powershell
.\test\slowest-tests.ps1            # slowest 30 classes and 30 tests of the last run
.\test\slowest-tests.ps1 -Top 50    # or another number, or -Report <other.trx>
```

A test's duration is its own wall time. Fixture start-up (containers, the host) is not in it, and tests run in parallel, so the sum of
the durations is more than the wall time of the run.

## Check run and merge run

`docs/ground-rules.md`: a check runs the integration suite on Sqlite only; the full suite on both databases runs before a merge
(and nightly, if one is set up). The classes are named `Sqlite*` and `Postgres*`; a class with neither prefix runs on one database
or none and belongs to every run.

| Run | Command |
|---|---|
| **Merge run** (full) | `dotnet test --project test/iPath.Api.Tests` |
| **Check run** | `dotnet test --project test/iPath.Api.Tests --filter-not-class "*.Postgres*"` |
| Postgres side of the cases that must stay on both databases in a check | `dotnet test --project test/iPath.Api.Tests --filter-class "*.PostgresMigration*" --filter-class "*.PostgresSettingsConcurrency*" --filter-class "*.PostgresJobWorker*" --filter-class "iPath.Api.Tests.LegacyImport.Postgres*"` |

The wildcard works at the start and the end of a name only, so the filter is on the full class name. Counts (Api project, from
`--list-tests`, 21 Nov, after TEST2): all 11,218; check run 6,423; `Postgres*` 4,795; `Sqlite*` 5,744; the "stay on both" Postgres run 440. Details
in the TEST1 report (project archive) and the TEST2 report (project archive) (the authorization matrix and the case state-and-role theories were cut). The counts include the explicit tests, which `--list-tests` still lists.

Every class that runs on Postgres only carries the `Postgres` prefix, so the check run starts no Postgres container for a class
of its own. Keep it so: a new Postgres-only class is named `Postgres...`.

## Volume tests (manual, not in any normal run)

`PostgresLegacyImportVolumeTests` (6,800 users, imported twice, real password hashing) and `PostgresLegacyContentVolumeTests`
(2,000 cases, 10,000 images, 5,000 comments, default batch sizes) are `Explicit`: a plain `dotnet test` skips them. They run on
Postgres only, one after the other (the volume collection), and need the legacy MySQL container.

Run them **before a real import** and **after any change to the import batching** (batch sizes, transactions, the content or user
import loops). There is no scheduled job. Nobody else may run containers on the machine while they run (they hash thousands of
passwords on every core and starve the Podman port forwards).

```powershell
dotnet test --project test/iPath.Api.Tests --filter-class "*PostgresLegacyImportVolumeTests" --explicit only
dotnet test --project test/iPath.Api.Tests --filter-class "*PostgresLegacyContentVolumeTests" --explicit only
```

Both write their timings (rows per second, the largest batch) to the test output (use the runner's output option, or read the test
output of the run). The content test
fails above 8 minutes or when a batch writes more rows than its batch size allows. Both build their host inside the test, so a plain
run that skips them costs nothing but the legacy MySQL fixture the other legacy tests need anyway. The NEW1 harness
(`NewWindowVolumeTests`) is run the same way, see the NEW1 report (project archive).

## Test host defaults

- **Cheap password hashing**: the test host runs Identity's hasher with 1 iteration, not 100,000. A test that needs the real cost
  sets `RealPasswordHashing = true` on its factory (the Postgres volume tests do). Measured: about 20 % off a group of 12
  account-heavy classes (see the TEST1 report (project archive)).
- **One Mailpit per run** (`SharedMailpit`), started when the first host needs mail and shared by every class; a test finds its
  mail by a unique recipient (`Mailpit.Recipient`, never a fixed address). Message pruning is off (`MP_MAX_MESSAGES=0`). A class that
  switches Mailpit's global chaos setting on (`SetRecipientChaosAsync`) uses `SqliteChaosMailApiFactory` /
  `PostgresChaosMailApiFactory`, which start their own. Measured: the seed tests, which build a host per test, went from 177 s to
  102 s; classes that share one host per class saw no difference.

## Linux

The suite runs on a Linux machine with a user-level .NET SDK and rootless Podman; no root is needed except for the browsers' system libraries (see WebKit below).

- **.NET SDK**: the version in `global.json`, installed for the user with Microsoft's install script (`dotnet-install.sh --jsonfile global.json`, into `~/.dotnet`).
  Put it on the path: `export PATH=$HOME/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1`.
- **Containers for the Api tests (Testcontainers on Podman)**: start the user's Podman socket (`systemctl --user enable --now podman.socket`) and point Testcontainers at it,
  and switch the reaper off (it needs a privileged socket mount, which rootless Podman does not give it):

  ```bash
  export DOCKER_HOST=unix:///run/user/$(id -u)/podman/podman.sock
  export TESTCONTAINERS_RYUK_DISABLED=true
  ```

  Without the reaper a killed run can leave its containers behind: look at `podman ps -a` and remove your own after an aborted run.
- **ui end-to-end tests (Playwright)**: `cd ui && npm ci && npx playwright install chromium firefox` once. The run starts its own Api and Vite and a Mailpit container.
  `npx playwright test --project=chromium --no-deps` (or `--project=firefox`) runs one browser; the `terms-change-*` projects depend on both browsers, so without `--no-deps`
  Playwright runs both. Move the ports with `IPATH_E2E_API_PORT`, `IPATH_E2E_UI_PORT`, `IPATH_E2E_MAILPIT_SMTP_PORT` and `IPATH_E2E_MAILPIT_HTTP_PORT` when something else
  of yours already uses the defaults. Do not run it beside the .NET merge run: both are CPU-bound, and a loaded machine makes the browsers slow enough to fail timing-sensitive specs.
- **Mobile app (`apps/mobile`)**: `npm ci && npx playwright install chromium`, then `npm run e2e` runs the Chromium specs on the host. WebKit (the iPhone's engine) needs system
  libraries that a bare host usually lacks (`Host system is missing dependencies to run browsers`). Run the WebKit smoke in Playwright's own image, with the **lockfile's
  Playwright version** in the tag (`grep -A1 '"node_modules/@playwright/test"' package-lock.json`) and the **whole worktree** mounted, because the app imports `../ui` (run from the repository root):

  ```bash
  podman run --rm --network host --ipc host --userns=keep-id --user "$(id -u):$(id -g)" -e HOME=/tmp \
    -v "$PWD:/work" -w /work/apps/mobile \
    mcr.microsoft.com/playwright:v<version>-noble npx playwright test --project=webkit
  ```

  The Chromium spec `viewer_PyramidTiff_...` needs the `vips` command line and is skipped without it. The host does not need it: build a small image on top of the Playwright one
  and run the Chromium project in it as well:

  ```bash
  podman build -t ipath-mobile-e2e - <<'EOF2'
  FROM mcr.microsoft.com/playwright:v<version>-noble
  RUN apt-get update && apt-get install -y --no-install-recommends libvips-tools && rm -rf /var/lib/apt/lists/*
  EOF2
  ```

  then use `ipath-mobile-e2e` instead of the Playwright image in the command above (`--project=chromium`). The mobile run uses the fixed ports 5391 and 5392 on the host network.
