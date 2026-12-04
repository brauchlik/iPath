# Importing from a legacy iPath database

A guide to the legacy import commands and the developer tools around them. The legacy database holds real personal and medical data, so
run the import only on a machine that is allowed to hold it, and **never copy, share or commit a database that was filled by it, or
screenshots of it**. The development stack keeps its database in `ui/.dev/`, which is git-ignored.

## After META1: recreate the database (the old one cannot be migrated)

META1 moved the content fields of cases, documents and communities into one json column each (`Cases.Content`,
`CaseDocuments.Metadata`, and the existing `Communities.Settings`). The migration `META1ContentJson` adds those columns and drops the
old ones; it moves **no data**. Because it would lose the case texts, document captions and community texts, the migration
**refuses to run** on a database that holds cases, documents or community content ("This database predates META1 (content columns moved
into JSON): recreate it, see docs/first-real-import.md"): the API host and every CLI command stop at start-up and the database stays as
it was. A fresh or empty database migrates as usual. Recreate the database and import again. Stop `dev.ps1` (Ctrl+C) first and run the commands from the repository root.

**Sqlite (the dev stack's `ui/.dev/ipath-dev.db`):**

```powershell
.\dev.ps1 -Fresh          # deletes the database, migrates, runs seed-dev (it creates the development admin, so no create-admin); stop it again with Ctrl+C
$env:Database__Provider = 'Sqlite'
$env:ConnectionStrings__Sqlite = "Data Source=$PWD\ui\.dev\ipath-dev.db"
dotnet run --project src/iPath.Api -- import-legacy-users --target ipath-dev.db
dotnet run --project src/iPath.Api -- import-legacy-structure --target ipath-dev.db --report <path outside the repo>\structure.txt
dotnet run --project src/iPath.Api -- import-legacy-content --target ipath-dev.db --report <path outside the repo>\content.txt
.\dev.ps1                 # without -Fresh
```

**Postgres (an own database, as in the full run below):** drop and recreate the database (for the container of the full run, remove
the container and its volume and start a new one, or run `DROP DATABASE ipath; CREATE DATABASE ipath;` in `psql` while nothing is
connected), set the same four environment variables as in step 2 of the full run, then:

```powershell
dotnet run --project src/iPath.Api -- create-admin <email> <user-name> --generate-password   # migrates on its first start
dotnet run --project src/iPath.Api -- import-legacy-users --target ipath
dotnet run --project src/iPath.Api -- import-legacy-structure --target ipath --report <path outside the repo>\structure.txt
dotnet run --project src/iPath.Api -- import-legacy-content --target ipath --report <path outside the repo>\content.txt
```

The order is fixed: users, then structure (communities, groups, members), then content (cases, folders, documents, comments). A
second run of each command changes nothing (all rows `Unchanged`).

**`--target` (every writing import command).** Each run first prints the database it would write to (provider, host, database name; never a
user name, password or connection string) and **refuses to write (exit code 2, nothing written, before the host migrates)** unless
`--target <database name>` is given and equals that name: for Postgres the database (`ipath`), for Sqlite the file name without the
folder (`ipath-dev.db`). Without it or with another name the message shows the resolved target and the argument to add. Read-only runs
(`import-legacy-content --estimate`, `import-legacy-structure --dry-run`, `import-legacy-users --dry-run`) need no `--target` and still
print the target. **A read-only run never migrates and never writes (no dry-run audit entry either)**: on a database that is missing (a Sqlite file is not
created) or has migrations pending it stops with exit code 2 and "the database is not migrated: run the host or a writing command first"; the
same holds for `check-legacy-images --estimate`. A Postgres connection string without `Database=` is refused (exit 2) for every run: name the
database in it. The command lines below show a Postgres database called `ipath`; use your own database name.

## Start and look

```powershell
.\dev.ps1
```

Run it **without** `-Fresh`, which would delete the database. Then:

1. Open http://localhost:5173 and sign in as the development admin. Email, user name and password are under `Seed:Admin` in
   `src/iPath.Api/appsettings.Development.json`. The account has the roles Admin and Developer.
2. The sidebar lists your groups. (A system admin's sidebar shows only groups where they are a member or an admin of the home community.)
3. Open an imported case: its folders appear as tiles in the gallery, with a breadcrumb inside the case.

## The admin group (legacy group 1)

Legacy group 1 ("admin") is not imported: no group, no memberships, no home community, and the group list does not show it. Its
members get the system **Admin** role instead (in the PHP code `isAdmin()` is membership of group 1); the user import does it,
also for accounts already imported or taken over, and it only ever adds the role: someone later taken out of group 1 keeps it.
The report and the audit entry count admins granted, admins that already had the role and group 1 memberships skipped (counts only).
Review the admins by hand after the import (Admin users list) and remove the role from anyone who should not have it.

## Import another group

1. Avatar menu → **Developer tools** → **Legacy import**.
2. Search for a group by name or legacy id. The list shows its communities, cases, members and last activity, and whether its home
   community is decided.
3. **Import** starts a background job. The run shows its phase, its counts (imported, updated, unchanged, restored, skipped with a
   reason; kept only for structure), a log with ids and counts only, and a **review list**: folders directly in the group root and cases inside cases. These
   are not imported; they wait for your decision.
4. Running it again is safe: what is unchanged stays and what changed in the old iPath is updated. **The old system wins for imported
   content (OW1):** a case, comment, folder, slide, image or file you changed in the new iPath is written over, and one you removed here
   comes back while the old iPath still has it (and one the old iPath deleted is removed here too, edited here or not). The log lists the
   ids (`ChangedHere`, `RemovedHere`), never titles or texts. What stays: users, groups, communities and their settings (I1, see below),
   everything made here without a legacy id (native cases, comments, documents), the case type, body site and morphology code, and where an
   image's original is stored. **Until an erasure reason exists, every removal here is restored by the next re-import; it must exist before
   real users or public testing** (harmless while only the maintainer tests).
5. A newly imported group outside the default community does **not** appear in your sidebar by itself, and Developer tools → Groups
   lists only the default community's groups. To add yourself, use the member grid of the group
   (**Administration → Groups**, the group, **Members**; tick **All users** when you search for yourself, because the search covers only the
   group's community otherwise; then Save; the group id is in the run details), or through its
   API as system admin: `PUT /api/groups/{id}/member-rows` with `{"items":[{"userId":"<your user id>","role":"Member","expectedRole":null}]}`
   (`role: "Moderator"` for a moderator).

A group with several community links needs a mapping entry (`HomeCommunityByGroup`, below). Groups without a community go into the default community.

## Import the whole structure at once (I1)

Users, communities, groups and memberships of all groups, **without cases**, in one command:

```powershell
dotnet run --project src/iPath.Api -- import-legacy-structure --target ipath  # --by <name>, --report <path outside the repo>
dotnet run --project src/iPath.Api -- import-legacy-structure --dry-run       # the user part only, counts what it would do (read-only: no --target)
```

1. **Users**: the user import (as `import-legacy-users`). The old system wins: an imported account is updated in place (same id,
   roles, memberships and content). Never touched: taken-over accounts, accounts you or the owner changed (`KeepOnReimport`),
   accounts with the Admin role, community admins, and accounts made in the new iPath. Nothing is deleted. A status is only ever
   made stricter (a ban or disable made here stays), a lockout is never lifted. A legacy account in no group (group 1 counts) that
   wrote no case and no comment is not imported ("NoAccessNoContent"). An imported account whose legacy row is deleted, gone or
   now in that state is disabled and loses its legacy password; it is never deleted. The profile also takes the legacy title,
   subspecialisation, qualification, position and registration date (the last four are not shown yet and survive a profile edit).
   The user report (console and `--report` file) shows a skipped row as `legacy id 305: DuplicateEmail, clashes with legacy id 230; status 0,
   deleted null`, and a problem as its kind and field with the legacy ids: never a user name, an address or a value from the row. Look the
   rows up in the legacy database by id. An unexpected error in `import-legacy-users`, `import-legacy-structure` or `import-legacy-content` is
   printed as the exception type with a fixed text (exit code 2), never its message: a database driver's message can name a value. Keep
   `Include Error Detail` off in the Postgres connection string of the target for the same reason.
2. **Groups**: every group with at least one case (except group 1), or only the legacy ids under
   `LegacyImport:Structure:Groups` (user secrets, e.g. `LegacyImport:Structure:Groups:0` = `<legacy id>`). Per group: its communities, the
   group (name, the full legacy "purpose" as description with its line breaks, blind opinions from the cases' flags; never Never
   while a case here has blind opinions on), its members and moderators. A group with several community links needs its
   `HomeCommunityByGroup` entry, else it is skipped and listed.
3. **Community memberships**: every member of an imported group becomes a plain member of the group's home community. Admin
   rows are never changed; nothing is removed; members in none of the community's imported groups are counted as "extra".

Members and moderators follow the old iPath: one removed here comes back, one removed there is removed here, a moderator
appointed here for a member who came from the old iPath loses the role if the old iPath says no; members you added here stay. A name, description or blind setting you changed here is kept. Run it again at any time: the second run changes nothing,
and an interrupted run is finished by the next one. The report and the console show counts and legacy ids only. Afterwards a
group's cases still come through Developer tools → Legacy import.

## Full run: structure, then content of all groups (IMP1)

Measures the whole legacy import on this machine, against **its own Postgres container and its own files folder**, never the
development database. Counts and legacy ids only appear anywhere (console, report, log): no titles, names, texts or file names.
The legacy MySQL is only read.

**1. Own Postgres container** (a port that no other container uses; not 5432 and not the one of your dev stack; `<pw>` is a password you
choose now, used nowhere else):

```powershell
docker run -d --name ipath-full-run-pg -e POSTGRES_PASSWORD=<pw> -e POSTGRES_DB=ipath -p 127.0.0.1:<free port>:5432 postgres:17
```

**2. Settings for this shell only** (environment variables; nothing is written to the repository or the user secrets). The legacy
connection string stays in your user secrets (`ConnectionStrings:LegacyIPath`), as for the structure import (on a server: environment `ConnectionStrings__LegacyIPath`). A legacy MySQL that only offers an old TLS version refuses the connection; for a test import on a LAN, with a read-only database user, `SslMode=None` in that string lets it connect. Before the final import check that the host offers TLS 1.2 and use TLS again. The settings:

```powershell
$env:Database__Provider = 'Postgres'
$env:ConnectionStrings__Postgres = 'Host=localhost;Port=<free port>;Database=ipath;Username=postgres;Password=<pw>'
$env:Files__Root = 'D:\ipath-full-run\files'              # its own folder, outside the repository
$env:ValueSets__Folder = 'D:\ipath-full-run\valuesets'    # your ICD-O files (ValueSet/*.json, CodeSystem/*.json), outside the repository
$env:App__PublicBaseUrl = 'http://localhost:5173/'        # required: a CLI run, e.g. from a published copy, refuses to start without it
```

`App__PublicBaseUrl` is the address people open iPath at (links in mails and file addresses are built from it). `dev.ps1` sets it
for the dev stack; a command run by hand must set it itself. For a dev database use `http://localhost:5173/`; for a test server, its
public address with a trailing slash.

**3. Migrations and the first admin.** Every command creates and migrates the database on its first start; `create-admin` makes the
account you sign in with afterwards:

```powershell
dotnet run --project src/iPath.Api -- create-admin <email> <user-name> --generate-password
```

**4. Structure, then content.** The content run only takes groups the structure import already took (a selected group that is not
imported is skipped as `Skipped:NotImported`); it never touches users or members. It does change `Groups` rows: after the cases it sets the group's blind-opinions mode from the legacy cases' flags (a value set by hand stays; any mode but `Never` stays while a case here still has blind opinions on), which counts as `Group.Updated` or `Group.Unchanged` in the report.

```powershell
dotnet run --project src/iPath.Api -- import-legacy-structure --target ipath --report D:\ipath-full-run\structure.txt
dotnet run --project src/iPath.Api -- import-legacy-content --estimate     # optional (read-only: no --target): counts per group what would be imported (an upper bound: deleted annotations count among the comments), writes nothing, takes no lock
dotnet run --project src/iPath.Api -- import-legacy-content --target ipath --report D:\ipath-full-run\content-1.txt
dotnet run --project src/iPath.Api -- import-legacy-content --target ipath --group <legacy id>   # one group only (it must be imported)
```

The groups are `LegacyImport:Structure:Groups` (user secrets), or every group with a case when that is empty. The content run imports
cases, folders, external WSI links, images (placeholders until `LegacyImport:Images:*` is set), files and comments, group after group; visits
are not imported. **Exit code**: `0` every selected group is Done or skipped by rule; `1` a precondition failed and nothing was
written (legacy database not configured, another content import running, `--group` not imported); `2` finished, but at least one
group failed (or Ctrl+C stopped it).

**Do not run the CLI next to a running dev stack with `dotnet run`.** A running dev API locks `src/iPath.Api/bin`; the build then only
warns (`MSB3026`) and the CLI silently runs a **stale build**. Publish a copy outside the repo and run that instead:
`dotnet publish src/iPath.Api -c Release -o D:\ipath-full-run\app`, then `dotnet D:\ipath-full-run\app\iPath.Api.dll import-legacy-content --target <database name> ...`.

**5. Reading the report.** The console prints one line per group when it ends, then the report (also in the `--report` file):

- per group: `legacy group <id>: Done | Skipped:<reason> | Failed:<exception type>`, the seconds, **rows per second**, and the counts
  per kind and outcome (`Case`, `Folder`, `ExternalSlide`, `Image`, `File`, `Comment`, `ImageComment` x `Imported`, `Updated`, `Unchanged`,
  `Restored`, `Skipped.<reason>`; IMP2A adds `Caption` and `Magnification` for what the images carry). The old system wins (OW1): `Updated.ChangedHere` is a row edited in iPath and written over,
  `Updated.DeletedInLegacy` / `Updated.HiddenInLegacy` a row removed here because the old iPath removed it, `Restored.RemovedHere` a row removed
  in iPath and brought back; `Skipped` carries its reason (`HoldsOtherDocuments`: a folder gone in the old iPath that holds documents made here stays).
  There is no `Kept` for content any more.
  `File` counts the old `file` objects inside imported cases (counts only, never a name); links, videos, drawings, DICOM, imic and
  forms are still left out (`Object.Skipped.Class:<class>`).
- skip reasons: `NotImported` (the structure import did not take the group), `ImportRunning` (a `/dev` import of the group is queued or
  running), `StructureIncomplete` (its structure run is unfinished; run `import-legacy-structure` again).
- a **Total** block: groups done, skipped and failed, the sum of every count, **rows written** (imported or updated rows of the seven
  kinds; this is what *rows per second* divides by the seconds of the group or of the whole run), the **total time**, and the
  **slowest 10 groups** (legacy id, seconds, cases, comments, images and folders seen, rows per second).
- A `Failed:<type>` group is resumable: the failure is in the run's log lines under Developer tools -> Legacy import (ids and
  counts only); fix the cause and run the command again.
- A group `Failed:JobException` after two slow attempts (a batch open longer than 120 s, or a Postgres lock or statement timeout, is rolled back and run once more in place): run the same command again; it resumes.

**6. After an interruption** (Ctrl+C, a crash, a failed group, a dropped MySQL connection): run the same command again. A group's
run that did not finish continues at its phase and cursor (no row twice, the counts add up); finished groups get a new run that
compares and updates, so they are quick when nothing changed. A second invocation at the same time is refused with exit code `2` and
"the import lock is not available" (also when the lock cannot be taken at all, for example an unreadable lock file). The lock belongs to
the database, not to the machine or the operating-system user: on **Postgres** it is a session-level advisory lock on a connection of the
run's own (keyed on host, port and database name; the server frees it when the run ends or dies); on **Sqlite** it is an exclusive file
next to the database file (`<file name>.import-lock`; a leftover file is harmless, delete it if another user's file blocks you).
`import-legacy-users`, `import-legacy-structure` (both only for a real run; `--dry-run` and `--estimate` take no lock) and `abandon-legacy-run` take the same lock. The Postgres key does not name the host, so any address that reaches the database conflicts. The Sqlite `Data Source` must be a file path, not a `file:` URI (refused, exit 2).

**Abandon an unfinished run.** A run the command line left unfinished (failure, Ctrl+C) blocks the /dev import of its group with the error
"an unfinished command-line run exists for the group" (`LegacyImport.CommandLineRunUnfinished`), and the next `import-legacy-structure` or
`import-legacy-content` of that group resumes it. To give it up instead, end it where it stopped; the next command-line run of the group then
starts a new run and never resumes the abandoned one:

```powershell
dotnet run --project src/iPath.Api -- abandon-legacy-run --target ipath [--group <legacy id>]   # Sqlite: --target ipath-dev.db
```

It needs `--target` like every writing command, ends the unfinished command-line runs of the group (or of all groups without `--group`) and
prints counts only and records one audit entry (run ids and the count). Rows already written stay; an abandoned run shows as Failed in the run list. **After abandoning a structure run, run `import-legacy-structure` again before the content import:** `import-legacy-content` refuses the group ("StructureIncomplete") until then.

**7. Measure.** Note the report's seconds for the three biggest groups and the total time.
Peak memory, if you want it: in another shell, while the command runs,

```powershell
Get-Process dotnet | Select-Object Id, @{n='PeakWorkingSetMB';e={[int]($_.PeakWorkingSet64/1MB)}}
```

(one group's tree is held at a time; payloads are read per batch of cases or images).

**8. A second run** straight after the first: every group `Done`, and every kind `Unchanged` (`rows written` 0). Anything else is
worth a look: `Updated` means the legacy data changed meanwhile or a mapping is not stable, `Updated.ChangedHere` and `Restored` mean a row was changed or removed here and the old system won.

**9. Start over.** Stop and remove the container and the folder, then begin again at step 1:

```powershell
docker rm -f ipath-full-run-pg
Remove-Item -Recurse -Force D:\ipath-full-run
```

Only touch `ipath-full-run-pg`; your legacy MySQL, the dev database and the dev stack stay as they are.

## After a large import: VACUUM (ANALYZE)

Run `VACUUM (ANALYZE)` on the Postgres database after the last content import of a session (`sudo -u postgres psql -d ipath -c 'VACUUM (ANALYZE)'`, or in the container install `docker compose exec -T db psql -U ipathuser -d ipath -c 'VACUUM (ANALYZE)'`), and before measuring or judging the speed of the group list, "my groups" or the sidebar counts. The bulk load leaves the planner without statistics for the big tables (`cases`, `comments`, `case_visits`) until autovacuum has caught up; with none, those queries can take many seconds. See `deploy/RUNBOOK.md`.

## A partial test import: `--since <date>` (SINCE1)

**For test imports only; the final import runs once, clean, without `--since`.** To try the new app with real users on a part of the
data, give the structure and the content import the same start date:

```powershell
dotnet run --project src/iPath.Api -- import-legacy-structure --target ipath --since 2025-01-01
dotnet run --project src/iPath.Api -- import-legacy-content --target ipath --since 2025-01-01
dotnet run --project src/iPath.Api -- import-legacy-content --estimate --since 2025-01-01      # counts only, writes nothing
```

- The date is ISO (`yyyy-MM-dd`), the start of that UTC day. A date that cannot be read or lies in the future is refused (exit code 1), nothing runs.
- **Groups:** only groups with activity on or after the date: a case or any object (folder, image, file, slide) entered or modified, or a
  comment entered. A selected group comes with **all** its cases, never only the recent ones. A case visit is activity of the user, not of the group.
- **Users:** everyone with activity on or after the date (entered an object or a comment, or visited a case; the old system has no login date),
  plus every author of content (objects, comments) in the imported groups. They are imported fully, as in a normal run. A person outside the
  selection is reported as `Skipped.OutsideSince`; an account imported by an earlier run is left exactly as it is.
- **Communities:** those with an imported group (a community of no selected group is not created).
- Both steps compute the same selection from the old database, so the content step never takes a case of a group the structure step skipped.
  Add the same `--since` to both; an optional `--group`/`Structure:Groups` list is filtered by the date as well.
- The report and the progress lines show counts only (groups, cases and users selected of the total). The date is recorded in the audit log
  (the structure run's entry and, for the content run, its own `RunSince` entry), so a partial run is recognisable. Nothing about the date
  is stored on the imported data.
- **Consequences of the design (test imports only):** members and moderators of a selected group who have no activity and wrote none of its
  content are **not imported** (their membership row is skipped as `UserNotImported`; a later run without `--since` adds them). Legacy
  admins (group 1) without activity get no account in a partial run.
- **Email and user-name clashes:** the clash rule (the lowest legacy id claims an address first) only sees the selected users, so a
  `--since` run can resolve a clash differently from a full run (another account of the pair may be imported). A later run, with or without
  `--since`, does **not** repair that pair: an account already imported keeps its address. The final clean import (no `--since`, empty
  database) is not affected.
- A later run with an **earlier date, or none, extends** the import (the same idempotent rules as before: what a partial run took is `Unchanged`).
  A different date never deletes anything.

## The review playbook (PLAY1)

Every writing `import-legacy-content` run ends by writing a **review playbook**: a Markdown file that lists, per import feature, a few example
cases to open and what to check. It is for you, after the run, to review the new structure (`--estimate` writes none).

- **Where:** next to the Files root: the **parent folder of `Files:Root`** (so `D:\ipath\files` gives `D:\ipath\review-playbook-<run id>.md`). It is never written inside a git
  working tree, inside `Files:Root` (or a profile, the cache or the old-images share) or under the web root; then nothing is written and the report says `PlaybookWriteFailed: 1`.
  The run's own report prints only the **file name**, never the folder (the Files root is sensitive on a shared server; you know where it is).
- **One file per run**, created new (an existing file is never overwritten), UTF-8 without BOM. On Linux it is readable by its owner only; on Windows it takes the folder's rights.
- **What it holds:** per feature (short caption as title, long caption as description, an image comment, magnification, an image on the share and one with a placeholder
  after the check pass, a file document, a folder, a nested folder, an external slide, a blind-opinions case, restored and overwritten items, one big and one small case) at most
  `--playbook-examples <n>` examples (1 to 10, default 3): the **first by legacy id** among the rows this run imported or updated. Each line is `case link | legacy id | check sentence`;
  the link is `App:PublicBaseUrl` + `cases/<case id>`. Skipped items are counts only. A feature without rows says "No examples in this run."
- **What it never holds:** titles, captions, comment texts, names, file names or paths.
- **Do not put `Files:Root` directly under a drive root** (`D:iles` would put the playbook at `D:`): use a folder of its own (`D:ipathiles`), so the parent folder is yours.
- **Backups:** a backup of that parent folder or of the volume (for example `tar -C /data .`) contains the playbooks too. They hold real case ids and links: keep such backups private.
- **It holds real case ids and links, so it stays out of the repository, the logs and the reports.** Do not paste it into a ticket or commit it.
- A failure to write it never fails the import and never changes the exit code; it is counted as `PlaybookWriteFailed` in the report and the log names only a reason.
- The examples come from the run's own rows: a run resumed after an interruption lists only the rows written since the restart, and a re-run lists only what it changed
  (an all-`Unchanged` second run has few or no examples). The image-on-the-share and placeholder examples need the check pass first (`check-legacy-images`); the playbook
  of a later run reads the status at that time.

## ICD-O value sets (always loaded)

The body site and morphology lists (names, hierarchy, search by text in German and English) come from the operator's ICD-O FHIR files. They are WHO-licensed and stay **out of git**; every environment (dev, test server, production) needs them, otherwise the pickers fall back to typing a code and say "The body site list is not available".

Folder layout, anywhere outside the repository:

```
<folder>/ValueSet/icdo-topo.json, icdo-topo-de.json, icdo-topo-bones.json, icdo-morpho.json, icdo-morpho-de.json, and the icdo-4 variants
<folder>/CodeSystem/icdo.json, icdo-4.json
```

A file named `<set>-de.json` adds the German names to the set `<set>`; the set itself needs its base file (`<set>.json`, English).

| Environment | Setting |
|---|---|
| `dev.ps1` | the `valuesets/` folder in the repository folder (git-ignored, never committed) is used when `IPATH_VALUESETS_DIR` is unset; otherwise `$env:IPATH_VALUESETS_DIR = '<folder>'` in the shell before `./dev.ps1` (passed on as `ValueSets__Folder`); the summary lists the files found and warns when there are none |
| API by hand | `$env:ValueSets__Folder = '<folder>'` |
| Container / systemd | `IPATH_VALUESETS_DIR` (compose mounts it read-only at `/valuesets`); on a server see "ICD-O value sets on a server" in `deploy/RUNBOOK.md` |

Restart the API after a change. The API logs one line `ICD-O value sets loaded: N value sets (...), M code systems, languages de, en` (counts and ids only) or a warning when the folder is unset or empty; `GET /api/value-sets` lists the loaded sets with their languages.

## Settings (user secrets, never in the repo)

The keys below are kept in the user secrets of `src/iPath.Api` (or the environment on a server). To check which are set (values stay hidden):

```powershell
dotnet user-secrets list --project src/iPath.Api
```

| Key | What |
|---|---|
| `ConnectionStrings:LegacyIPath` | the MySQL connection to the legacy database |
| `LegacyImport:HomeCommunityByGroup:<legacy group id>` | the home community (legacy id) of a group with several community links; the operator's decision, kept in configuration and never in the repository |
| `LegacyImport:Images:ServiceUrl`, `:Bucket`, `:AccessKey`, `:SecretKey`, `:KeyTemplate` | the local S3 store with the legacy originals; optional. The old PHP iPath stores an original as `{dir}/{id}.data` (`dir` = id ÷ 1000), which is the default key template |

Without the S3 settings, images are placeholders, and a later import fills them in once the store is configured.

**Behind nginx (the server, D1).** Set `Hosting:TrustedProxies` to nginx's address (for example `127.0.0.1`), and let nginx send
`proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;` (the full block is in `api-for-ui.md` §9). Without it the app sees
nginx's address for every user: the per-address sign-in limit (slowed from 10, blocked at 50 failures in 15 minutes) and the rate
limits then count all users together, and the host logs a warning at startup. Locally (`dev.ps1`) nothing is needed.

### Weaker password rules for testing (A7)

The password rules come from `Identity:Password` (defaults: today's rules). For testing you may set **weaker** rules in your user
secrets. Every rule can be relaxed in any environment (the host then logs one warning naming them); only a `RequiredLength` below 8
needs the Development environment with a loopback `App:PublicBaseUrl` (as `dev.ps1` runs it), and the host refuses to start with it
anywhere else. Stronger rules are always allowed.

| Key | Default | Example for testing |
|---|---|---|
| `Identity:Password:RequiredLength` | `10` | `4` |
| `Identity:Password:RequireUppercase` | `true` | `false` |
| `Identity:Password:RequireLowercase` | `true` | `false` |
| `Identity:Password:RequireDigit` | `true` | `false` |
| `Identity:Password:RequireNonAlphanumeric` | `true` | `false` |
| `Identity:Password:RequiredUniqueChars` | `1` | `1` |

```powershell
dotnet user-secrets set "Identity:Password:RequiredLength" "4" --project src/iPath.Api
dotnet user-secrets set "Identity:Password:RequireUppercase" "false" --project src/iPath.Api
dotnet user-secrets set "Identity:Password:RequireNonAlphanumeric" "false" --project src/iPath.Api
```

With such rules your simple legacy password already meets them, so signing in with it **takes the account over at once**: no
"choose a new password" step, and the simple password becomes your iPath password. To see the step, keep the defaults (remove the
keys with `dotnet user-secrets remove <key> --project src/iPath.Api`). The sign-in, register and password pages show whatever rules
the API has.

You can also sign in with your **user name** instead of the email (A7). For clicking through the first day with synthetic
accounts, `seed-dev --legacy-users 3` adds imported accounts `legacy-1@legacy.localhost` … (user names `legacy.1@old-ipath.localhost`
…, legacy password `simple1`); run it with the same database settings as `dev.ps1` (`Database__Provider`,
`ConnectionStrings__Sqlite`), e.g. while the stack is stopped.

## Start over

- **Everything from scratch:** stop `dev.ps1` (Ctrl+C), then run `.\dev.ps1 -Fresh`. That gives an empty database with only the
  `seed-dev` content. Then import the legacy users first:

  ```powershell
  dotnet run --project src/iPath.Api -- import-legacy-users --target ipath-dev.db
  ```

  After that, import groups through Developer tools.
- **Back to a database you kept before the import:** stop `dev.ps1`, delete `ui/.dev/ipath-dev.db`, and put your copy back under that name.

## Break glass: unlock, unban, reset a password (D1)

For an operator with a shell on the server (or on your machine, against the development database). The Api binary runs a command
instead of the web server, with the same configuration and database; there is no network endpoint, the shell is the
authorization. Each command takes the account's **email or user name** and writes an audit entry "via CLI" with the operator
(`--by <name>`, default: the operating system user). An unknown account gives a plain message and exit code 1.

```powershell
dotnet run --project src/iPath.Api -- admin unlock <email-or-username>          # account lockout and every per-address block
dotnet run --project src/iPath.Api -- admin unban <email-or-username>
dotnet run --project src/iPath.Api -- admin reset-password <email-or-username>  # asks twice for the new password, hidden
```

On the server: `dotnet iPath.Api.dll admin …` in the app's folder, with the production configuration.

- **reset-password** never takes the password as an argument (it would land in the shell history): it asks for it twice without
  echo (from a pipe, it reads two lines). The password rules apply. It ends the account's sessions, and the owner must choose a
  new password at the next sign-in (the same page as for a weak legacy password). The password is never printed or logged; the
  owner gets the "password changed" mail.
- **unlock** lifts the account's lockout (also an admin lock) and clears **all** per-address sign-in blocks, since you cannot tell
  from the shell which network the owner signs in from.
- **unban** sets the account active again. Bans themselves are set through the admin API (`POST /api/admin/users/{id}/ban`).

With `dev.ps1` running, the commands work against the same development database (Sqlite allows the second writer).

## Existing files: reclassify pyramid TIFFs and .dzi.zip (F1)

Before F1 every TIFF was an image and every zip a plain file. Files stored then (a SVS or pyramid TIFF as an image, a `.dzi.zip`
as a file; the maintainer's development database has some) become **whole-slide documents** with this command. It runs the upload classifier over
those rows only, changes nothing else, drops the cached thumbnails of the rows it changes (they were made from the full-resolution page)
and writes an audit entry "DocumentReclassified" via CLI with the operator. It prints **counts only**.

```powershell
dotnet run --project src/iPath.Api -- reclassify-files            # dry run: counts what it would change
dotnet run --project src/iPath.Api -- reclassify-files --apply    # writes; --by <name> names you in the audit entries
```

**Slide Scan upload (WSI1).** The import itself stores no slide, so the one-time update of the WSI1 migration (which switches Slide Scan upload on for communities that already hold a slide) switches nothing on a freshly imported database. `reclassify-files --apply` closes that gap: for every document it changes to a whole-slide document it switches Slide Scan upload **on** for that document's community, only where the setting was never set (an explicit On or Off is left as it is), moves the community's settings version, writes one audit entry per community ("SlideScanSwitchedOn", via CLI) and prints the number of communities switched on. So the order is: import, then `reclassify-files --apply`, then check the result with the slides-per-group query in `deploy/RUNBOOK.md` (section "Slide Scan upload"). A dry run switches nothing.

**The operator in the audit.** For this command the default operator is the fixed label `cli` (not the operating system user or the host name); `--by <name>` replaces it, and **the name you give goes into the audit entries** (`DocumentReclassified`, `SlideScanSwitchedOn`).

Idempotent: run it again and it finds nothing. On the server: `dotnet iPath.Api.dll reclassify-files [--apply]`. The same configuration and
database as the web server (`Files__Root` included, since it reads the stored files).

## Old images from the read-only share (IMG1)

**After the content import.** The import leaves every old image as a placeholder; the check pass matches them against the old image
folder, which iPath only ever reads. Set the folder once per shell (never write its path into the repo, a report or a log), then run:

```powershell
$env:IPATH_LEGACY_IMAGES_DIR = '<the old image folder>'                 # dev.ps1 reads this one
$env:Files__LegacyImages__Folder = $env:IPATH_LEGACY_IMAGES_DIR         # the CLI reads this one
dotnet run --project src/iPath.Api -- check-legacy-images --estimate                 # counts only, writes nothing
dotnet run --project src/iPath.Api -- check-legacy-images --target ipath-dev.db      # Postgres: --target ipath
```

`--target` works as for the import commands. `--sniff` also reads each file's first bytes (slower; corrects content types, flags files
that are no image), `--recheck` looks at all imported images again, `--by-group` adds counts per group. Stop it with Ctrl+C and run it
again: it continues. Then start the dev stack from the same shell (`dev.ps1` passes the folder on): images found show, the others keep
the placeholder. Admin › System › Settings has the counts per status and, on one line, how many of the rows are files. Unset the variable and the feature is off.

**Image captions, comments and magnification (IMP2A).** The content import now also reads three fields of every old image:
the **description** (the caption), the **comment** and the **magnification**; the stain is never written.

- The caption becomes the image's **Title** when it is one line of at most 200 characters; a longer caption or one with several lines
  becomes its **Description** (cut at 10,000 characters, counted `Problem.Skipped.description:Truncated`) and the Title stays empty.
  The text is trimmed. On a re-import the old iPath wins: a title or description edited here is written over
  (`Image.Updated.ChangedHere`, ids in the log only); the stain stays as it is.
- The comment becomes a **case comment** of type Comment, linked to that image, written by the image's sender and dated by the image's
  entered date. A comment with the same text as the caption (line breaks aside) is not imported (`ImageComment.Skipped.EqualsCaption`).
  The old comment has no id of its own, so it is keyed on the image's legacy id **made negative** (`Comment.LegacyId = -<image id>`;
  annotation ids are positive, so the two never meet). The rules are the same as for any imported comment: a comment you edited here is written
  over (`ImageComment.Updated.ChangedHere`), one you removed here comes back (`Restored.RemovedHere`), one the old iPath dropped, or whose
  image it deleted or hid, is removed here (`Updated.DeletedInLegacy` / `HiddenInLegacy`; `Updated.EqualsCaption` when the caption now
  says the same). In a blind-opinion case it is hidden like every other comment until the viewer has given their own.
- The magnification is stored as the old iPath had it (trimmed; "." stays; longer than 50 characters is cut and counted
  `Problem.Skipped.magnification:Truncated`; empty stays empty) and is shown as a small label with an "x" after it (`40` as `40x`)
  next to the title in the gallery tile and the image view. The old iPath wins here too.
- In the counts: `Caption` (reason `Title` or `Description`, or `Cleared` when the old iPath dropped a caption), `Magnification` and `ImageComment`,
  each by outcome; the progress line shows all three, and `ImageComment` counts among the rows written. All counts only, never a text.

**Old files (FILES1).** The content import turns every old `file` object of an imported case into a **File document**: the uploader's
name (else the stored name), the declared type (else the extension's, else neutral; a type longer than the column allows becomes
neutral, the name keeps the extension), the description, a comment on it stays on the document. No bytes are copied. The same
`check-legacy-images` run matches those rows against the share by the same key (`{id ÷ 1000}/{id}.data`; a wrong layout shows as all
files `Missing`) and prints the counts per kind (Image, File). `--sniff` only corrects a File's type for PDF, gzip and image signatures
and never flags a File; a File never needs conversion. In iPath a File shows as a tile with the file icon and its name, no preview,
and downloads **only as an attachment** (never opened in the browser, whatever its type, `text/html` included). Run the check pass
after every content import that brought new files. Details: `deploy/RUNBOOK.md`,
"Old images from a read-only share".

## Moving the old images into iPath's own store (MV1): built, not to be run until the maintainer decides

`move-legacy-images` copies the original of every image that is `OnShare` from the read-only old image folder into iPath's own store
(`Files__Root`, the default profile) and marks the row `Moved`. It is **built and tested with synthetic files only and has never been run
against the real share or a real database.** It is not part of the import and is **not to be run until the maintainer decides**; after the content
import and the check pass is the earliest it makes sense. It refuses without an explicit flag, so it cannot start by accident:

```powershell
dotnet run --project src/iPath.Api -- move-legacy-images --estimate          # read-only; no flag, no --target, no migration
dotnet run --project src/iPath.Api -- move-legacy-images --target <database name> --i-understand-this-copies-files [options]
```

Without `--i-understand-this-copies-files` (and without `--estimate`) it prints a short refusal and exits 2 before it migrates, opens the
database or opens the share. `--target` works as for the import commands.

- **`--estimate`** prints the number of `OnShare` rows and their total bytes: the free space the store needs. Size the disk from this
  before any real run.
- **Options:** `--limit <n>`, `--by-group <legacy group id>`, `--max-mb-per-minute <n>`, `--max-files-per-minute <n>`,
  `--concurrency <n>` (default 1, at most 4), `--stop-after <minutes>`.
- **Per row:** the share file is read (never written, renamed or deleted) while its SHA-256 is computed and streamed into the store under the
  normal key; the byte count must equal the recorded size (else the row stays `OnShare`, counted as a size mismatch); the written blob is
  read back (length and hash); then one short transaction sets profile, key, hash, size and `Moved`. A target blob that already has the
  same hash only gets its row updated. Any failure leaves the row `OnShare` and removes only the blob this run wrote.
  `Missing`, `NeedsConversion` and `Moved` rows are not touched. Thumbnails stay as they are.
- **Safety:** one import-like command at a time per database (the import lock); Ctrl+C stops after the current file (exit 2, run again to
  continue); a lost share folder or a write error on the store or database stops the run with exit 2 and never marks a row `Missing`.
  Output and logs carry counts only, no file names or paths.
- **Quota:** `Moved` rows count in the stored-bytes quota, so a move raises each user's stored bytes by the file sizes.

### Before the import: the target profile (STORE3)

If the community the old data goes into is to keep its files in Google Drive, **assign its storage profile before the content import** (Admin > System > Storage, tick the community; the community exists after the structure import).
From then on the content import writes an original that it has to copy itself (a file that arrives in a run) into **that community's profile**, placed by the live case, and the real path (placeholders registered as `OnShare`, no bytes written) is
unchanged. The old images are then copied over days with `move-legacy-images --to <profile>` (see the options below and `deploy/RUNBOOK.md`, "case.json, moving files into a profile, and the takeover into Drive"):

- `--to <profile id>`: the target (default: the server default profile, as before). The placement comes from the **live** case at move time.
- `--max-bytes-per-day <size>` (default `600GB`): the day's budget; the run ends cleanly when it is used up (exit 0) and says when to run it again; a refusal by Drive (quota, rate limit) stops the run at once (exit 2). Each run continues where the last stopped.
- The share is never written to or deleted from. The legacy "old system is erased" step waits until the last move is verified (OnShare count 0, Moved = total minus missing).
- A row that is already `Moved` keeps its profile on a later re-import; a re-import that changes a case title renames the Drive folder (the rename job), it never makes a second folder; and every case the import **changed** gets its `case.json`
  rewritten (an unchanged re-import writes nothing and queues nothing).
- Files already stored locally (an earlier import, uploads) move with `move-blobs --from <profile> --to <profile>`.

## Not yet

Real originals (S3), textslides (reports), legacy forms and videos, and decisions on the review lists all come later.
