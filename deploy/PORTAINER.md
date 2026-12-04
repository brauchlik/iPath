# Deploy from Portainer (build from the GitHub repo, no registry)

Portainer clones the repository, builds the image on the server with the root `Dockerfile` (UI, API, runtime image) and runs
`deploy/portainer-stack.yml`: `ipath_server`, `db` (postgres:17-alpine), a one-shot `volume_owner`, volumes `pgdata` and `ipath_data`.
Nothing secret is in the repository: every setting is a Portainer environment variable.

## Before you start

- The server needs about 3-4 GB RAM for the build (Node and the .NET SDK), a few GB of disk, and internet access to GitHub,
  Docker Hub (`docker.io`), `mcr.microsoft.com`, npm and NuGet.
- A TLS proxy (nginx, see `RUNBOOK.md` section 3.6) in front, forwarding to `127.0.0.1:8080`. The stack publishes the port on
  `127.0.0.1` only. A proxy on another machine needs more settings: `RUNBOOK.md`, "A plain VM without Portainer", "Proxy on another machine".
- The build uses the SDK inside the `mcr.microsoft.com/dotnet/sdk:10.0` image, which must satisfy the pin in `global.json` (10.0.404, `rollForward: latestPatch`: the same feature band, 10.0.4xx). Not verified on a server: if the build stops with "compatible SDK not found", compare `docker run --rm mcr.microsoft.com/dotnet/sdk:10.0 dotnet --version` with `global.json` and tell the developers (changing the pin is their decision).
- A GitHub **fine-grained personal access token**, created by you: Settings > Developer settings > Fine-grained tokens, resource
  owner = the repository's owner, **Only select repositories** = this repository, permission **Contents: Read-only** (nothing else),
  short expiry. Never put it in the repository or in a stack variable.

## Add the stack

1. Portainer > Stacks > Add stack > name `ipath` > **Repository**.
2. Repository URL: the repository's HTTPS clone URL (`https://github.com/<owner>/<repo>`). Reference: `refs/heads/main`.
   Compose path: `deploy/portainer-stack.yml`.
3. Authentication on: user name = your GitHub user, personal access token = the fine-grained token.
4. **Environment variables** (Advanced mode lets you paste `NAME=value` lines):

| Variable | Required | Meaning |
|---|---|---|
| `POSTGRES_PASSWORD` | yes | database password; generate with `openssl rand -hex 24` (hex only: safe in the connection string) |
| `App__PublicBaseUrl` | yes | public address with https and a trailing slash, e.g. `https://ipath.example.org/` |
| `AllowedHosts` | yes | host names the app answers to, `;`-separated, e.g. `ipath.example.org;localhost;127.0.0.1` |
| `IPATH_PORT` | no, 8080 | host port on the machine |
| `IPATH_BIND` | no, 127.0.0.1 | host address the port is published on |
| `IPATH_TAG` | no, portainer | tag of the built image (set it to the date or commit to keep older images for a rollback). **Two stacks on one host** (for example test and demo) must not both build `ipath-api:portainer`: the second build overwrites the first one's tag. Give each stack its own `IPATH_TAG`, or let the second stack reuse the image the first one built (a plain VM: `RUNBOOK.md`, "A plain VM without Portainer", "Two stacks on one host") |
| `IPATH_COMMIT`, `IPATH_BUILT_ON` | no, `unknown` and empty | build arguments (VERSION2): the short commit (`e74e608e`) and the UTC build time (`2026-12-04T12:30:00Z`); the About page and `GET /api/version` show them. Portainer cannot compute them, so set them when you redeploy a new commit (a plain VM: `RUNBOOK.md`, "A plain VM without Portainer", exports them next to `IPATH_TAG`) |
| `Hosting__TrustedNetworks__0` | no, 172.16.0.0/12 | the network the proxy reaches the container from; narrow it if you can |
| `Mail__SenderAddress` | no | empty = mail off (queued, nothing sent); an address of your domain switches it on |
| `Mail__SenderName`, `Mail__Host`, `Mail__Port`, `Mail__Security`, `Mail__Username`, `Mail__Password` | no | SMTP settings (defaults: iPath, smtp.example.org, 587, StartTls, empty) |
| `Authentication__Google__ClientId`, `Authentication__Google__ClientSecret` | no | both empty = Google sign-in off |
| `Files__MaxUploadBytes` | no, 4 GB | one upload, in bytes |
| `Files__MaxStoredBytesPerUser`, `Files__MaxBytesPerUserPerDay` | no, empty | quotas per user in bytes; empty or `0` = unlimited (the day total is kept in memory: a restart starts the day afresh) |
| `Files__MaxUncompressedBytes` | no, empty | what a `.dzi.zip` slide may unpack to, in bytes; empty = 4 times `Files__MaxUploadBytes` |
| `Cases__NewWindowDays` | no, empty | how many days a case or comment counts as "new"; empty = 30 |
| `OpenTelemetry__Enabled` | no, false | `true` sends traces and metrics to an OTLP collector (RUNBOOK, "Telemetry export"); needs `OTEL_EXPORTER_OTLP_ENDPOINT` |
| `OpenTelemetry__Logs__Enabled` | no, false | `true` also sends logs (only with `OpenTelemetry__Enabled=true`) |
| `OpenTelemetry__ServiceName` | no, iPath.Api | service name in Grafana |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | no, empty | collector address as the container sees it (empty with the switch on = `http://localhost:4317`, the container itself; the app logs a warning), e.g. `http://<collector-host>:4317`; `localhost` is the container itself, not the host |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | no, grpc | `grpc` (port 4317) or `http/protobuf` (port 4318) |
| `OTEL_EXPORTER_OTLP_HEADERS` | no, empty | secret if the collector needs a header (`key=value`) |
| `IPATH_VALUESETS_DIR` | no, `/opt/ipath/valuesets` | host folder with the ICD-O files (next section) |

The stack passes only the variables above to the container. Any other setting (`RateLimiting__*`, `Identity__Password__*`, `Mobile__*`, `Files__MaxImagesPerCase`) set as a stack variable does nothing: it needs a line in an override file (`RUNBOOK.md`, section "A plain VM without Portainer", "Settings the stack does not pass"). A repository stack has one compose file: use a fork or branch of the repository whose stack file has the extra lines, or a stack of type *Web editor* with the file pasted in.

5. **Deploy the stack.** The first build takes several minutes. Both containers become healthy after about a minute; check
   `https://<your host>/health` answers `{"status":"Healthy","version":"…"}`.

## ICD-O value sets

The stack mounts the operator's ICD-O FHIR files read-only at `/valuesets` (`ValueSets__Folder`). Put `ValueSet/` and `CodeSystem/` (the `.json` files, outside any repository, WHO licence) in the host folder `IPATH_VALUESETS_DIR` (default `/opt/ipath/valuesets`) before the first start. Without them the app still starts and checks codes by their pattern only (one warning in the log).

- **The folder must exist before the deploy.** Docker creates a missing bind source as an empty folder owned by root (the app then starts without value sets); Podman refuses to start the container. Create it first.
- **The container user must be able to read it.** The app runs as uid 1654, not as root and not as your login. The folder and both sub-folders need read and enter rights for everybody (`r-x`), the files read rights: `chmod -R a+rX /opt/ipath/valuesets`. Folders copied with `scp` or created under `umask 077` are `drwx------` and the app cannot read them: it still starts, logs `The value-set folder could not be read (UnauthorizedAccessException)` and has no value sets. Check the log line `ICD-O value sets loaded: N value sets` after the first start (Administration > System > Value sets shows the same).
- Keep the files out of git and read-only for the app (the stack mounts them `:ro`).


## Old images from a read-only share (optional)

The stack does not mount the share, and a repository stack cannot be edited in Portainer, so there are two ways:

1. Use `deploy/compose.legacy-images.yml` (**not run on a server yet**) as a second compose file. A plain VM does this with `docker compose -f portainer-stack.yml -f compose.legacy-images.yml up -d` (`RUNBOOK.md`, "A plain VM without Portainer"). Whether your Portainer edition accepts a second compose path in a repository stack is not verified here.
2. In Portainer: a fork or branch of the repository whose `deploy/portainer-stack.yml` has the same two lines (`Files__LegacyImages__Folder: /legacy-images` under `environment`, `- ${IPATH_LEGACY_IMAGES_DIR}:/legacy-images:ro` under `volumes`), used as the stack's *Reference*; or a *Web editor* stack with the file pasted in.

`IPATH_LEGACY_IMAGES_DIR` is the host mount point (itself mounted read-only; the folder must exist). Unset `Files__LegacyImages__Folder` = the feature is off. A set but missing folder only logs a warning and the images show as placeholders; a share that overlaps the store folders stops the app at start. Details and the `check-legacy-images` command: `RUNBOOK.md`, "Old images from a read-only share".

## First start

Portainer > Containers > `ipath-ipath_server-1` > Console > Command `/bin/bash` > Connect, then (interactive, so you type the
password there; it is never an argument or in a log):

```bash
dotnet iPath.Api.dll create-admin you@your-domain your.name --by <your-name>
```

The user name (second argument) is 3 to 50 characters of letters `a-z A-Z`, digits and `- . _ +`: no spaces, no umlauts, no `@`. Anything else gives `The user name is not valid; nothing changed.` The password follows the password rules (10 characters with upper case, lower case, digit and symbol unless relaxed, `RUNBOOK.md` section 3.5, "Password rules").

Optional demo content, on a test or demo host only, after the operator has switched the demo flag on (see the DEMO1 report (project archive); the flag is never part of the stack file or anything else under `deploy/`, a test scans for it).
Pass the flag and the password **per command**, by name (`-e NAME` without a value takes it from the calling shell), from a root-only file, with `docker exec` or `docker compose exec` inside the running container, not through Portainer's console history and never as a stack variable:

```bash
docker exec -i -e <demo flag> -e Demo__Password ipath-ipath_server-1 dotnet iPath.Api.dll seed-demo --admin-password-to-stdout > admin-password.txt
```

`Demo__Password` is the password of `demo-viewer` and `demo-author` only (one shared password for both); without it those two get new generated passwords at every run, printed once on stderr, so set it for any unattended reset. `demo-admin` always gets a new random password at every seed run,
which is shown to nobody unless `--admin-password-to-stdout` is given: then stdout is that password and nothing else (the log and all messages go to stderr).
`Demo__SlidesFolder` (optional, a read-only mounted folder of `*.dzi.zip`) adds slide cases. The whole demo host (nightly reset, quotas, slides) is in `deploy/demo/`.

### How to sign in as demo admin

The password of `demo-admin` is new at every seed run (on a demo host: at every nightly reset) and is kept only in the root-only file `/opt/ipath-demo/admin-password.txt`, written by `deploy/demo/reset-demo.sh`.
Read it with `sudo cat /opt/ipath-demo/admin-password.txt`, then sign in as `demo-admin`. If the file is missing, the last reset failed: run `sudo /opt/ipath-demo/reset-demo.sh` (1 to 2 minutes, it deletes and re-seeds the demo), then read the file.
The seeded cases are `3 x n` days old and `Cases:NewWindowDays` is 30, so they all count as new for an account that has not opened them. Details: `deploy/demo/README.md`.
Then sign in, choose the new password and, if wanted, open registration in the admin settings (`RUNBOOK.md` section 4).

## Updates and rollback

- **Manual:** Stacks > ipath > Pull and redeploy (tick *Re-build image*).
- **Automatic (GitOps):** Stacks > ipath > GitOps updates: **Fetch interval** (polling, e.g. 5 minutes) or the **webhook** shown
  there (call it from a GitHub webhook). Every change on `main` then rebuilds on the server and restarts the app.
  For a test site this is fine; for anything else pin a tag or commit in *Reference* and update by hand.
- On a plain VM without Portainer the same stack file is run with `docker compose`: update, rollback and backup there are in `RUNBOOK.md`, "A plain VM without Portainer".
- **Back up first.** Migrations run when the app starts and may not be reversible (`RUNBOOK.md` section 5).
- **Rollback:** set *Reference* to the previous commit or tag (`refs/tags/<tag>`), then Pull and redeploy. A migration that
  already ran stays: restore the database dump too if the schema changed.

## Backup and logs

- Database: Containers > `ipath-db-1` > Console: `pg_dump -U ipathuser -Fc ipath > /tmp/ipath.dump`, then copy it out; or run
  `docker exec ipath-db-1 pg_dump -U ipathuser -Fc ipath > ipath.dump` on the host. The dump holds the Data Protection keys and, encrypted with them, the SMTP
  password of the mail settings: keep it private and encrypt off-site copies. Never delete rows of `DataProtectionKeys`
  (the SMTP password would have to be entered again).
- Volumes to back up: `pgdata` (database) and `ipath_data` (originals and thumbnails). Portainer prefixes the names with the stack
  name (`ipath_pgdata`, `ipath_ipath_data`). Removing the stack with *Remove associated volumes* ticked **deletes the data**.
- Logs: Containers > `ipath-ipath_server-1` > Logs. Harmless: the notice that Data Protection keys in the database are not encrypted at rest; `Overriding HTTP_PORTS '8080'` (the image and the stack both set the address); and, on a first start with an empty database, possibly one `Failed executing DbCommand` error naming `__EFMigrationsHistory` (EF Core looks for its history table before it creates it; seen once on a test install, not confirmed as the cause). Npgsql's `libgssapi_krb5` line: the app now adds `GSS Encryption Mode=Disable` to its Postgres connection string, which should silence it (not yet confirmed on a server); a value you set yourself in the connection string wins.

## Internal network (LAN) with HTTPS

For a server reached only from the LAN (example host name `<lan-name>`) without your own proxy: the stack has an optional Caddy
service (profile `https`) that terminates TLS with a self-signed internal CA and forwards to the app. The app sees `https` and
the original host through `X-Forwarded-Proto/Host` (the default `Hosting__TrustedNetworks__0` covers the compose network), so the
Secure cookies are sent.

Add these stack environment variables (in addition to `POSTGRES_PASSWORD`):

| Variable | Value |
|---|---|
| `COMPOSE_PROFILES` | `https` (starts the `caddy` service; leave it unset for the stack without Caddy) |
| `IPATH_HOSTNAME` | `<lan-name>` (the name clients type; becomes the certificate name) |
| `AllowedHosts` | `<lan-name>;localhost;127.0.0.1` (**keep `localhost;127.0.0.1`**: the container's own health check sends `Host: localhost`, the app answers 400 to a host that is not listed, the container stays unhealthy and `caddy`, which waits for it, never starts) |
| `App__PublicBaseUrl` | `https://<lan-name>:8443/` |
| `IPATH_HTTPS_PORT` | optional, default `8443`; if you change it, change `App__PublicBaseUrl` to match |

Then open `https://<lan-name>:8443` and accept the certificate warning once. Notes:

- The name must resolve on the LAN (DNS or hosts file) and the host port (8443) must be open in the host firewall.
- To avoid the warning on other machines, install Caddy's root CA there as a trusted root: copy it from the `caddy_data` volume
  (`/data/caddy/pki/authorities/local/root.crt`, e.g. `docker cp ipath-caddy-1:/data/caddy/pki/authorities/local/root.crt .`).
  The volume keeps the CA across redeploys; removing it with the stack creates a new CA.
- The app port stays on `127.0.0.1:8080` (`IPATH_BIND`/`IPATH_PORT`); only Caddy listens on the LAN.
