# Deploy: checklist

Short and ordered. Details are in `RUNBOOK.md` (section numbers below), `PORTAINER.md` and `docs/first-real-import.md`. Placeholders
only: `<...>` is yours to fill in; no secret, share path or real address belongs in a committed file.

**Status: nothing here has been run on a production server.** TESTED = run on the developer machine, with synthetic data
(unit and integration tests, Podman). UNTESTED = written from the code. The marks are per step.

## 0. Before you start (both paths)

1. Build machine: the .NET SDK pinned in `global.json` (10.0.404, `rollForward: latestPatch`) and Node 22+. A machine without that SDK
   cannot build (`dotnet` stops with "compatible SDK not found"). The server needs only the ASP.NET Core 10 runtime (systemd path).
   The Portainer build uses the SDK inside the `mcr.microsoft.com/dotnet/sdk:10.0` image: **UNTESTED** that its version satisfies the pin.
2. Decide: mail on or off (`Mail__SenderAddress` empty = off), open registration (admin settings, after the first sign-in), who owns
   the backups (RUNBOOK section 6).
3. Have ready: the ICD-O FHIR folder (`ValueSet/`, `CodeSystem/`); optionally the old-images share, mounted **read-only** on the host.
4. **A database that already holds cases, documents or community content from before META1 cannot be migrated** (it refuses, see
   "Rollback and refusals"). A new or empty Postgres database is fine.

## 1. Settings (names only; the values are yours)

| Setting | Needed | Note |
|---|---|---|
| `App__PublicBaseUrl` | yes | https, trailing slash. Also required by every CLI command (the host refuses to start without it) |
| `ConnectionStrings__Postgres` | yes | `Host=localhost` (systemd) or `Host=db` (compose) |
| `AllowedHosts` | yes | `;`-separated host names. Containers: always add `localhost;127.0.0.1` (`<name>;localhost;127.0.0.1`): the container's health check sends `Host: localhost`, and without it the app stays unhealthy (with the Caddy profile Caddy never starts) |
| `Hosting__TrustedProxies__0` | yes behind nginx | systemd: `127.0.0.1`. Portainer stack: `Hosting__TrustedNetworks__0` instead |
| `Files__Root` | yes | systemd: `/opt/ipath/data/files`; containers: set by compose (`/data/files`) |
| `ValueSets__Folder` | recommended | systemd: path of the folder; containers: set to `/valuesets` by compose, host folder from `IPATH_VALUESETS_DIR`. The folder must exist and be readable by the service user (containers: uid 1654, `chmod -R a+rX`), else the app starts without value sets |
| `Files__LegacyImages__Folder` | optional | the old-images share, read-only; unset = off. Containers: see section 2b |
| `Mail__*`, `Authentication__Google__*` | optional | empty = off (RUNBOOK sections 1 and 3.6) |
| `Identity__Password__RequiredLength`, `...RequireDigit`, `...RequireLowercase`, `...RequireUppercase`, `...RequireNonAlphanumeric`, `...RequiredUniqueChars` | optional | defaults 10, true x4, 1. Any may be relaxed; the floor is a length of 8 (below it the host refuses to start) |
| `Files__MaxUploadBytes`, `Files__MaxStoredBytesPerUser`, `Files__MaxBytesPerUserPerDay` | optional | bytes; the two quotas default to 0 = no limit. `portainer-stack.yml` passes these three (and `Files__MaxUncompressedBytes`, `Cases__NewWindowDays`); any other setting, `RateLimiting__*` and `Identity__Password__*` included, needs an override file (RUNBOOK, "A plain VM without Portainer", "Settings the stack does not pass") |
| `Files__MaxUncompressedBytes` | optional | bytes a `.dzi.zip` may unpack to; default 4 times `Files__MaxUploadBytes`. Raise it when the upload limit is small and slides are large |
| `POSTGRES_PASSWORD` | compose and Portainer | same password in `ConnectionStrings__Postgres` for compose |

## 2a. Container path (compose or Portainer)

**Portainer** (builds from the repo): `PORTAINER.md`, "Add the stack" (variables `POSTGRES_PASSWORD`, `App__PublicBaseUrl`,
`AllowedHosts`; `IPATH_VALUESETS_DIR` for the folder). **Compose** (image built by `publish.ps1`), **PARTLY TESTED** (Podman):

```bash
pwsh ./deploy/publish.ps1 -Container tar -Tag <tag>              # on the build machine; artifacts/ipath-api.tar.gz
docker load -i artifacts/ipath-api.tar.gz                        # on the server
cp deploy/docker-compose.yml deploy/ipath.env.example .          # rename ipath.env.example to ipath.env, edit it, never commit it
export IPATH_IMAGE=ipath-api:<tag>
export IPATH_VALUESETS_DIR=<folder with ValueSet/ and CodeSystem/>
docker compose up -d && docker compose ps                        # both healthy after about a minute
curl -s http://127.0.0.1:8080/health                             # {"status":"Healthy","version":"X.Y.Z"}
docker compose exec ipath_server dotnet iPath.Api.dll create-admin you@your-domain your.name --by <your-name>
```

Backup first when updating (section 5 below). Update = new `IPATH_IMAGE` tag and `docker compose up -d`.

**Plain VM without Portainer** (the repository's `portainer-stack.yml` run with `docker compose`: host preparation, private-repository clone, proxy on another machine, switching off Caddy, update, rollback, backup, two stacks on one host): RUNBOOK, "A plain VM without Portainer".

## 2b. Old images from a read-only share (optional, both container flavours) **UNTESTED**

Neither shipped stack mounts the share (Podman refuses a missing bind source; Docker would create an empty folder and every image
would show as a placeholder). For `docker-compose.yml` add two lines to the `ipath_server` service and set `IPATH_LEGACY_IMAGES_DIR`
to the host mount point:

```yaml
    environment:
      Files__LegacyImages__Folder: /legacy-images
    volumes:
      - ${IPATH_LEGACY_IMAGES_DIR}:/legacy-images:ro
```

For `portainer-stack.yml` the same two lines are the optional override file `deploy/compose.legacy-images.yml` (**not run on a server yet**): a plain VM passes it
as a second `-f` file. A repository stack in Portainer cannot be edited and has one compose path: use a fork or branch of the
repository with the two lines in the stack file, or a *Web editor* stack (`PORTAINER.md`, "Old images from a read-only share").

The host mount itself must be read-only. The app does not start when `Files__Root`, the thumbnail or cache folder or a profile root
lies inside the share or the share inside one of them. A set but missing folder only logs a warning (placeholders).

## 2c. systemd path (Ubuntu behind nginx) **PARTLY TESTED** (the publish runs on Linux in a container; systemd, nginx, certbot not)

All in a root shell on the server; the full commands are RUNBOOK sections 3.1 to 3.6. In order:

1. 3.1 install nginx, Postgres, certbot, the ASP.NET Core 10 runtime; create user `ipath` and the folders.
2. 3.2 create the database user and database `ipath`.
3. `pwsh ./deploy/publish.ps1` on the build machine, copy `artifacts/publish` into a **new dated folder** (3.3), `ln -sfn` it to `/opt/ipath/current`.
4. 3.4 `/etc/ipath/ipath.env` from `ipath.env.example` (mode 600): the settings of section 1 above. Value sets: copy the folder to
   `/opt/ipath/valuesets`, readable by `ipath`, never writable. Old images: `Files__LegacyImages__Folder=<read-only mount point>`.
5. 3.5 `systemctl daemon-reload && systemctl enable --now ipath`; 3.6 certificate, then nginx.
6. First admin (the service's environment, as the service user):

```bash
systemd-run --pty --wait --collect --uid=ipath --gid=ipath \
  -p EnvironmentFile=/etc/ipath/ipath.env -p WorkingDirectory=/opt/ipath/current \
  -p NoNewPrivileges=yes -p ProtectSystem=strict -p ProtectHome=yes -p PrivateTmp=yes -p ReadWritePaths=/opt/ipath/data \
  /usr/bin/dotnet iPath.Api.dll create-admin you@your-domain your.name --by <your-name>
```

## 3. Verify after the start

| Check | Expect |
|---|---|
| `curl -s -H 'Host: <your host>' http://127.0.0.1:5000/health` (container: `http://127.0.0.1:8080/health`) | `{"status":"Healthy","version":"X.Y.Z"}` |
| Log (`journalctl -u ipath -n 100 --no-pager`; container: `docker compose logs ipath_server`) | `Applying database migrations for Npgsql` (first start), then `ICD-O value sets loaded: N value sets (...), M code systems, languages de, en`. A warning instead (`ValueSets:Folder is not configured`, the folder does not exist or holds no files) means the folder is not mounted or empty |
| Log, mail | `Mail is not configured (Mail:SenderAddress); outgoing mail stays queued` is expected while mail is off |
| Log, password rules | no line while the `Identity__Password__*` defaults are kept; relaxed rules give one warning `Password rules are weaker than the defaults: RequiredLength=8, RequireUppercase=false` (names and values of the relaxed rules only) |
| Log, old images | no warning when the share is reachable; `The legacy image folder is configured but does not exist: its images show as placeholders` when it is not |
| Log, refusal | the app stops with `This database predates META1 (content columns moved into JSON): recreate it, see docs/first-real-import.md` |
| Log, other | a missing or wrong setting stops the app with a message naming the key; a share that overlaps `Files__Root` stops it with `'Files:LegacyImages:Folder' is read-only: ...` |
| Browser | the sign-in page; sign in as the admin, choose the new password; a case page shows no Content-Security-Policy messages in the developer console (RUNBOOK 3.6, "Check on the server") |
| Admin > Communities | on a fresh install exactly one community, "Default Community" (the system default), with the new admin as its manager; `create-admin` created it. Rename it in Admin; nothing else is needed |
| Admin > System > Settings | the "Old images (read-only share)" card: "served from the read-only share" with counts per status, or "Off", or "cannot be reached" |
| Administration > System > Value sets tab (`GET /api/value-sets`) | the loaded sets with their languages and code counts. Nothing loaded: the page names the setting `ValueSets:Folder` and the folder name, and says to mount or copy the folder and restart |

## 4. Content import and the old images (optional)

Commands run against the production configuration (same environment as the web server), on the server or from your machine; order
and options: `docs/first-real-import.md` ("Full run", "Old images from the read-only share"). Server form: `dotnet iPath.Api.dll <command>`;
in the container `docker compose exec ipath_server dotnet iPath.Api.dll <command>`. All **UNTESTED on a server**; the import itself
was run only on the developer machine.

- Order: `import-legacy-users`, `import-legacy-structure`, `import-legacy-content`, then `check-legacy-images`. Every writing command needs
  `--target <database name>` (Postgres: the database, `ipath`); without it, or with another name, it exits with code 2 and writes nothing.
  `--estimate` and `--dry-run` need no `--target`, never migrate and stop with exit code 2 on a database that is not migrated.
- The legacy MySQL connection is `ConnectionStrings__LegacyIPath` (environment only). The `/api/dev` tools are not mapped in
  Production (`Hosting__EnableDevTools=true` would map them; not for a real server).
- One import-like command at a time per database: a second one stops with exit code 2 ("the import lock is not available").
  After an interruption run the same command again; `abandon-legacy-run --target <database name> [--group <legacy id>]` gives an
  unfinished run up.
- Re-imports: **the old system wins** for imported content (a change or removal made in iPath is overwritten or restored). Open point:
  no erasure reason exists yet, so a removal here comes back; it must exist before real users or public testing.
- `check-legacy-images --estimate` first, then `check-legacy-images --target <database name>` (`--sniff`, `--recheck`, `--by-group`,
  `--concurrency <n>`).
- **`move-legacy-images` is built but is not to be run before it is decided.** `move-legacy-images --estimate` only counts.

## 5. Back up before every update and every import

Database dump **and** the files folder (`Files__Root`); the value-set folder is not in the database: keep your own copy of it. The
old-images share is the source of record and is only ever read by iPath. Keep a copy of the environment file in your password manager
(it is in no backup). Commands: RUNBOOK section 6 (systemd) and 8d (compose); Portainer volumes in `PORTAINER.md`.

## 6. Rollback and refusals

- **No migration in the new release:** systemd `ln -sfn /opt/ipath/releases/<old date> /opt/ipath/current && systemctl restart ipath`;
  compose `export IPATH_IMAGE=ipath-api:<old tag> && docker compose up -d`; Portainer: *Reference* back to the previous commit or tag,
  Pull and redeploy.
- **The release added a migration:** stop the service, restore the backup taken before the update (database and files), then start the
  old release. Migrations since the last documented test run (12 Nov): `META1ContentJson` (moves no data; refuses a populated
  pre-META1 database), `QL1QuestionnaireLinks` (two new empty tables), `QL2DropExplicitVersion` (drops a column of the two link
  tables), `IMG1ImportStatus` (a nullable status column on the image rows, set to `NotChecked` for placeholders). Later sprints
  (FILES1, MV1, OW1, HX1, QUOTA1, FX1, FX2, N2) added none.
- **Migration refusal** (a populated database from before META1): the database is untouched. Recreate it and import again (RUNBOOK
  section 5; `docs/first-real-import.md`, "After META1"): systemd `sudo -u postgres dropdb ipath && sudo -u postgres createdb -O ipathuser ipath`;
  compose: remove the stack's volumes (**this deletes the data**) and start again.
- **Refused to start because of the share:** unset `Files__LegacyImages__Folder` or move the share outside the store folders, restart.
