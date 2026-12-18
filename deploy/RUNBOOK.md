# iPath deployment runbook

For the operator. Placeholders only: `ipath.example.org` is the example host name (use the name of your own site); every `<...>` is yours to fill in. Never put a real
password, key or address in a file that is committed.

**Start with `deploy/CHECKLIST.md` ("Deploy: checklist"): the ordered steps, the settings, what to verify and the rollback.** This runbook holds the details.

> **STATUS: DRAFT.** Each section carries a mark: **[UNTESTED]** was written from the code and has not been run; **[TESTED: ...]** was run on
> the developer machine (synthetic data), the mark says what exactly. **Nothing here has been run on a production server.** Build from `main`.

**Order of this document:** 1 what you decide, 2 build, 3 **Ubuntu with Kestrel as a systemd service behind nginx (the main
path)**, 4 first admin, 5 update and rollback, 6 backup, 7 where to look, 8 Docker or Podman (second path), 9 IIS (notes only).

## 1. What you get and what you decide

One publish gives one folder (or one container image) with the API and the built UI inside. The API serves the UI itself; there
is no second web server for the UI. In front of it sits a proxy that ends TLS (nginx; on IIS, IIS itself).

Decisions that are the operator's:

1. Which address sends mail, and may a test site mail real people? Without `Mail__SenderAddress` the app starts and logs one warning
   ("Mail is not configured"); mails stay queued and nothing is sent, no attempts, no failures. Sending starts after you set the mail
   variables and **restart the service**; the queued mails then go out. A Developer can check with `GET /api/mail/status` (`{configured}`)
   or on the mail queue screen. `create-admin` and the first sign-in need no mail.
2. Who owns the Postgres backups, and where do they go (section 6)?
3. **Open registration** is a setting, default closed on a fresh database: nobody can register until an admin opens the default
   community for registration in the admin settings. Decide on the day.

Common to every host:

| What | Value |
|---|---|
| Database | Postgres (`ConnectionStrings__Postgres`); the provider is set in `appsettings.Production.json` |
| Secrets | environment variables only; template `deploy/ipath.env.example`; nothing secret is in git |
| Migrations | applied by the app when it starts (one instance, one server). Take a backup before every update (section 5) |
| Health | `GET /health` answers `{"status":"Healthy","version":"X.Y.Z"}` and nothing else (HTTP 200; 503 when Unhealthy) |
| Data Protection keys | stored in the database, **not encrypted at rest** (nothing to configure). They are part of every database dump, and with them anyone can forge a sign-in cookie **and read the outgoing mail (SMTP) password, the Google and OpenID Connect client secrets and the Firebase push key (service-account JSON) saved in the settings, which are encrypted with those same keys**. **Never delete rows of `DataProtectionKeys`**: the saved SMTP password then cannot be read and must be entered again. Keep dumps mode 0600 in a 0700 folder and off-site copies encrypted (section 6). Acceptable for the test site; before real users protect them with a certificate (end of section 6) |
| First admin | `create-admin` (section 4); no default account exists. On an empty database it also creates the community "Default Community" (the default), and the admin manages it; rename it in Admin |
| Developer tools (`/api/dev/...`) | not available in Production (the legacy import runs on your own machine) |
| Headers | the app sends HSTS, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy` and a Content-Security-Policy |
| Registered paths on the server (this runbook) | app `/opt/ipath/releases/<date>`, link `/opt/ipath/current`, data `/opt/ipath/data/files`, environment `/etc/ipath/ipath.env` (the same names iPath.NET uses under `/opt/ipath`) |

## 2. Build once: the publish  [TESTED: `deploy/publish.ps1` on Windows (.NET 10.0.403, Node 26): UI build, publish folder with `wwwroot`, container archive]

On the machine where you build (the .NET SDK pinned in `global.json`, 10.0.404 with `rollForward: latestPatch`, and Node 22+; without that SDK `dotnet` stops with "compatible SDK not found"):

```powershell
pwsh ./deploy/publish.ps1        # PowerShell 7 (not Windows PowerShell 5.1); builds the UI, publishes to artifacts/publish
```

`artifacts/publish` holds `iPath.Api.dll`, `wwwroot/` (the built UI), `appsettings.json` and `appsettings.Production.json` (no
secrets; `appsettings.Development.json` is not part of it). A publish without the built UI fails on purpose. The folder is the same
for every host; it needs only the ASP.NET Core 10 runtime on the server.

## 3. Ubuntu: Kestrel as a systemd service behind nginx  [PARTLY TESTED]

*Tested on the developer machine:* the published app starts on Linux (the same publish output, in a container) against Postgres, applies
its migrations, answers `/health` and serves the UI; `deploy/nginx-ipath.conf` passes `nginx -t` on Ubuntu 24.04 (nginx 1.24, which
is why the template uses `listen 443 ssl http2;`); `deploy/systemd-ipath.service` passes `systemd-analyze verify`.
*Not tested (needs a real Ubuntu server):* systemd itself, the `apt` package names, certbot, nginx in front of the running app
(upload, live stream), file permissions of the service user.

Ubuntu 24.04 (or later). **Run everything below on the server in a root shell: `sudo -i`** (the commands have no `sudo`; redirects into
`/var/backups` need root). DNS: `ipath.example.org` must point at the server, and ports 80 and 443 must be open
(`ufw allow 'Nginx Full'` if ufw is active; keep `OpenSSH` allowed). From your build machine copy the `deploy/` folder (the publish
folder does not contain it): `scp -r deploy <you>@<server>:/tmp/ipath-deploy`.

**3.1 Install once**

```bash
apt update && apt install -y nginx postgresql certbot python3-certbot-nginx software-properties-common
apt-cache policy aspnetcore-runtime-10.0      # empty "Candidate": 24.04 has it only in the .NET backports PPA
add-apt-repository -y ppa:dotnet/backports && apt update
apt install -y aspnetcore-runtime-10.0
dotnet --list-runtimes                        # Microsoft.AspNetCore.App 10.0.x; /usr/bin/dotnet must exist (the unit uses it)
useradd --system --home /opt/ipath --shell /usr/sbin/nologin ipath
mkdir -p /opt/ipath/releases /opt/ipath/data/files /etc/ipath
chown -R ipath:ipath /opt/ipath/data
```

**3.2 Database.** Generate the password with `openssl rand -hex 24` (hex only: safe in SQL, in a connection string and in an env
file) and keep it for the env file. `createuser --pwprompt` keeps it out of your shell history:

```bash
sudo -u postgres createuser --pwprompt ipathuser       # paste the password twice
sudo -u postgres createdb -O ipathuser ipath
```

**3.3 Install the release.** Copy `artifacts/publish` from your machine into a **new, dated folder** on the server, never into one
that exists (`scp -r` into an existing folder nests the new build one level down and you would run the old one):

```bash
# on your machine:
scp -r artifacts/publish <you>@<server>:/tmp/ipath-publish-2026-11-12
# on the server:
R=/opt/ipath/releases/2026-11-12                 # one folder per release, named by date
mkdir -p $R && cp -r /tmp/ipath-publish-2026-11-12/* $R/
ln -sfn $R /opt/ipath/current
ls -l /opt/ipath/current/iPath.Api.dll           # the date must be the build's
```

**3.4 Environment.** `cp /tmp/ipath-deploy/ipath.env.example /etc/ipath/ipath.env`, edit every `<...>`, then
`chmod 600 /etc/ipath/ipath.env` (owner root; systemd reads it, the service user does not need to). Set at least:
`App__PublicBaseUrl`, `ConnectionStrings__Postgres` (user `ipathuser`, `Host=localhost`), `AllowedHosts`,
`Hosting__TrustedProxies__0=127.0.0.1` (nginx runs on the same machine), `Files__Root=/opt/ipath/data/files`, `ValueSets__Folder` (section "ICD-O value sets") and, if used, `Files__LegacyImages__Folder` (section "Old images"). Every CLI command (sections 4 and 5) reads the same file and refuses to start without `App__PublicBaseUrl`. Mail and Google: leave
the lines empty/commented as shipped until you have the values (an unconfigured install is detected by the empty values; left-over
`<...>` placeholders would count as configured). **Keep a copy of this file in your password manager**: it is in no backup.

**3.5 Service**

```bash
cp /tmp/ipath-deploy/systemd-ipath.service /etc/systemd/system/ipath.service
systemctl daemon-reload && systemctl enable --now ipath
journalctl -u ipath -f        # wait for "Now listening on: http://127.0.0.1:5000", then Ctrl+C
curl -s -H 'Host: ipath.example.org' http://127.0.0.1:5000/health     # {"status":"Healthy","version":"…"}
```

The first start creates the tables (log line "Applying database migrations for Npgsql..."). On an empty database the log may show one `[ERR] Failed executing DbCommand` naming `__EFMigrationsHistory`: EF Core looks for its history table before it creates it (seen once on a test install; not confirmed as the cause). The app goes on and answers `/health`. A harmless `Overriding HTTP_PORTS '8080'` warning appears in the container, where the image and the stack both set the address. A wrong or missing setting stops the
service with a message naming the key. With no mail configured the log has one warning "Mail is not configured": expected.

**Password rules.** The defaults (10 characters, upper case, lower case, a digit, a symbol) need no setting. To relax them set
`Identity__Password__RequiredLength` (8 or more), `Identity__Password__RequireDigit`, `...RequireLowercase`, `...RequireUppercase`,
`...RequireNonAlphanumeric` (each `true` or `false`) and `Identity__Password__RequiredUniqueChars` (a number) in `ipath.env`
(see `ipath.env.example`), then restart. The floor: a `RequiredLength` below 8 stops the service with a message naming the setting.
Anything else weaker than the defaults starts normally and logs one warning at start, `Password rules are weaker than the defaults:
RequiredLength=8, ...` (names and values only). The register, reset, change and set-password pages and the CLI `create-admin` /
`admin reset-password` all follow the configured rules; existing passwords stay valid.

**3.6 nginx and TLS.** Get the certificate **first** (the site file names it, and `nginx -t` fails until it exists), then enable
the site:

```bash
mkdir -p /var/www/html && certbot certonly --webroot -w /var/www/html -d ipath.example.org --deploy-hook "systemctl reload nginx"   # the default site still answers on port 80 and serves /var/www/html
cp /tmp/ipath-deploy/nginx-ipath.conf /etc/nginx/sites-available/ipath     # host name already in the file; change it if yours differs
ln -s /etc/nginx/sites-available/ipath /etc/nginx/sites-enabled/ipath
rm /etc/nginx/sites-enabled/default
nginx -t && systemctl reload nginx
certbot renew --dry-run                       # renewal goes through the port-80 block (the acme-challenge location of the template): prove it today, not in 60 days
```

**The template's new parts (acme-challenge location, `upstream`) have not been run on a server yet**; run `nginx -t` and `certbot renew --dry-run` before relying on them. What the template does (change nothing without reason): redirects http to https (inside `location /`, next to an `acme-challenge` location: a server-level `return 301` would redirect the certbot challenge too and renewal would fail); one `upstream` block names the app address (`127.0.0.1:5000` for systemd, `127.0.0.1:8080` for a container stack, `<vm-address>:8080` for a stack on another machine); HTTP/2 to the browser; passes `Host`,
`X-Forwarded-For/-Proto/-Host`; `client_max_body_size 4100m`, no request buffering and 600 s timeouts for the case image upload
(the API's own cap is `Files__MaxUploadBytes`, 4 GB; a host with small upload limits drops that location, see `deploy/demo/nginx-demo.conf`); no buffering, no gzip and a 60 s read timeout for the live notification stream
`/api/notifications/stream`; everything else with a 4 MB body limit (questionnaire files) and big downloads streamed straight
through. The app sends HSTS and the other security headers itself.

**Renewal check.** `certbot certificates` shows the expiry; `/etc/letsencrypt/renewal/<name>.conf` shows the authenticator the certificate was issued with. A certificate issued with another authenticator (apache, or nginx before a move) can fail to renew without a visible error: re-issue it with the `--webroot` command above, and keep the `--deploy-hook` so that nginx reloads after each renewal. Read the expiry date a month before it matters.

Sign-in providers (Google, and optionally a generic OpenID Connect provider such as Keycloak). **Preferred: Administration > System > Sign-in**, signed
in as a system admin (saving asks for the authenticator code, ADMIN2FA1). Register the redirect address shown there at the provider (Google:
`<App__PublicBaseUrl>api/account/google/signin`; generic: `<App__PublicBaseUrl>api/account/oidc/signin`), enter the client id and the secret
(and for OpenID Connect the authority, for Keycloak the address of the realm, `https://<host>/realms/<realm>`), switch it on, save, and press "Check
configuration". A change takes effect at once; no restart. The secrets are stored encrypted with the Data Protection key ring, like the SMTP password
(never delete rows of `DataProtectionKeys`: a secret that can no longer be read is shown as "can no longer be read" and the provider is off until it is entered again).

The environment variables still work and are the fallback: `Authentication__Google__ClientId/ClientSecret` and `Authentication__Oidc__Authority/ClientId/ClientSecret`
(optionally `DisplayName`) in the env file, then `systemctl restart ipath`. **Which one is in use:** once anything is saved in the admin area for a provider
(also "switched off"), the saved settings win; with nothing saved there, the environment is used, so an install made before this setting keeps working
untouched. To go back to the environment, empty the provider's fields in the admin area, remove its secret and save. The block shows the source in use, and the
Server page shows it as `SignIn:<provider>:Source` (never a secret). An `http://` authority is refused, in the admin area and at start for the environment,
unless `Authentication__Oidc__RequireHttpsMetadata=false` (a local test provider only; an environment setting, not an admin one). The provider's
`email_verified` links sign-ins to existing accounts with that address (`docs/api-for-ui.md`, section 3): use a provider whose admins you trust.

**A provider behind your own certificate authority** (an internal Keycloak): trusting that CA is a setting of the server, never of the admin area. If "Check
configuration" answers "the server does not trust the certificate of the provider", put the CA certificate (PEM) on the server and either install it in the
system store (`cp ca.crt /usr/local/share/ca-certificates/ && update-ca-certificates`, Debian and Ubuntu; then restart `ipath`), or point the service at a bundle:
`SSL_CERT_FILE=/etc/ipath/ca-bundle.pem` in the env file, where the bundle is the system's own bundle plus your CA
(`cat /etc/ssl/certs/ca-certificates.crt ca.crt > /etc/ipath/ca-bundle.pem`; the variable replaces the default list, and Google must stay reachable). In a
container, mount that bundle read-only and set `SSL_CERT_FILE` to its path inside the container. Restart, and run the check again. An address that is wrong
shows as "could not be reached", a wrong realm path as an error status.

Then open the site: the sign-in page offers the providers that are on. Next: section 4.

**Check on the server, once:** sign in, open a case with a slide, and watch the browser's developer console for Content-Security-Policy
messages. The policy was checked against the UI code, not against every slide format: slides compressed with LERC or ZSTD use
WebAssembly, which `script-src 'self'` blocks (it would need `'wasm-unsafe-eval'`). Common JPEG/LZW/Deflate slides are fine. Report
a CSP message; do not loosen the policy yourself.

Import commands on a server (`import-legacy-*`, `check-legacy-images`, `abandon-legacy-run`): same run form as `create-admin` below, `ConnectionStrings__LegacyIPath` in the environment, every writing command with `--target <database name>`; see `docs/first-real-import.md`. **[UNTESTED on a server]** A writing `import-legacy-content` run also writes a review playbook (case links and legacy ids, no content text) into the parent folder of `Files__Root`: it names real cases, so keep it off shared folders, out of git, tickets and logs; do not put `Files__Root` directly under a drive or volume root, and note that a volume backup (`tar -C /data .`) contains the playbooks, so keep backups private; the run prints only its file name (`docs/first-real-import.md`, "The review playbook").

A group `Failed:JobException` after two slow attempts: run the same command again; it resumes.

**After a large import (a bulk load of cases, comments or visits): run `VACUUM (ANALYZE)`** on the database, no downtime: systemd/host install `sudo -u postgres psql -d ipath -c 'VACUUM (ANALYZE)'`, container install `docker compose exec -T db psql -U ipathuser -d ipath -c 'VACUUM (ANALYZE)'`. A bulk load leaves the Postgres statistics empty or stale until autovacuum catches up (minutes to hours), and with empty statistics the case list and the sidebar counts can choose plans that take many seconds (on a synthetic copy of the real volume a sidebar count ran into a 30 s timeout until statistics existed). Do it after the last import run of a session and before you judge the speed. The app connects with `jit=off` (Postgres' JIT compiler cost 1 to 2 s per list query at that volume): it appends `-c jit=off` to the `Options` of the connection string unless your `Options` already sets `jit`. The app also appends `GSS Encryption Mode=Disable` to the connection string: iPath does not use Kerberos, and Npgsql otherwise tries GSS encryption first and logs a harmless `Cannot load library libgssapi_krb5` line in the container image, which has no such library. An explicit `GSS Encryption Mode` in your connection string wins. That the log line really disappears in a Linux container is **not verified yet** (the unit test only checks the connection string). A connection pooler such as PgBouncer must accept the `options` startup parameter (`ignore_startup_parameters = options` in its settings), or set `jit = off` for the database yourself (`ALTER DATABASE ipath SET jit = off;`) and the pooler may drop the parameter.

## 4. The first admin: `create-admin`  [command TESTED on Sqlite and Postgres and inside the container; the `systemd-run` line is UNTESTED]

No default account exists. Run this **once**, right after the first start, in the root shell on the server. It needs the service's
environment and no mail settings. The form below runs as the service user with the service's environment and sandbox, asks for the
password (typed twice, hidden) and names you in the audit; keep `--pty` (without it the output, including a generated password,
goes to the journal):

```bash
# Ubuntu / systemd
systemd-run --pty --wait --collect --uid=ipath --gid=ipath \
  -p EnvironmentFile=/etc/ipath/ipath.env -p WorkingDirectory=/opt/ipath/current \
  -p NoNewPrivileges=yes -p ProtectSystem=strict -p ProtectHome=yes -p PrivateTmp=yes -p ReadWritePaths=/opt/ipath/data \
  /usr/bin/dotnet iPath.Api.dll create-admin you@your-domain your.name --by <your-name>
# add --generate-password to get a generated one shown once on the screen (prefer the typed one if your terminal is recorded)

# container (section 8; --by names you, the default would be the container user "app"; no -T: the prompt needs the terminal)
docker compose exec ipath_server dotnet iPath.Api.dll create-admin you@your-domain your.name --by <your-name>
# IIS (section 9, elevated PowerShell in the site folder)
dotnet .\iPath.Api.dll create-admin you@your-domain your.name
```

The user name (second argument) is 3 to 50 characters of letters `a-z A-Z`, digits and `- . _ + `, nothing else: no spaces, no umlauts, no `@` (a name must never look like an address). Otherwise the command prints `The user name is not valid; nothing changed.` The password follows the password rules (section 3.5).

What it does: creates a confirmed, active account with the system-admin role. You type the password twice (hidden), or it is
generated and shown once; it is never an argument and never written to a log. The account must choose a new password at the first
sign-in. It refuses when a system admin exists already (`--force` for a recovery) and when the address or user name is taken; it
is audited as the server's shell with the operator (`--by <name>`; the default is the OS user, which under `--uid=ipath` would be
`ipath`) and records when `--force` was used. It never runs by itself.

Locked out later: `admin reset-password <email-or-user-name>`, `admin unlock ...`, `admin unban ...`, `admin reset-2fa ...` (run the same way as above, in
place of `create-admin ...`). `create-admin --force` is only for "no admin can sign in at all" (every admin banned or deactivated): it
creates a *second* admin and does not unlock the first.

A fresh install (no community yet) also gets one community, "Default Community", set as the system default; the new admin becomes
its manager (community admin). Where a community exists already nothing is created and no default changes; a default community
only gains the new admin as a plain member. Running the command twice never makes a second community. Rename the community in
Admin (the legacy import uses the default community and never renames it).

After this: open the site, sign in, choose the new password, then **open registration** in the admin settings if you want it.

## Admin two-factor authentication (ADMIN2FA1)

System admins can set up an authenticator app in their profile. Setting a password, appointing or removing an admin, creating an API token and the settings that weaken a guard then need a code, entered once per session (the sign-in itself does not change).
Design: `docs/design/admin-2fa.md`.

* `Authentication__TwoFactorVerifiedMaxAge` (default `12:00:00`, 5 minutes to 7 days): how long a session stays verified at most. The verified marks are in memory: restarting the app asks every admin for one more code.
* `RateLimiting__TwoFactorFailures__PermitLimit` / `__Window` (default 5 and `00:15:00`): wrong codes per account before its code checks pause.
* The secret is protected with the data protection key ring in the database; a dump of the database holds both (keep dumps mode 0600, section 6).
* **An admin lost the phone.** With a recovery code they can sign in and verify, then set up again in the profile (needs the password and a code; a recovery code works). Without one, on the server (run as `create-admin`, section 4):
  `admin reset-2fa <email-or-user-name> [--by <name>]` clears the app and the recovery codes (audited as `TwoFactorDisabled` via CLI with the operator, the owner is mailed); the admin signs in and sets it up again. An account without a local password (Google only) must set one first through "forgot password".
* **Questionnaire admins (QROLE1).** The global role `QuestionnaireAdmin` maintains the questionnaires (upload, versions, settings, active) and nothing else. A system admin grants it in Administration > Users, or on the server: `grant-role someone@example.org QuestionnaireAdmin [--by <name>]` (run as `create-admin`, section 4). The role needs an authenticator app like a system admin: without one, and without a code in the session, every questionnaire call is refused. `admin reset-2fa` works for them too.
* **The only admin lost the phone and the recovery codes.** The same command from the server's shell; it works while nobody can sign in. Without shell access to the server there is no other way: that is the point.

## 5. Update and rollback  [UNTESTED]

```bash
# on your machine: pwsh ./deploy/publish.ps1, then copy into a NEW dated folder (never into an existing one):
scp -r artifacts/publish <you>@<server>:/tmp/ipath-publish-2026-11-20
# on the server, in a root shell. Stop first, then dump: a dump taken while the old version still runs loses what is written after it
R=/opt/ipath/releases/2026-11-20 && mkdir -p $R && cp -r /tmp/ipath-publish-2026-11-20/* $R/
systemctl stop ipath
umask 077 && sudo -u postgres pg_dump -Fc ipath > /var/backups/ipath/ipath-$(date +%F-%H%M).dump
ln -sfn $R /opt/ipath/current && systemctl start ipath
ls -l /opt/ipath/current/iPath.Api.dll       # the build's date
journalctl -u ipath -n 50 --no-pager && curl -s -H 'Host: ipath.example.org' http://127.0.0.1:5000/health
```

The new version applies its migrations at start. Releases stay in `/opt/ipath/releases`; delete old ones when you are sure.

Migrations since the 12 Nov test run (Postgres and Sqlite alike): `META1ContentJson` (case, document and community content into json columns; moves no data), `QL1QuestionnaireLinks` (two new empty tables), `QL2DropExplicitVersion` (drops one column of those tables), `IMG1ImportStatus` (a nullable status column on the image rows; placeholders become `NotChecked`). FILES1, MV1, OW1, HX1, QUOTA1, FX1, FX2 and N2 added none. **`META1ContentJson` refuses to run on a database that holds cases, documents or community content from before META1** (message: "This database predates META1 (content columns moved into JSON): recreate it, see docs/first-real-import.md"): the app or CLI command stops at start and the database stays as it was. A new or empty database migrates. Recreate it and import again (`docs/first-real-import.md`, "After META1").
(The folder `/var/backups/ipath` is created in section 6.)

**Rollback**, when the new version did not change the database structure:

```bash
ln -sfn /opt/ipath/releases/2026-11-12 /opt/ipath/current && systemctl restart ipath
```

When the new version **added a migration**, the old program does not know the new columns: stop the service, restore the backup you
took before the update (section 6), then start the old release. Whether a release has a migration is in its sprint report.

MOB1 (`MOB1Devices`) adds one new empty table, `Devices` (Postgres and Sqlite). The older program ignores the table, so rolling back by symlink alone is safe: the paired devices stay in the table and work again after the next update. Restore the backup only if you want the table gone.

SUB1 (case subtitle) added an empty migration (the model snapshot only, no column). Rolling back by symlink alone is not safe after it: a program from before SUB1 run against the migrated database does not know the `Subtitle` key of a case's content json and drops it the next time it saves that case, so restore the backup as above (or accept losing subtitles typed or imported since).

## 6. Backup and restore  [UNTESTED]

Stored where: the **database** (accounts, cases, comments, the Data Protection keys) and the **originals** under `Files__Root`
(`blobs/`; the `thumbnails/` folder is a cache and is rebuilt). Back up both. Not in either: the ICD-O value-set folder (keep your own copy; it is read from disk, so a restore needs no re-import) and the old-images share (iPath only reads it; its owner backs it up). `Moved` images (not yet in use) would be under `Files__Root`. Who and where: your decision (section 1, question 2).
**The dumps hold password hashes, personal data, the Data Protection key ring, the SMTP password of the mail settings and the push (Firebase service-account) key saved in the admin area** (enough to forge a sign-in cookie and to read those secrets): mode 0600 in a
0700 folder, and encrypted if they leave the server. Also keep a copy of `/etc/ipath/ipath.env` in your password manager (it is in no
backup, and the restore needs it); never put it into the dump folder.

The dumps also hold `ErrorLogEntries` (ERRLOG1: the masked Error and Fatal events shown under Developer > Errors, 30 days by default). It has no case data, but the text can still name routes, exception types and hosts; for a dump that leaves your own hands, load it without that table's rows (`pg_restore --exclude-table-data` on restore, or `pg_dump --exclude-table-data='error_log_entries'`).

```bash
install -d -m 700 /var/backups/ipath          # once
cat > /usr/local/sbin/ipath-backup <<'EOF'
#!/bin/sh
umask 077
D=$(date +%F)
sudo -u postgres pg_dump -Fc ipath > /var/backups/ipath/ipath-$D.dump
tar czf /var/backups/ipath/ipath-files-$D.tgz -C /opt/ipath/data files
EOF
chmod 700 /usr/local/sbin/ipath-backup
# daily from root's crontab (crontab -e):   15 3 * * * /usr/local/sbin/ipath-backup     ("%" ends a crontab line, hence the script)
```

Restore in five lines (stop the service first; `pg_restore` runs as `postgres` and reads the file from stdin):

```bash
systemctl stop ipath
sudo -u postgres dropdb ipath && sudo -u postgres createdb -O ipathuser ipath
sudo -u postgres pg_restore --no-owner --role=ipathuser -d ipath < /var/backups/ipath/ipath-2026-11-12.dump
tar xzf /var/backups/ipath/ipath-files-2026-11-12.tgz -C /opt/ipath/data && chown -R ipath:ipath /opt/ipath/data/files
systemctl start ipath
```

**Before real users, and first on this list** (not needed for the test site; the key ring now also protects the SMTP credential, a third party's secret): protect the key ring with a certificate kept outside the database
(`ProtectKeysWithCertificate` with a PFX in `/etc/ipath`, mode 0640 `root:ipath`; a small code change, ask for it). Then a copy of the
database alone no longer lets anyone forge a cookie or read the SMTP password.

## ICD-O value sets (all paths)

The ICD-O titles, the topography tree and the morphology check come from FHIR files that are not part of iPath (WHO licence): put the operator's own copy in a folder outside the repository, with `ValueSet/*.json` and `CodeSystem/*.json` directly inside it, and point `ValueSets__Folder` at it (systemd: `/opt/ipath/valuesets`; container: compose mounts `IPATH_VALUESETS_DIR`, read-only at `/valuesets`; default `./valuesets` for `docker-compose.yml`, `/opt/ipath/valuesets` for `portainer-stack.yml`). Restart to load. Without the folder the app starts, logs one warning (and one more when `icdo-morpho` or `icdo-topo` did not load) and checks codes by their pattern only; a file that is too large or malformed is skipped with a warning naming it.

### ICD-O value sets on a server

- **Not in git, nothing imported.** The files are WHO-licensed and stay out of the repository (`/valuesets/` is git-ignored on a development machine). iPath reads them from disk at startup and keeps them in memory: nothing goes into the database, so a restore or a rebuild of the database needs no re-import.
- **Copy the folder to the server**, default `/opt/ipath/valuesets`, with the layout `ValueSet/` (`icdo-topo.json`, `icdo-topo-de.json`, `icdo-topo-bones.json`, `icdo-morpho.json`, `icdo-morpho-de.json`, the `icdo-4` variants) and `CodeSystem/` (`icdo.json`, `icdo-4.json`). English and German, topography and morphology. Readable by the service user, never writable by it. **The container user is uid 1654** (`USER 1654` in the `Dockerfile`): the folder and its two sub-folders need `r-x` for it and the files `r`, `chmod -R a+rX /opt/ipath/valuesets`. A folder copied by `scp` or created under `umask 077` is `drwx------` and unreadable: the app starts, logs `The value-set folder could not be read (UnauthorizedAccessException)` and has no value sets (a single unreadable file is skipped with its own warning). If the folder itself cannot be entered the app only logs the "does not exist or holds no files" warning. The folder must exist before the container starts (Docker creates a missing bind source as an empty root-owned folder, Podman refuses to start).
- **Point iPath at it:** containers: set `IPATH_VALUESETS_DIR` (the compose files mount it read-only at `/valuesets` and set `ValueSets__Folder`); systemd or a plain install: `ValueSets__Folder=/opt/ipath/valuesets` in the environment file, or `"ValueSets": { "Folder": "/opt/ipath/valuesets" }` in `appsettings.Production.json`.
- **A restart loads changed files.** Replace a file, restart the service, nothing else.
- **Check it loaded:** the startup log has one line `ICD-O value sets loaded: N value sets (...), M code systems, languages de, en` (counts and ids only); a warning instead means the folder is unset or empty. In the app, Administration › System › Value sets (system admins and developers; `GET /api/value-sets`) lists the loaded sets with their languages and code counts: a missing German or morphology set shows there. With nothing loaded the page names the setting `ValueSets:Folder` and the folder name (never the full path): mount or copy the folder, then restart. In the case wizard the body site search finds names, not only codes.

## Storage profiles and Google Drive (STORE1)

Where uploaded originals go is decided by **storage profiles**. The profile `local` (a folder under `Files__Root`) and any `Files__Profiles__*` of the environment always exist
and are shown read-only. A system admin adds more in **Admin > System > Storage** (a folder on the server, or Google Drive), checks them with **Check profile**, picks the
**server default** and ticks the **communities** that use a profile (several communities may share one). A change takes effect at once, without a restart; it decides only where
**new** files go. Files already stored stay where they are and stay readable. A profile that stored files or communities still use cannot be removed or relocated (the answer names the counts).
Saving, removing, the default and a check of what is typed are sensitive functions (the verified session, "Admin two-factor authentication").

**Google Drive, the setup (done once by a Google Workspace admin):**
1. In Google Cloud, create a project, enable the **Google Drive API**, create a **service account** and download its JSON key.
2. In the Workspace admin console, **Security > API controls > Domain-wide delegation**: add the service account's **client id** with the scope `https://www.googleapis.com/auth/drive`.
3. Pick a Workspace user the service account acts as (it must be able to write) and make a folder in that user's Drive (or a folder that user may write into). Its id is the last part of the folder's address.
4. In iPath: add a Google Drive profile with the user, the folder id and the pasted key, press **Check profile** (it signs in, finds the folder, writes a small file, reads it, deletes it, and names the reason if something fails: key refused, delegation missing, user unknown, API not enabled, folder not found or not writable), then assign the communities.
5. **Share the root folder** (or single community folders) in Drive with the people or groups who may read. **iPath creates no sharing.**

**What people see in Drive:** `root / <community> / <group> / <yyyy-MM-dd - case title> / <original file name>`. A name that is taken in its folder gets a short id in brackets. Thumbnails and other derived files stay on the server.
Renaming a community, group or case renames the Drive folder within a minute (a background pass; failures are retried and show in the profile's row). Deleting a case removes its Drive folder and files for good (never the trash);
deleting a file deletes that file. iPath is the only writer: a file added, changed or removed in Drive is neither imported nor trusted (a changed file reads as an error for that file only). **iPath's access rules (blind opinions, hidden or
unpublished cases, trash, membership changes) do not apply to what people open in Drive:** whoever Drive lets into a shared folder can read it, and case titles are in the folder names. Drafts are stored the same way (a possible follow-up: store only after publication).

**Quotas and limits:** Drive answers rate limits (403/429) and server errors with a wait and a bounded retry (up to six tries, doubling pauses); then that try fails with a reason (`RateLimited` or `QuotaExceeded`) and leaves nothing behind in
Drive. Since STORE4 the user is not waiting for this: the upload job tries again later (below). A full Drive (the user's quota, 750 GB a day upload limit of Google) is a quota error. A Drive that is down answers reads as a missing file (the placeholder) and logs the profile id and the error type once a minute, never a file name or token.
Reads pass through the local whole-file cache (`Files__Cache__*`, as for any store that cannot seek); a read checks size and SHA-256 once, while the file is fetched.

### Write-behind uploads: the spool (STORE4)

A new original for a profile with a **remote store (Google Drive)** is saved first in a local **spool** (`Files__Spool__Folder`, default `<Files__Root>/spool`, one sub-folder per profile, the same file names as the cache),
the image row is made at once, and a background job (`WriteBehindUploads`, a pass every 10 seconds) uploads it to the profile. The user gets the answer, the picture and its thumbnails from the first moment; thumbnails and the
viewer are made from the local copy and **thumbnails always stay on the server** (`Files__Root/thumbnails`, never in a profile). The local profile and any profile that is a plain folder write directly, as before.

- **Settings:** `Files__Spool__Folder`, `Files__Spool__MaxBytes` (default 20 GB: what the spool holds) and `Files__Spool__MinFreeBytes` (default 2 GB: the free space its disk must keep). A spool that is already at a limit sends the next
  upload the direct way (as before STORE4, the user waits for Drive); an upload that crosses a limit while it streams is refused `503 Storage.WriteFailed`, reason `SpoolFull`. The spool folder must not lie in or contain the cache,
  the thumbnails or a profile folder (the server does not start otherwise). Put it on a local disk with room for a day of uploads, and on the same disk as the cache if you can (a confirmed file is moved into the cache).
- **What leaves the spool, and when:** only after the profile **confirmed** the write (for Drive: the Drive file id is stored in the database), and then not deleted but **moved into the blob cache**, where the normal cache rules
  (days after last read, size cap) decide how long it stays. A deleted image removes its spool file. Nothing else deletes a file from the spool; the spool is never "evicted".
- **A crash or restart** loses nothing: the pending rows (table `PendingUpload`, one per image) and the files are on disk and the job resumes them at start. It asks Drive's index whether the file is already there with the same SHA-256,
  so an upload that finished just before the crash is not sent twice. A temporary file of a cut spool write is swept after an hour (it was never an upload). A clean shutdown lets the running upload finish until the host's shutdown time is
  over; a cut upload leaves its row and is resumed.
- **Failures:** each file has its own retries with growing pauses (1 minute, doubling, at most 30 minutes); one failing file never blocks the others. After **8 failed tries** the row is **flagged**: Admin > System > Storage shows
  "Pending uploads: n, oldest: age, failed: n" for the profile, the log has one error line (profile id and reason, never a name), and the file **stays in the spool** and still shows to users. A flagged row is tried again every 6 hours, so
  repairing the profile (key, delegation, quota, an unavailable Drive) heals it without a command; "failed" goes back to 0 when the upload works. The reasons are the Drive reasons of the table above, plus `ProfileUnavailable` (the profile
  cannot be used now), `HashMismatch` (Drive did not keep the bytes: the copy in Drive is removed) and `SpoolFileMissing` (the spool file is gone and Drive does not have the file either: flagged at once, nothing a retry can fix).
- **Disk:** while many uploads wait, the spool uses disk. Watch "oldest": an age of hours means Drive is refused, not slow. Do not delete files in the spool by hand.
- **Backup:** the pending files are **not in Drive yet**. A backup must include the spool folder and the database (table `PendingUpload`) until "pending" is 0, or accept that the newest uploads are lost with the disk.
- **What the import does:** the legacy import and the `move-legacy-images` / `move-blobs` commands write straight to the profile (they already work in batches in the background) and do not use the spool.

**What a backup must include:** the **database** (it holds the profiles, the encrypted service account key, and the mapping from each stored file to its Drive id, tables `ExternalBlob` / `ExternalFolder`) **and the data protection key ring that is in it
(`DataProtectionKeys`)**; without the key ring the stored key cannot be read and must be pasted again (the profile then shows "SecretUnreadable"). The files themselves are in Drive and are backed up by Google's means, not by iPath. Keep the
JSON key file itself in your password manager, not in the repository or this environment file.

### case.json, moving files into a profile, and the takeover into Drive (STORE3)

**case.json (backup of every case, written next to its files).** A Google Drive profile writes a `case.json` into every case folder and keeps it up to date (a change is written within about two minutes; a failure is retried and shown
in the profile's row; switch **Write case.json** in the profile editor, on by default). It holds **everything the database keeps about the case: the text, all comments including the ones iPath hides from ordinary users (blind opinions,
flagged `hidden`), the forms and answers, the files list with SHA-256, the task state and the audit entries of the case.** It never holds e-mail addresses, password or token hashes, 2FA data, notification or message data, other cases or
account settings. The schema and the table by table list are in `docs/design/case-json-backup.md`. **The backup is complete, including hidden comments: only restricted administrators may have access to the Drive folder.**
Folder stores and S3 write none (the database is their backup).

**Moving files between places: one engine, two commands.** Both are resumable by running them again, take the import lock (one at a time), print counts and ids only, and never touch a user's upload: they run **while the system is in use**,
one file at a time by default (`--concurrency` at most 4), the database is written in short transactions after each copy, never across a file copy.

```bash
# old images (OnShare rows of the read-only share) into a profile; without --to they go to the server default as before
dotnet iPath.Api.dll move-legacy-images --estimate
dotnet iPath.Api.dll move-legacy-images --target <database name> --i-understand-this-copies-files --to <profile id> [--max-bytes-per-day 600GB] [--limit n] [--by-group <legacy id>] [--max-mb-per-minute n] [--stop-after <minutes>]

# stored files from one iPath profile into another (a local folder into Drive, say)
dotnet iPath.Api.dll move-blobs --from <profile> --to <profile> --dry-run [--community <id>] [--group <id>] [--case <id>]
dotnet iPath.Api.dll move-blobs --from <profile> --to <profile> --target <database name> --i-understand-this-copies-files [--community|--group|--case <id>] [--limit n] [--max-bytes-per-day 600GB] [--delete-source]
```

- The **placement** (community / group / "date - case title" folder, original file name) is computed at move time from the **live** case, by the same function the upload uses. The Drive folders are found or made on the way.
- **Per file:** copy while hashing, check the size (and for `move-blobs` the recorded SHA-256), read back, switch the row in one short transaction. A failure leaves the row where it was and removes only the blob this run wrote. A crash between
  copy and switch leaves a duplicate in the target, never a loss; the next run finds it and finishes the row.
- **`--delete-source` (move-blobs only)** deletes the source file after the row points at the target, and only for a writable iPath profile; the default keeps it. **Nothing is ever deleted on the legacy share:** it is read-only, the move of its
  images has no such option, and the share is left byte for byte as it was. `move-blobs` refuses `--from legacy-images` and `--from` equal to `--to`.
- **Daily budget `--max-bytes-per-day`** (default 600 GB; `0` = none; units K/M/G/T = 1024 based): the bytes that went **into the target profile in the last 24 hours** (for Drive also the users' live uploads, which it counts from its index) plus
  this run's bytes may not pass it; when the next file would, the run ends **cleanly** (exit code 0) and the summary says when to run it again. This is the normal way to take over a big Drive over days.
- **Quota or rate limit:** when Drive refuses more (`QuotaExceeded`, `RateLimited` after its own bounded waits) the run **stops at once** instead of trying every file (exit code 2, the row stays where it was, nothing is left in Drive); run it again
  after a day, or after the admin has made room.
- **Exit codes:** `0` everything selected moved, or the budget ended the day's run; `2` stopped early (Ctrl+C, `--stop-after`, quota, lost share, write error, refused flags) or a file did not move; `move-blobs` lists the **case ids** of the files that
  did not move (size or hash mismatch, source unreadable). A summary ends every run: files done and left, bytes left, when to run again.
- **Order for a community:** (1) assign the profile to the community (Admin > System > Storage), so new uploads go there; (2) `move-legacy-images --to <profile>` for the old images (as often as needed, each run continues where the last
  stopped); (3) if needed `move-blobs --from <old profile> --to <profile> --community <id>` for files already stored locally.
- **Final takeover into Drive (recommended order):** import the live data first and go live; then move the old images for days (`--max-bytes-per-day`, repeat the command each day); the old system is erased **only after the final
  import and after the last move is verified: OnShare count 0, Moved = total minus missing** (the end of `move-legacy-images`, the "Database now" line). Before the first real run: `--estimate` for the size and a test with `--limit 5` on one group.
- **Erasure:** a case, a group, a user's cases or the old system's content that is erased must also be erased in Drive: the mapping rows (`ExternalFolder`, `ExternalBlob`, `ExternalCaseJson`, which copy titles and names), the Drive folder and its files
  including `case.json` (deleted for good, not to the trash), and the local copies (cache, thumbnails). Deleting a case in iPath does all of that by itself (the folder pass finds the case gone, within a minute); a delete done any other way (bulk SQL)
  leaves the folder and the mapping rows, which the pass then removes the same way. Details: `docs/design/case-json-backup.md`, "What an erasure must touch".

## Cases from e-mail: the mail import (EMAILIN1)

A message sent to a mailbox that a system admin set up in **Admin > System > Mail import** becomes a case of the sender. The server reads the mailboxes itself
(IMAP, every `EmailImport__IntervalMinutes` minutes, default 5; **Fetch now** runs a pass at once). `EmailImport__Enabled=false` switches the whole feature off (no timer);
`EmailImport__MaxMessagesPerRun` (default 25) is the most messages taken per mailbox and run. Nothing is read while the site is in read-only mode.

**Google Workspace (done once):**
1. Make a mailbox for it (a user or a group-backed account) and, as the Workspace admin, make sure **IMAP access is on** for it (Gmail settings, "Forwarding and POP/IMAP") and that app passwords are allowed (2-step verification on for that user, then Google Account > Security > App passwords).
2. In iPath add a mailbox: server `imap.gmail.com`, port `993`, security **TLS**, the full address as user name, the **app password** as password (it is stored encrypted with the Data Protection key ring and never shown again), the default group, then **Check mailbox**. Any other IMAP provider works the same way.
3. The sender check "SPF or DKIM pass" reads the `Authentication-Results` header that Gmail adds; leave it on. A provider that adds no such header cannot be checked: the setting then does nothing and the log shows `NoAuthenticationResults` on the rows; switch it off for such a mailbox (and, if the mailbox is public, switch "publish directly" off).

**What happens to a message:** the From address must belong to an active, confirmed account (else it is dropped, nothing is created and nobody is told); the case is made as that person, in the mailbox's group or the group named by `[group name]` in the subject when the sender may start cases there; the person's own upload limits and the community's storage profile apply; with "publish directly" a sender who may publish gets a published case (first-publication notifications and task assignment as always), otherwise a draft. The sender gets a short confirmation mail with the case link and never the case text. Out-of-office answers and bounces are ignored.

**What is deleted:** after the import (or a refusal) the message is **deleted from the mailbox**, or moved to the folder you named. A message that failed three times is moved to the quarantine folder when one is set, else left where it is; it is never deleted. Google keeps deleted IMAP messages in the Trash first (30 days); empty it, or set the account's IMAP "when a message is deleted" option to delete at once, if the mailbox must keep no copy. The mail passes the provider on its way to iPath, which iPath cannot change.

**Restart and crash:** the log (`EmailImportLogs`, one row per mailbox and Message-ID hash) is written before the work and finished together with the confirmation mail. A message with a finished row is never imported again, so a crash between the import and the delete only repeats the delete; a half-made draft left by a crash is discarded and the message imported afresh. The log keeps counts, codes and the sender address, never a subject, text or file name, and is cleaned with the event log's retention (never shorter than the longest look-back).

**Not verified by the tests:** a real IMAP server (Gmail, Workspace). The first real mailbox is tried by hand: save it, **Check mailbox**, send one message from a member's address, **Fetch now**.

## Old images from a read-only share (IMG1)

The import creates every old image as a placeholder (no original). The originals stay where they are, in the old PHP data folder
(`{floor(id/1000)}/{id}.data`), and iPath serves them from there **read-only**: it never writes, moves or deletes anything in that folder.
Thumbnails and every other derived file go to the normal store under `Files__Root` (`thumbnails/`, keyed by the image id).

- **Mount the folder read-only on the host** (the mount itself read-only, not only the service user's rights), outside `Files__Root`:
  iPath does not start when `Files__Root`, the cache folder or a profile root lies inside it.
- **Point iPath at it:** `Files__LegacyImages__Folder=<the mount point>` in the environment file (systemd, plain install). Containers:
  bind-mount it read-only and set the variable, e.g. in the compose file `- ${IPATH_LEGACY_IMAGES_DIR}:/legacy-images:ro` under `volumes`
  and `Files__LegacyImages__Folder: /legacy-images` under `environment` (not in the shipped compose files; for `portainer-stack.yml` the optional override `deploy/compose.legacy-images.yml` does it, see "A plain VM without Portainer"; a repository stack in Portainer cannot be edited there, see `deploy/PORTAINER.md`). The host folder must exist: Podman refuses a missing bind source, Docker creates an empty one and every image then shows as a placeholder. Development: `dev.ps1` passes `IPATH_LEGACY_IMAGES_DIR` on as `Files__LegacyImages__Folder`.
  **Unset means the feature is off**: old images show the placeholder, as before. Set but unreachable: a warning at startup, placeholders, no error.
- **Run the check pass** after the content import (same configuration and database as the web server):
  `dotnet iPath.Api.dll check-legacy-images --target <database name>`. It lists each folder of the share once, matches the files to the
  placeholders by legacy id and sets the status. Options: `--estimate` (reads only, writes nothing, needs no `--target`), `--sniff` (reads
  each file's first bytes: corrects the content type, flags files that are no image), `--recheck` (all imported images again, not only the
  unchecked ones), `--by-group` (counts per group), `--concurrency <n>` (folders at a time, default 4, at most 16). It can be stopped
  (Ctrl+C) and run again: it continues with the images not checked yet. The output is ids and counts only. Exit code 0 done, 1 feature
  off or folder unreachable, 2 no or wrong `--target`, or stopped before the end.
- **Statuses** (Admin › System › Settings shows the counts): `NotChecked` the check pass has not looked at it (placeholder); `OnShare`
  the original is on the share and served from there; `Missing` no file, or an empty one (placeholder); `NeedsConversion` a file the
  viewer cannot show: not an image (`--sniff`) or larger than the decoder takes (placeholder); `Moved` set by the (not yet run) move command, a copy in
  the normal store.
- **Moving the images into the store (MV1): built, not to be run before it is decided.** `dotnet iPath.Api.dll move-legacy-images --estimate`
  counts what would be copied (rows and bytes, read-only). A real run needs `--target <database name>` and
  `--i-understand-this-copies-files` and copies each `OnShare` original into the normal store, then marks it `Moved`. The share is still
  only read. Details and options: `docs/first-real-import.md`, "Moving the old images into iPath's own store"; into a Drive profile with `--to`: "case.json, moving files into a profile, and the takeover into Drive (STORE3)" above.
- **Serving:** originals come with the usual ETag (`If-None-Match` gives 304); range requests are not supported on this profile, the whole
  file is sent. Deleting an image or a case removes the records and the cached thumbnails only, never a file on the share.

## Error log (Developer > Errors)

The web host keeps its Error and Fatal events in the table `ErrorLogEntries`, shown to the Developer role under Developer > Errors (not the command-line hosts: import, create-admin, seed and the other `dotnet iPath.Api.dll <command>` runs never write to it).
- **Off the request path.** A request never waits for it: the event goes into a bounded in-memory queue (1000 entries, `ErrorLog:QueueCapacity`) and one background writer stores it in batches. A write that fails is reported on the console (the exception type only) and its batch is dropped; the request is not affected.
- **What is stored.** The route template of the request (never the raw path or the query), the log message and the exception types, database error codes and stack frames, with e-mail addresses and long numbers masked. The text of ordinary exceptions and the values of other libraries' log messages are left out (type names and message templates only). A client that went away and the conflicts answered as 409 are not stored.
- **Budget.** The same error within a minute only raises a counter on its row; at most 20 new rows per minute (`ErrorLog:MaxRowsPerMinute`); the rest is counted in one summary row of that minute.
- **At the row cap.** The table holds at most **20,000 rows** (`ErrorLog:MaxRows`; about 400 MB at the largest row). Nothing is dropped for it: when the writer starts a new minute it deletes the oldest rows beyond the cap, and the daily cleanup job does the same (and deletes rows older than the retention days, 30 by default, set under Admin > System > Settings). So in a storm the oldest rows can go sooner than the retention days.

## Telemetry export (OpenTelemetry, optional)

Off by default. The app does not need a collector and starts and serves the same without one. When you switch it on, iPath pushes
OTLP to a collector you run yourself (for example Grafana Alloy or the Grafana LGTM stack); **a collector is not part of the compose
file or the Portainer stack.**

| Signal | Sent | Switch |
|---|---|---|
| Traces | one span per request (method, route template such as `/api/cases/{id}`, status, duration), outgoing HTTP calls (host, status), one span per Wolverine message (message and handler type names only), one span per database call on Postgres (statement with placeholders, duration, database name; not on Sqlite) | `OpenTelemetry__Enabled=true` |
| Metrics | ASP.NET Core and HttpClient request metrics, Wolverine meters, Npgsql connection and operation metrics (no connection details) | `OpenTelemetry__Enabled=true` |
| Logs | the application log at Information and above, with the same category floors as the Serilog log (ASP.NET Core, EF Core and Wolverine at Warning) | `OpenTelemetry__Logs__Enabled=true` as well; ignored while `OpenTelemetry__Enabled` is not true |

**Never sent:** case text, mail addresses, tokens, request or response headers, database parameter values and connection details (host, port, user). A database span holds the statement with `@name`-style placeholders, the duration and the database name. A failed statement is not exported at all (its exception text can hold row values), and database calls outside a request (startup migrations, job polling, cleanup) are not traced. The database metrics carry no pool name, `error.type`, host or port. Query strings are removed from ASP.NET Core and HttpClient spans
(`url.query`, and the query part of `url.full`): the Google callback carries a one-time code and search endpoints carry text. The
user agent and the client address are removed as well. Logs carry only the logger's own structured values (no rendered message, no
scopes), and the Wolverine failure log `Invocation of {Message} failed!` carries the message type name instead of the message. The
paths still contain ids (case, group, user and room ids are GUIDs); the span name is the route template. Of an exception only its type name is sent in a log record (`exception.type`), never its message or stack trace: exception text
stays in the local log. Outgoing calls (Google sign-in) carry only `traceparent`; baggage and tracestate of an incoming request are neither read nor forwarded (the propagators are set at start, process-wide).

Switch it on in `ipath.env` (container: also Portainer variables), then restart:

```
OpenTelemetry__Enabled=true
OpenTelemetry__Logs__Enabled=true
OpenTelemetry__ServiceName=iPath.Api
OTEL_EXPORTER_OTLP_ENDPOINT=http://<collector-host>:4317
OTEL_EXPORTER_OTLP_PROTOCOL=grpc
```

Leave `OpenTelemetry__Logs__Enabled` out for traces and metrics only. `OTEL_EXPORTER_OTLP_PROTOCOL` is `grpc` (collector port 4317) or
`http/protobuf` (port 4318, endpoint as the collector shows it). If the collector needs a header, `OTEL_EXPORTER_OTLP_HEADERS`
(`key=value`) is a secret like a password.

- **Collector unreachable:** the app keeps running and answering; exports fail in the background and the data of that time is lost.
  The SDK reports its own problems through its internal event sources only, which are not attached, so nothing is added to the iPath
  log. Check the collector side (port, protocol, firewall) when Grafana shows nothing.
- **From a container** the endpoint is resolved inside the container: `localhost` is the container itself, not the host, and the
  compose network is not the host network. Use the collector's host name or address, or attach the collector to the same network.
- **Empty endpoint:** with `OpenTelemetry__Enabled=true` and no `OTEL_EXPORTER_OTLP_ENDPOINT` (an empty value counts as unset) the SDK exports to `http://localhost:4317`, which in a container is the container itself and reaches nothing. The app logs one warning at start naming this.
- **Off:** remove the lines (or set `OpenTelemetry__Enabled=false`) and restart. Nothing is registered then.

## Case assist (AI1a, AI1b)  [server TESTED with stub providers; **no real provider was called by the developers**]

The case wizard can suggest body site, questionnaire and answers (design: the case assist design note (project archive), API: `docs/api-for-ui.md` section 7t). Providers are configured **in the environment only** (never in the repository, never in the admin pages), section `Ai`. After a change, restart iPath. A provider that is wrong in any way is **not used**; the reason shows in the read-only provider list of **System, Settings, Case assist** (and as one warning in the log), never a key or an address.

Per provider, `Ai__Providers__<name>__<Key>` (the name: letters, digits, `-`, `_`):

| Key | Meaning | Default |
|---|---|---|
| `Kind` | `openai` (any OpenAI-compatible chat endpoint: LiteLLM, Ollama, llama.cpp, vLLM, a vendor) or `gemini` | required |
| `BaseUrl` | `https://…`. `http` only to a loopback address, or to a private-network address when `Ai__AllowPrivateHttp=true` (below). Gemini has a default | required (openai) |
| `Model` | the model name sent to the provider | required |
| `ApiKey` or `ApiKeyFile` | the key, or a file that holds it (the file wins; read once at start). Keep both out of the repository | none (Gemini needs one) |
| `External` | `true`: the provider is outside your organisation, so it is used only while **Allow external AI providers** is on. `false` only for a model you run yourself. Gemini is always external | **`true`** |
| `StructuredOutput` | `true`: the endpoint enforces the answer schema (`json_schema`); `false`: `json_object` plus the schema in the instructions | `true` |
| `ExtraBody` | a JSON object merged into every OpenAI-compatible request | none |
| `TimeoutSeconds` | the time budget of one run (both model calls) for this provider, 5 to 120 | `Ai__TimeoutSeconds` |
| `Vision` | the provider accepts a picture; without it image runs send the text only | `false` (Gemini `true`) |
| `Thinking` | Gemini only: a thinking level; leave it out for models of older families | none |

Global keys: `Ai__DefaultProvider` (else the first usable one), `Ai__AllowPrivateHttp` (default `false`), `Ai__TimeoutSeconds` (**default 60**; one run is two model calls), `Ai__MinConfidence` (0.7), `Ai__MaxItems` (80), `Ai__MaxTextChars` (6000), `Ai__MaxImages` (1), `Ai__ImageEdge` (768), `Ai__DailyCalls` (300), `Ai__DailyTokens` (1 500 000), `Ai__MaxSiteCandidates` (600).

**Plain http inside a private network.** A LiteLLM or Ollama that is reached by a LAN address often has no TLS. With `Ai__AllowPrivateHttp=true` an `http` address is accepted when it is a loopback address, a private-network address (10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16, IPv6 `fe80::/10` and `fc00::/7`) or a `.local` or single-label host name. **Names are not resolved: a name is trusted as private because of how it is written.** An `http` address to a public address is never accepted. The admin list marks such a provider "unencrypted (private network)". Without the setting a private `http` address is refused and the list says why.

**Timeouts.** The default is 60 s because a run is two model calls and a local model needs about 17 s for them (measured with one local model); a provider may set its own value (a cloud provider that answers in seconds: `Ai__Providers__<name>__TimeoutSeconds=20`). The second call is skipped when less than 5 s of the budget are left.

**A local model with a thinking mode: switch thinking off.** Measured on one local model: with thinking on a run took 40 to 570 s (the model spends its answer budget on reasoning, and the wizard runs out of time); with thinking off it took 4 to 8 s. For an OpenAI-compatible endpoint that serves such a model through a chat template, set

```
Ai__Providers__<name>__ExtraBody={"chat_template_kwargs":{"enable_thinking":false}}
```

(the example uses the key of the Qwen family's template; another model family has its own switch). A model or proxy update can turn thinking back on: if runs become slow, look here first.

**Data rule.** Case text, and one downscaled picture on the second run, leave the server only for the provider the group uses. Configure **exactly one external provider on a site that holds imported data**, and switch **Allow external AI providers** on only after the maintainer decided that the content may leave the organisation (it is one switch for all external providers; switching it on needs the two-factor check). Example values in this runbook use `example.org`: `Ai__Providers__local__BaseUrl=https://llm.example.org/v1`.

## Mobile app: pairing and device sign-in (MOB1)  [TESTED on Sqlite and Postgres; the app itself (M2) is not built yet]

A person pairs a phone on the web page "My devices" (account menu): a code and a QR code valid for five minutes, used once. The phone gets a device
token and signs in with it (`Authorization: Bearer`) next to the cookie. The token is stored as a SHA-256 hash only; the table is `Devices`.
A device reaches reading and commenting only (the allow-list in ADR 0002); it cannot change the account, pair or remove devices, upload or
use any admin call. Every request checks the device (not removed, not unused too long) and the account (not banned, locked, disabled, unconfirmed,
not taken over; terms accepted) in the database, so a ban or a lock ends a device at its next request and ends its open live stream within
one heartbeat (`Notifications__StreamHeartbeat`, 20 s by default). The signed-in own password change does not end a device; removing it does, at once, and so do the recovery steps: a reset by link, an admin setting the password and `reset-password` on the command line remove all of the account's devices (the person pairs again; the mail says so).

Settings (all optional; shown commented in `deploy/ipath.env.example`):

| Setting | Default | Meaning |
|---|---|---|
| `Mobile__AllowedOrigins__0` (and `__1`, ...) | `https://localhost` | The origins of the app's web view (CORS, and the pairing call's origin check). Capacitor on Android is `https://localhost`; iOS would add `capacitor://localhost`. Scheme, host and optional port only: no wildcard, no path (the app refuses to start otherwise) |
| `Mobile__MinimumAppVersion` | `0` | Oldest app version the server accepts; `GET /api/version` returns it with the API version, anonymously. The app decides what to do with it |
| `Mobile__TokenUnusedDays` | `90` | A device not used for this many days is refused (the person pairs again) and shown as expired in "My devices"; the time counts from the last use, or from pairing |
| `Mobile__MaxDevicesPerAccount` | `5` | Active devices (not removed, not expired) per account; a new code is refused beyond it, and the limit is checked again when the app redeems it |
| `RateLimiting__PairingRedeem__PermitLimit` / `__Window` | `10` / `00:01:00` | The app's pairing call, per client address (wrong codes count) |
| `RateLimiting__PairingCreate__PermitLimit` / `__Window` | `10` / `00:10:00` | New pairing codes, per signed-in user |
| `RateLimiting__ApiTokenFailures__PermitLimit` / `__Window` | `20` / `00:10:00` | Refused API tokens (`ipt_`) per client address; beyond it every `ipt_` request from that address gets `429` before the database is asked, until the window has passed (the API tokens design note (project archive)) |

- **API token use counts** (Admin > System > API tokens, "Use of the tokens"): table `ApiTokenUsage` (one row per token and day), kept 400 days, older rows are removed by the daily cleanup. No setting. The counts are written every minute; a crash or kill loses at most the last minute.
- **Mail:** every pairing mails the account's address (device name, time, link to "My devices"; never a token or a code). If the mail is
  not expected, the person removes the device on that page.
- **Pending codes** live in memory (one process): a restart drops them, the person creates a new one. Nothing about a code is ever written to the database or the log.
- **nginx:** nothing to change. The `Authorization` header passes by default; the live stream needs the same unbuffered location as for browsers
  (section 3). Behind the proxy `Hosting__TrustedProxies` must be set, or the pairing limit counts all callers as one address.
- **A clean import into a fresh database starts with no paired devices: users pair again.** A re-import into the same database leaves `Devices` alone
  (it only refreshes imported accounts, and an account the import blocks stops its devices at the next request).
- **Lost phone:** the person removes the device on "My devices" (signed in on the web). An admin who locks or bans the account stops every device of it.
  There is no admin page or command for devices in MOB1.
- **Phone sync (MOB3)** `POST /api/sync` (ADR 0003): `Mobile__SyncOverlapSeconds` (default 300, 30..3600) is how far back each sync reads again; **a write transaction must commit within that time of its stamp**, so do not raise Postgres lock or statement timeouts past it
  without raising this too. `Mobile__SyncActivityDays` (60) is the activity window of a person's own and commented cases. `RateLimiting__Sync__PermitLimit` / `__Window` (120 / 1 min per account). No new table, no migration.
- **Compression and the proxy:** the app gzips exactly one answer, the bearer sync answer (compression of authenticated JSON that mixes secrets and others' text is a BREACH-style leak over TLS, so nothing else is compressed). The proxy must not widen that:
  the templates `deploy/nginx-ipath.conf` and `deploy/demo/nginx-demo.conf` set `gzip off;` for `/api/` (the stream location already had it), and the proxy passes the app's gzip body on unchanged. Do not enable `gzip_types application/json` or a CDN/edge compression for `/api/`.
  `nginx -t` on the changed template is not run here: check it on the server.

## Push notifications with the app closed (PUSH1, optional)

Off by default; an installation that never switches it on has no stored token, no queue and no connection to Google. To use it: a Firebase project (free), an Android app registered in it with the package name `org.ipathnetwork.app`,
a service-account key (role "Firebase Cloud Messaging API Admin" or the narrow FCM sender role) and an app **built with the `google-services.json` of the same project** (the published iPath app carries the iPath project's file; see
`apps/mobile/README.md`). Enter the project id and the key in Administration > System > Push (2FA) and switch it on. Optional environment fallback for the values (the switch is always the admin's): `Push__Fcm__ProjectId`,
`Push__Fcm__ServiceAccountKeyFile` (a path; the file is read as a fallback only, never copied).

- **The key is stored encrypted with the Data Protection key ring** (its own purpose, `iPath.Push.FcmServiceAccountKey.v1`) in the settings row, **so it is in every database dump and every backup**, together with the key
  ring that opens it: keep dumps mode 0600 in a 0700 folder, off-site copies encrypted (section 6), and **never delete rows of `DataProtectionKeys`** (the key then cannot be read: the page says "Key cannot be used", enter it again). A leaked dump
  allows sending messages to the phones of the Firebase project: revoke the service-account key in the Google console and enter a new one.
- The server calls two fixed Google hosts and only while push is on (`docs/outbound-calls.md`). A server without internet access simply never sends (each failure is one log line with the status).
- A message carries a kind and an id only; the phone shows "New task in iPath" or "New activity in iPath". Nothing about a case or a person is ever sent to Google.

## Upload links for the slide converter (UPLINK1)  [TESTED on Sqlite and Postgres; the converter side (CONV3) is not built yet]

A person who may add files to a case presses "Upload with slide converter" on the case page and gets a link `<App:PublicBaseUrl>/upload#<ticket>` (shown once). The converter uses it as `Authorization: Bearer <ticket>` to add **slides only** to that one case (ADR 0004, amendment UPLINK1). The ticket is stored as a SHA-256 hash only, in the table `UploadLinks` (no foreign keys).

| Setting | Default | Meaning |
|---|---|---|
| `Uploads__LinkLifetimeHours` | `24` | How long a new link lives, in hours. At most 168 (a larger value is capped and the start logs one warning); below 1 stops the start. Existing links keep the expiry they were made with. No admin page: a restart applies a change |

- A link ends at its expiry, when it is revoked on the case page, when the case is withdrawn, removed, trashed or deleted, and when its creator loses the right to add files to the case, is locked, banned or disabled, or has their password reset by link, set by an admin or reset with `reset-password` (those recovery steps revoke the account's links as they remove its devices and API tokens).
- Wrong tickets from one address are throttled with the numbers of the API tokens (`RateLimiting__ApiTokenFailures__PermitLimit` / `__Window`, 20 / 10 minutes), counted separately. **The throttle is by client address**: every converter behind the same NAT (a hospital's or office's one outgoing address) shares one budget of 20 unknown tickets, and behind a reverse proxy **every client shares the proxy's address unless the proxy is trusted**. So `Hosting__TrustedProxies__0` / `Hosting__TrustedNetworks__0` (section 3) must be right, or one mistyped link can lock all converters out for ten minutes; raise `RateLimiting__ApiTokenFailures__PermitLimit` if many converters sit behind one address. Only tickets that do not exist count; a dead link that is retried does not.
- A link whose creator or case stopped qualifying (the creator left the group, was locked or recovered, the case was withdrawn) is **revoked in the table at its next use**, and a case that is removed, trashed or deleted deletes its links in the same save: undoing the cause later (adding the person again, restoring the case, an import re-run) does not bring a link back. An upload that is already running is checked again every 64 MiB or 30 seconds and before it is stored, so revoking a link ends it.
- **The daily cleanup** (job `UploadLinks`) deletes the links of cases that do not exist, were removed or are trashed drafts, the links of accounts that do not exist, and links that died (expired or revoked) more than 7 days ago; it logs the three counts.
- **Legacy re-runs and erasure.** A re-run of the import never writes, changes or recreates `UploadLinks`, and the table is empty after any import. A case the old system removed is removed here by a re-run, so its links stop working at once (the case is no longer open for files) and the cleanup deletes them; a case that comes back after a re-run has **no link** (make a new one). Where an account is erased from the database, its links are deleted on the next daily cleanup (they never work, because the creator is gone), also on other people's cases; a case that is deleted takes its links along in the same save.
- **nginx:** nothing to change. The upload goes through `POST /api/cases/{id}/images` (the existing location with the large body limit, section 3); the `Authorization` header passes by default. The page `/upload` is a static UI route and needs nothing either.
- Audit entries of object type `UploadLink` (created, revoked, refused with the reason) are in the event log; the slides a link adds are the creator's own entries with `via: upload link`.

## Slide Scan upload is switched on per community or group (WSI1)  [TESTED on Sqlite and Postgres]

Storing a Slide Scan (a file the server classifies as a slide, kind `Wsi`) needs the setting **Slide Scan upload** to be on for the case's group: **off by default** for every new community; a group follows its community unless it sets its own (inherit / on / off). System admins and a community's admins switch the community (community settings page, panel "Cases") and any group (group settings page); a group's moderators can only switch it off for their group. Details and every gated route: `docs/api-for-ui.md` section 7y. No configuration key; nothing to set in `ipath.env`.

- **After the update.** The migration `WSI1SlideScanSettings` switches the community setting **on** for every community that already holds at least one stored slide in a live case (a case that is not removed and not in the trash). Every other community stays off and has to be switched on once by an administrator before slides can be uploaded again (the browser upload of a slide, the Slide Converter link and the chunked upload are all refused with `403 Slides.NotEnabled` until then). The migration writes no audit entry and touches only communities whose setting was never set; it moves the version of the settings it changed, so an admin page that was open shows a stale-version message once. A re-run of the legacy import never writes the setting: a community whose slides arrive later through the import is off until an administrator switches it on (the update runs once, with the migration).
- **`reclassify-files` and the audit.** The operator written into its audit entries (`DocumentReclassified`, `SlideScanSwitchedOn`) is the fixed label `cli` unless `--by <name>` is given (then that name is written); it is never the OS user or the host name.
- **After a legacy import.** The import stores no slide kind; old slides become whole-slide documents with `reclassify-files --apply` (docs/first-real-import.md). That command switches Slide Scan upload **on** for the community of every document it changes, only where the setting was never set, writes one audit entry per community and prints the count of communities switched on. After reclassify, the communities holding slides are therefore switched on automatically; check the result with the query below. The migration's one-time update touches only a community whose setting was never set, so it never overwrites a value an administrator chose.
- **Which groups hold slides?** A read-only count of the cases with a stored slide per community and group (no case data, no names of people):
  - Postgres: `SELECT c.name AS community, g.name AS "group", count(DISTINCT cs.id) AS cases_with_slide FROM case_documents d JOIN case_images i ON i.id = d.id JOIN cases cs ON cs.id = d.case_id JOIN groups g ON g.id = cs.group_id JOIN communities c ON c.id = g.community_id WHERE d.kind = 'Wsi' AND cs.state <> 'Removed' AND cs.trashed_on IS NULL GROUP BY c.name, g.name ORDER BY 1, 2;`
  - Sqlite: the same with the table and column names as in the model (`CaseDocuments`, `CaseImages`, `Cases`, `Groups`, `Communities`, `GroupId`, `CommunityId`, `CaseId`, `Kind`, `State`, `TrashedOn`).
- **What stays.** Existing slides stay viewable, downloadable and deletable whatever the setting says. Switching it off stops the **next** upload, link use, chunk or `complete`; an upload already streaming is refused when its bytes are classified (nothing stored, no quota counted). An open chunked upload is **kept** (it expires after `Files:UploadSessionHours`) and goes on when the setting is on again. An upload link is not revoked by a switch-off: it is refused with `Slides.NotEnabled` and works again when the setting is on. No new upload link is made while it is off.
- **Not gated:** the legacy import and its re-runs, the admin reclassification of existing files, the development/demo seed. They store no new upload.

## Resumable chunked upload (UPRES1)  [TESTED on Sqlite and Postgres; no multi-GB file, no flaky network, no remote storage profile]

`POST /api/uploads` and its chunk calls (docs/api-for-ui.md §7x) let the slide converter send a big file in chunks and carry on after a break. The chunks wait in a temp area, then go through the normal upload into the storage profile; **no database table is used**.

| Setting | Default | Meaning |
|---|---|---|
| `Files__UploadChunkBytes` | `8388608` (8 MiB) | The chunk size every new upload uses (1 to 64 MiB; outside stops the start). Clients read it from `GET /api/upload-limits` |
| `Files__MaxPendingUploadBytesPerUser` | two times `Files__MaxUploadBytes` | What one user may have declared in unfinished uploads (`413 Upload.PendingLimit`); at most 50 open uploads per user |
| `Files__MaxPendingUploadBytesTotal` | five times `Files__MaxUploadBytes` (20 GB) | What all users together may have declared in unfinished uploads; the start of one more is refused `503 Upload.StorageFull` past it. `0` turns the cap off |
| `Files__UploadSessionHours` | `48` | How long an unfinished upload is kept (1 to 168) |
| `Files__UploadChunkIdleSeconds` | `30` | A chunk request that has received no byte for this long (a stalled connection) is ended: temp file removed, upload lock released, so the client's retry and `complete` are not held up (5 to 300). The time budget (32 KiB/s, at least a minute) stays the outer limit; `complete` also waits up to 5 s for chunk requests that are still running before it answers `409 Upload.Busy` (UPLOAD2) |
| `Files__UploadSessionsFolder` | `<Files__Root>/uploads` | The temp area. Its own folder: not inside or containing the cache, the thumbnails, the spool or a profile root (the start is refused otherwise) |
| `RateLimiting__UploadChunks__PermitLimit` / `__Window` | `1200` / 1 minute | Per user, a bucket of its own for these calls |

- **Disk:** the temp area holds up to the pending cap per user (default 8 GB) and in all (default 20 GB), plus the file that is just being stored (`complete` writes a second copy into the store while the chunks still exist, so the peak is twice the file). The start of an upload is refused (`503 Upload.StorageFull`) when its declared size, together with what other open uploads have declared and not written yet, would take the disk below `Files__Spool__MinFreeBytes` (default 2 GB); `complete` checks the room for the file again and, when there is none, answers the same `503` and keeps the upload so it can be repeated. Put the folder on a disk with room; watch it when converters upload many slides.
- **Clean-up:** the server removes expired uploads, uploads of removed cases, of accounts that cannot act and of people who lost the right, crash leftovers and stale temporary files, at start and every hour (log line "Upload session sweep removed N folders"). **Do not delete files in the folder by hand while the server runs**; an upload that is deleted is simply gone for its client (`404`, start again). A folder is named by the upload id only; the manifest inside holds the file name, so treat the folder like the spool.
- **Back-up:** none needed; an unfinished upload is a few hours of a client's work, and the client sees `404` and starts again. A restart loses nothing (the state is the folder).
- **nginx:** the template (`deploy/nginx-ipath.conf`) has its own location `~ ^/api/uploads/` with `client_max_body_size 65m` (a chunk is at most 64 MiB), no request buffering and 600 s timeouts. **Without it every chunk is refused with nginx's own `413`** (the `4m` of the server block, section 3) and `complete` is cut at the `/api/` location's 120 s. A proxy of your own needs the same three things for `/api/uploads/`. `POST /api/cases/{id}/uploads` is a small JSON call and needs nothing. `complete` runs on the application's own token and is finished (and committed) even when the proxy gives up the connection; the client's retry then gets `409 Upload.Busy` until it is done, and afterwards the stored file.
- **A proxy that refuses large chunks (CHUNK1).** A hospital network or another proxy in the path may answer a chunk with `413` although the server's size (`Files__UploadChunkBytes`) is fine. A client can then start a new upload with the optional hint `maxChunkBytes` (POST start call, also through an upload link): the session's chunk size becomes the smaller of the server's size and the hint, never below 1 MiB (a smaller hint is raised to 1 MiB; no hint = the server's size). A client that supports it (the slide converter from version 0.6.1) lowers its pieces by itself after a `413` (8, 4, 2, 1 MiB). The operator's own options stay: raise the proxy's `client_max_body_size` for `/api/uploads/`, or lower `Files__UploadChunkBytes` for everyone. The size of an open session never changes; a changed setting applies to uploads started afterwards.
- **One process.** The lock that keeps a retry apart from a running `complete` (and a chunk apart from `complete` or abort) is in the memory of the application, like the upload slots and the quota ledger (ADR 0001): run **one** application process per files folder. Two processes on one database and one temp area do not see each other's locks.

## Questionnaire text mode: existing questionnaires switched to Summary (QPREV2)

The migration `QPREV2ExistingQuestionnairesSummary` (Sqlite and Postgres, data only, no schema change) sets the text mode of every questionnaire that was on **Answer list** to **Summary** when it is applied (the case page then shows the short summary instead of the long list). Questionnaires on **Template** or **Summary** are not touched. Existing questionnaires are switched to Summary by the migration QPREV2 on the day it runs on a server (it is part of the update); authors can switch back to the answer list in the settings tab of the questionnaire. Down does nothing (the old choice is not kept).

## Mail per new case (NOTIF2)  [TESTED on Sqlite and Postgres with Mailpit; no real mail server]

**Since NOTIF3 this mail is opt-in** (see the first point). When a case is published for the first time, every member of its group who **switched the mail on** gets **one mail**: subject "New case: <title> · <body region> (<ICD-O code>) · <material>" (en, de or fr, by the person's account language), body with the group, its community, a link and, since NOTIF4, the case description. Read this before the first deploy of a version that has it:

- **NOTIF4: the subject carries the case title and the mail carries the case description, both on by default.** Release note, literally: "New-case mails now include the case description and the title by default; switch it off per community (description also per user in the notification settings)." The per-user switch removes only the description; the title in the subject can be switched off per community only. Three switches decide, all on by default: per community (Administration > Communities > Basics) "Case title in the subject" and "Case content in mails", and per person (profile default, or per group in "My notification settings") "Include the case description in the mail", which counts only while the community allows content. "Case details in mail subject" (NOTIF2) stays the master of the subject: off, the subject is only "New case in <group>". **Data protection:** a case title and the description are patient-related free text that now leave iPath by e-mail (and stay in the mail sender's log and in the recipients' mailboxes); a community that does not want titles in subjects or content in mails switches them off in its Basics tab before the first case is published after the deploy. The description is plain text, at most 4,000 characters, with no images, attachments, comments, accession number or reply links; the mail still goes only to people who opted in to e-mail. The content is captured when the mail is queued (at publication) and sent later: a person who loses access, or a case that is unpublished, in the seconds (longer while sending is retried) before the mail goes out still gets the mail as queued. Mail clients may turn URLs in the plain text into links themselves; the mail contains no link markup but the two links. The rendered subject (with the title) is kept on the mail's row in the mail log; the model with the description is emptied once the mail is finished.

- **Off by default for everybody (NOTIF3).** Nobody gets a new-case mail unless they switched it on: "E-mail me about new cases in all my groups" in the section "For all my groups" of "My notification settings" (the default for all groups) or the E-mail switch of a group on the same page (a group's own choice beats the default for all groups, on or off). The bell notification is a separate channel and stays on by default. **Existing people:** nothing is migrated and nothing is written to the database; people who received these mails by default (NOTIF2) **stop receiving them until they switch the mail on**. Say this in the release notes. The unread-messages digest ("You have n unread messages") is opt-in in the same way ("E-mail me once a day when I have unread personal messages", section "For all my groups" of "My notification settings"); task mails and the daily summary were already opt-in. Account and security mails and the admin alert mails are unchanged. Mails are in English until the person saves another language in their profile. People can filter by body site or case type (the filters apply to the bell and the mail) or choose the daily summary.
- **Imported accounts that have not signed in are excluded** (the rule that decides who "can act": an imported account is active only after its owner took it over). Since NOTIF3 they receive nothing until they have switched the mail on, so there is no wave of mail when they sign in.
- **Old cases never mail.** Only the first publication of a case does; importing or re-importing cases (the legacy import) publishes nothing and there is no backfill. The one bulk path is the mail import with "publish directly" on: the first run over an old mailbox publishes cases and mails only the groups' people who switched the new-case mail on.
- **At most 30 of these mails per person and hour**, over all groups. Cases over the cap keep their bell notification and are in the daily summary for those who use it; they are not mailed later.
- **How to switch it off for everybody.** Administration > System > Settings > Notifications > **Mail per new case** (the global switch; on by default, so people who opted in get the mail). Off: no new-case mail is created at all, the bell notifications stay, account mails (confirm, reset) are not affected. Pausing mail sending or having no sender also writes no new-case mails (they are not queued for later). Each community can also turn the details off in its Basics tab ("Case details in mail subject": the subject is then "New case in <group>"; "Case title in the subject" and "Case content in mails" for the title and the description).
- A group's own case-type list (if it has one) may be shown in a subject: keep patient-related words out of it.
- **NOTIF5: e-mail for new comments.** In a group's notification settings, "A new comment on any case of this group" and "A new comment on my case" now have an E-mail switch like "A new case". Off for everybody until a person switches it on per group (there is no profile default; nothing is migrated). The recipients are the people who get the bell notification for that comment, with the e-mail switch in place of the bell switch (never the author; nothing while the comment is in its grace time; nothing for a blind case). Subject "New comment: <title> · <body region> (<code>) · <material>" under the same community switches as the new-case subject. **Data protection:** the comment's text (plain text, at most 1,500 characters) is in the mail only while the community's "Case content in mails" is on and the person's "Include the case description and the comment text in the mail" is on, and only for a person who is a member of the group at that moment; the person's own switch now covers both texts. The commenter's name is in the body when the person may see the case (otherwise the mail says "A colleague"). The same 30-per-hour cap (counted separately), the daily-summary rule, paused sending or no sender (no mail row) apply. **"Mail per new case" does not switch comment mails off**: to stop all of them, pause sending; a community stops the text with "Case content in mails".

## Case room audio (AUDIO1, AUDIO2)  [server TESTED; no real call between browsers by the developers]

Optional. Without `Rooms:Audio:IceServers` (the default) a room has no audio button at all. With a STUN entry (and, for networks that block direct connections, your own coturn: `deploy/coturn/README.md`) the members of a live room can talk through their browsers; iPath passes only the set-up messages and never sees the audio (ADR 0005, `docs/api-for-ui.md` section 7g). **Since AUDIO2 each room opens with its voice room off:** the room's owner switches it on with the "Voice room" button in the room toolbar, and only then can people press "Join audio" (each person still answers the browser's microphone question). The owner switching it off ends everybody's audio at once. The switch is kept only in the live room; a new room starts off again. Switching off ends the audio for cooperating clients (signalling is refused at once; peer-to-peer connections already open and TURN credentials end on their own, at the latest after `CredentialMinutes`). A room whose owner has left stays in the state it was in until the room ends by its own timeout. Nothing to configure for the switch.

## Case room chat (ROOMCHAT1)  [server TESTED; not tried in a real browser by the developers]

Every live case room has a text chat (the chat icon in the room toolbar opens a drawer on the right). **Nothing is saved:** the room keeps its last 200 messages in memory only, they are never written to the database, a file or the log, and they are gone when the room ends (or the server restarts). Everybody in the room may write, guests included. Limits (fixed, nothing to configure): at most 1000 characters per message, 5 messages per person in 10 seconds. An administrator cannot read a room's chat, during or after the room (ADR 0006).

## 7. Where to look when something fails  [UNTESTED]

| Symptom | Look here |
|---|---|
| Service does not start | `journalctl -u ipath -n 100` (container: `docker logs`). A missing or wrong setting names the key. `App__PublicBaseUrl` and the database connection are required |
| `curl` to the app answers 400 | the `Host` header is not in `AllowedHosts`: use the `-H 'Host: ...'` of the commands above, or add the name |
| Page loads but calls fail with 403, or the sign-in loops | `App__PublicBaseUrl` must be exactly the address in the browser (https, same host); nginx must send `Host`, `X-Forwarded-Proto`, `X-Forwarded-For` as in the template |
| "Too many attempts" for everybody | `Hosting__TrustedProxies__0` is missing or wrong: all users count as the proxy's address |
| No mail arrives | First: is mail configured at all? The log has one warning "Mail is not configured" at start when `Mail__SenderAddress` is missing (queued mails wait; set it and restart). Otherwise the log shows each attempt and its error. Check `Mail__Host/Port/Security/Username/Password`, that `Mail__SenderAddress` is an address of your domain (SPF/DKIM) and that the relay allows this server's address. Failed mails are retried four times over about two and a half hours |
| Google sign-in fails | The redirect URI at Google must be exactly the one shown in Administration > System > Sign-in (`<App__PublicBaseUrl>api/account/google/signin`); client id and secret set there (or in the env file, and nothing saved there); `App__PublicBaseUrl` the same host. "Check configuration" shows whether the server reaches Google |
| OpenID Connect sign-in fails, "does not trust the certificate" | The provider's certificate comes from your own CA: mount the CA on the server (`SSL_CERT_FILE` or the system store, see the sign-in section of this runbook); not an admin setting |
| The `ipath_server` container stays `unhealthy` and `caddy` never starts | `AllowedHosts` lacks `localhost;127.0.0.1`: the health check sends `Host: localhost` and the app answers 400. Set `<name>;localhost;127.0.0.1` and redeploy |
| No value sets although the folder is filled | the log says `The value-set folder could not be read (UnauthorizedAccessException)`: the container user (uid 1654) cannot read the folder, `chmod -R a+rX <folder>` and restart |
| An upload fails | nginx `client_max_body_size` (4100m on the case upload location, 65m on `/api/uploads/`, 4m elsewhere) and its timeouts; `Files__MaxUploadBytes`; free disk under `Files__Root`; write rights of the service user on `/opt/ipath/data` |
| The bell does not update live | nginx: `proxy_buffering off` on the stream location and HTTP/2 to the browser (template); the bell polls every 60 s anyway |
| Grafana shows nothing from iPath | section "Telemetry export": both switches, OTEL_EXPORTER_OTLP_ENDPOINT as the container sees it (not localhost), protocol and port match the collector; the app itself does not log export errors |
| Locked out of the admin account | section 4: `admin reset-password` or `admin unlock` first; `create-admin --force` only when no admin can sign in at all |
| An admin lost the phone with the authenticator app | "Admin two-factor authentication" below: `admin reset-2fa` |

## 8. Docker or Podman (second path)  [PARTLY TESTED with Podman 5.8 + `docker compose` 2.39 on Windows]

*Tested:* the archive build, `podman load`, `docker compose up -d` with this compose file and a throwaway Postgres on a free port (both
containers healthy, `/health`, the UI index and a deep link, the non-root user can write to the volume, `create-admin` through
`compose exec`, the container refuses a second admin), then `down -v` and the image removed. *Not tested:* real Docker (only
Podman here), the daemon and registry variants of 8a, a proxy in front, the trusted-proxy address for your network. The log
shows harmless messages: Npgsql looking for `libgssapi_krb5` (Kerberos, unused; the app now disables GSS encryption in its connection string, which should silence it: not re-checked on a server) and a warning that the Data Protection keys
in the database are not encrypted at rest (see the report).

The image is built by the .NET SDK (`dotnet publish /t:PublishContainer`, no Dockerfile); it holds the API and the UI, runs as the
non-root user of the base image and listens on 8080 (HTTP; TLS is the proxy's job). Podman: replace `docker` by `podman`. Names
follow iPath.NET: service `ipath_server`, database service `db`, user `ipathuser`, volume `pgdata`.

**8a. Build the image** (on your machine; the UI is built first by `publish.ps1`)

```powershell
./deploy/publish.ps1 -Container daemon -Tag 2026-11-12      # into the local Docker daemon
./deploy/publish.ps1 -Container tar -Tag 2026-11-12         # no daemon, or to copy: artifacts/ipath-api.tar.gz
docker load -i artifacts/ipath-api.tar.gz                   # on the machine that runs it (podman load -i ...)
./deploy/publish.ps1 -Container registry:registry.example.org/team -Tag 2026-11-12   # or push to a registry
```

**Which build is it? (VERSION2)** The About page ("Version 0.1.0 · build e74e608e · built 4 Dec 2026 12:30 UTC") and the anonymous `GET /api/version` (`commit`, `builtOn`) name the build. `publish.ps1 -Container` passes the current short commit and the UTC time itself. When you build with the root `Dockerfile` (`docker build`, Portainer, `docker compose`), pass them as build arguments, otherwise the commit shows as `unknown` and no time is shown:

```bash
docker build -t ipath-api:$(git rev-parse --short HEAD) \
  --build-arg IPATH_COMMIT=$(git rev-parse --short HEAD) --build-arg IPATH_BUILT_ON=$(date -u +%FT%TZ) .
# the stack files (portainer-stack.yml, compose.test-mailpit.yml) take the same two values from the environment variables IPATH_COMMIT and IPATH_BUILT_ON
```

The image carries them as the environment variables `IPATH_BUILD_COMMIT` and `IPATH_BUILD_TIME`, read once at start; a value that is not a hex commit (up to 40 characters) or not an ISO 8601 time is ignored. Portainer cannot compute them: put a commit and a time in the stack's environment variables when you redeploy, or leave them out.

**8b. One container** (Postgres elsewhere)

```bash
docker volume create ipath_data
docker run --rm -v ipath_data:/data docker.io/library/busybox:1.37 chown -R 1654:1654 /data    # a new volume is root-owned; the app runs as uid 1654
docker run -d --name ipath --restart unless-stopped --env-file ipath.env \
  -e ASPNETCORE_URLS=http://+:8080 -e Files__Root=/data/files \
  -p 127.0.0.1:8080:8080 -v ipath_data:/data --read-only --tmpfs /tmp ipath-api:2026-11-12
```

**8c. API + Postgres with Compose** (the way to use)

```bash
cp deploy/docker-compose.yml deploy/ipath.env.example .      # rename ipath.env.example to ipath.env and edit it (never commit it)
# in ipath.env: POSTGRES_PASSWORD, and the same password in ConnectionStrings__Postgres with Host=db (not localhost; Compose only)
export IPATH_IMAGE=ipath-api:2026-11-12
docker compose up -d && docker compose ps       # both healthy after about a minute
curl -s http://127.0.0.1:8080/health            # {"status":"Healthy","version":"…"}
docker compose exec ipath_server dotnet iPath.Api.dll create-admin you@your-domain your.name      # section 4
```

Postgres is not published to the host. The migrations run when the API starts. The proxy (nginx as in section 3.6 with
`proxy_pass http://127.0.0.1:8080`) needs the same upload limits and timeouts; set `Hosting__TrustedProxies__0` to the address from
which the proxy reaches the container (read the bridge gateway with `docker network inspect`; check in the log that the client
address is the real one).

**Portainer:** to build and run straight from the GitHub repo with no registry, see `deploy/PORTAINER.md` (including an optional Caddy HTTPS service for a LAN install). The same stack file on a VM without Portainer: "A plain VM without Portainer" below (clone, proxy on another machine, update, rollback, backup).

**Local test with Mailpit (no real mail):** `deploy/compose.test-mailpit.yml` builds iPath from the repo and runs it with Postgres and a Mailpit that catches every mail, on `http://localhost:8090` (iPath) and `http://localhost:8026` (Mailpit), away from the dev ports. The commands to start it, create the admin and remove it again are at the top of the file. It is for one machine only (plain http works on localhost); for a server use `portainer-stack.yml`. **[UNTESTED: written from `portainer-stack.yml`, not run by the project lead.]**

**8d. Update, rollback, backup, logs**

```bash
export IPATH_IMAGE=ipath-api:2026-11-20 && docker compose up -d       # update (back up first)
export IPATH_IMAGE=ipath-api:2026-11-12 && docker compose up -d       # rollback: the old tag is still there (migrations: section 5)
docker compose logs -f ipath_server                                   # logs
docker compose exec -T db pg_dump -U ipathuser -Fc ipath > ipath-$(date +%F).dump        # -T: a terminal would corrupt the binary dump
# originals: through the compose project's own volume (a plain "docker run -v ipath_data:" would mount a new, empty one: Compose prefixes volume names)
docker compose run --rm --no-deps -v "$PWD":/backup volume_owner tar czf /backup/files-$(date +%F).tgz -C /data .
# keep dumps and archives mode 0600 (umask 077): the dump holds the Data Protection keys
```

## A plain VM without Portainer (the stack file with `docker compose`)  [UNTESTED here; the recipes were run once on a test VM and not repeated]

The same `deploy/portainer-stack.yml` runs without Portainer: `docker compose` builds the image from the clone and starts the same services. Every variable of `deploy/PORTAINER.md` ("Add the stack") goes into a `.env` file (mode 600, never committed) in the folder you run compose from. Use `-p ipath` so the containers are named like Portainer's (`ipath-ipath_server-1`, `ipath-db-1`).

**Prepare the host (Ubuntu).** Docker Engine and Compose v2 from Docker's apt repository. A stock Ubuntu 24.04 can carry the `podman-docker` shim and `docker-compose` 1.29, which do not run this stack: `docker compose version` must print v2. The build needs 3 to 4 GB of RAM (Node and the .NET SDK) and access to `docker.io`, `mcr.microsoft.com`, npm, NuGet and GitHub. The volumes live under Docker's data folder (`/var/lib/docker`): put it on the big disk before the first start. The test VM was given 100 GB of disk, 10 to 12 GB of RAM and some swap for a full import; that is what it had, not a measured requirement.

**Get the repository (private repository).** GitHub has no password login for git (an account that signs in with Google has no password at all).

- A **deploy key** fits a plain VM: `ssh-keygen -t ed25519 -f ~/.ssh/ipath_deploy -N ''`, add the `.pub` file in the repository's Settings > Deploy keys (read-only), then `GIT_SSH_COMMAND='ssh -i ~/.ssh/ipath_deploy -o IdentitiesOnly=yes' git clone git@github.com:<owner>/<repo>.git`; run `git config core.sshCommand 'ssh -i ~/.ssh/ipath_deploy -o IdentitiesOnly=yes'` in the clone so later pulls use it.
- Or HTTPS with the fine-grained token of `deploy/PORTAINER.md`: git asks for the user name and takes the token as the password. If a global git config pins a credential user name for `github.com` that belongs to another account, override it for the one command: `git -c credential.https://github.com.username=<repo-account> clone https://github.com/<owner>/<repo>.git`. Do not put the token in the URL or the remote.

**Start it.**

```bash
cd <clone>/deploy                       # the build context is the parent folder of the stack file
cp /path/to/your.env .env && chmod 600 .env
docker compose -p ipath -f portainer-stack.yml up -d --build        # the first build takes several minutes
docker compose -p ipath -f portainer-stack.yml ps                   # both healthy after about a minute
docker compose -p ipath -f portainer-stack.yml exec ipath_server dotnet iPath.Api.dll create-admin you@your-domain your.name --by <your-name>
```

Value-set folder: create it and make it readable for uid 1654 before the first start (`deploy/PORTAINER.md`, "ICD-O value sets": `chmod -R a+rX`). A folder that the container user cannot enter gives `The value-set folder could not be read (UnauthorizedAccessException)` and an app without value sets; the app still starts.

**Settings the stack does not pass.** The stack passes a fixed list to the container; a variable that is not on it does nothing, however it is set in `.env`. On the list: everything in the table of `deploy/PORTAINER.md`, including the upload quotas (`Files__MaxStoredBytesPerUser`, `Files__MaxBytesPerUserPerDay`, bytes; empty or 0 = unlimited), `Files__MaxUncompressedBytes` and `Cases__NewWindowDays`. Not on it: `RateLimiting__*`, `Identity__Password__*`, `Mobile__*`, `Files__MaxImagesPerCase`, `Files__MaxConcurrentUploadsPerUser` and any other line of `deploy/ipath.env.example` that table does not name. Put those in an override file next to the stack file and pass both files (`deploy/demo/compose.demo.yml` is a worked example):

```yaml
# compose.local.yml
services:
  ipath_server:
    environment:
      Identity__Password__RequiredLength: "8"          # the floor is 8; a relaxed rule logs one warning at start
      RateLimiting__Account__PermitLimit: "20"
```

`docker compose -p ipath -f portainer-stack.yml -f compose.local.yml up -d`.

Rate limits are `RateLimiting__<Name>__PermitLimit` and `__Window` (a fixed window; the default in brackets): `Account` (sign-in, register, reset and the other account calls that strangers can reach: 10 per 1 minute, counted per client address and endpoint), `PasswordForgot` (5 per 10 minutes, per address), `EntryPage` (120 per 1 minute), `Upload` (120 per 1 minute, per user), `Files` (6000 per 1 minute, per user: slide tiles), `NotificationStream` (10 per 1 minute), `Feedback` (10 per 10 minutes), `PairingRedeem` (10 per 1 minute), `PairingCreate` (10 per 10 minutes); more exist for content, value sets, messages and case rooms. Behind a proxy `Hosting__TrustedProxies__0` or `Hosting__TrustedNetworks__0` must be right, or every user counts as the proxy's address. There is no "uploads off" switch: a quota of 0 means unlimited, so a small positive quota, or a small `Files__MaxUploadBytes`, is the way to restrict uploads (a public demo: `deploy/demo/README.md`, "Quotas and limits").

**Proxy on another machine.** The default publishes the app on `127.0.0.1` only, which a proxy elsewhere cannot reach. In `.env`:

| Variable | Value |
|---|---|
| `IPATH_BIND` | the VM's address on the network the proxy uses (not `0.0.0.0` unless a firewall limits the port) |
| `Hosting__TrustedNetworks__0` | the proxy's address as the container sees it, `<proxy-address>/32`; without it the default `172.16.0.0/12` does not match, the forwarded headers are ignored and the sign-in cookies and the client address break |
| `App__PublicBaseUrl` | `https://<public-name>/` |
| `AllowedHosts` | `<public-name>;localhost;127.0.0.1` (the container's health check sends `Host: localhost`) |
| `COMPOSE_PROFILES`, `IPATH_HOSTNAME` | removed (no Caddy) |

On the proxy host use `deploy/nginx-ipath.conf` with its `upstream` pointed at `<vm-address>:8080`. Only the proxy may reach that port: Docker publishes ports around `ufw`, so restrict it in the `DOCKER-USER` chain or the network firewall, not only in `ufw`.

**Switch from the Caddy container to a proxy.** `up -d` does not remove a service that is no longer in the active profile: the old `caddy` container keeps running. After removing `COMPOSE_PROFILES` from `.env`:

```bash
COMPOSE_PROFILES=https docker compose -p ipath -f portainer-stack.yml rm -sf caddy      # the profile must be named, or compose does not know the service
docker compose -p ipath -f portainer-stack.yml up -d
```

The `caddy_data` volume (the internal CA) stays until you remove the volumes.

**Update, rollback, backup.** Tag every build with the commit, so the old image stays for a rollback; pass the commit and the build time too (`--build-arg IPATH_COMMIT=$(git rev-parse --short HEAD) --build-arg IPATH_BUILT_ON=$(date -u +%FT%TZ)` for a plain `docker build`, or the two variables below for the stack file), so the About page tells which build runs. Back up first (migrations run at start and may not be reversible, section 5).

```bash
cd <clone>/deploy && C="docker compose -p ipath -f portainer-stack.yml"           # add -f compose.local.yml etc. as in use
umask 077
$C exec -T db pg_dump -U ipathuser -Fc ipath > ipath-$(date +%F-%H%M).dump          # -T: a terminal would corrupt the binary dump
$C run --rm --no-deps -v "$PWD":/backup volume_owner tar czf /backup/files-$(date +%F-%H%M).tgz -C /data .
git pull
export IPATH_TAG=$(git rev-parse --short HEAD)                                      # put the same value in .env, or a later "up" builds the default tag
export IPATH_COMMIT=$IPATH_TAG IPATH_BUILT_ON=$(date -u +%FT%TZ)                    # the About page and GET /api/version show them (without: commit "unknown")
$C up -d --build
for i in $(seq 1 40); do [ "$(docker inspect --format '{{.State.Health.Status}}' ipath-ipath_server-1)" = healthy ] && break; sleep 5; done
curl -s -H 'Host: localhost' http://127.0.0.1:8080/health                           # {"status":"Healthy","version":"…"}
# rollback, when the new release added no migration (its sprint report says): the old image is still there
IPATH_TAG=<old tag> $C up -d --no-build
```

When the release added a migration, stop the app and restore both backups before you start the old tag. The restore **has not been rehearsed** (open point):

```bash
$C stop ipath_server
$C exec -T db dropdb -U ipathuser ipath && $C exec -T db createdb -U ipathuser ipath
$C exec -T db pg_restore -U ipathuser --no-owner -d ipath < ipath-<date>.dump
$C run --rm --no-deps -v "$PWD":/backup volume_owner sh -c 'rm -rf /data/files && tar xzf /backup/files-<date>.tgz -C /data && chown -R 1654:1654 /data'
IPATH_TAG=<old tag> $C up -d --no-build
```

A nightly backup is the same two backup commands in a root-owned script run from root's crontab (as in section 6; "%" ends a crontab line). Keep dumps and archives mode 0600 and copy them off the host: the dump holds the Data Protection keys. A test VM also used a private helper script (`update.sh`: backup, pull, rebuild tagged with the commit, wait healthy, `--rollback <tag>`); it is not in the repository.

**Two stacks on one host** (for example test and demo): both build `ipath-api:${IPATH_TAG:-portainer}`, so a second build with the same tag overwrites the first stack's image, and the first stack runs the new code at its next restart. Give each stack its own `IPATH_TAG`, or build once and let the second stack reuse the image with `up -d --no-build` and the same tag (what `deploy/demo/reset-demo.sh` does: it requires the image to exist). The compose project names (`-p`) and the host ports (`IPATH_PORT`) must differ too.

**Mail caught by Mailpit on a server** (**not run on a server yet**). `deploy/compose.test-mailpit.yml` is a separate localhost-only stack. For the real stack use the override `deploy/compose.mailpit.yml` (header of the file): `COMPOSE_PROFILES=mailpit`, `Mail__SenderAddress=<sender@example.org>`, `Mail__Host=mailpit`, `Mail__Port=1025`, `Mail__Security=None`; read the mails through an SSH tunnel to `127.0.0.1:8026` on the server.

**Old images from the read-only share** (**not run on a server yet**). The override `deploy/compose.legacy-images.yml`: `IPATH_LEGACY_IMAGES_DIR=<read-only host mount point> docker compose -p ipath -f portainer-stack.yml -f compose.legacy-images.yml up -d`. Details: "Old images from a read-only share (IMG1)".

**Rehearse on a laptop with Podman (Windows).** The same stack file runs under Podman with a `docker compose` that talks to the Podman socket, from a clone and with a `.env` (`App__PublicBaseUrl=http://localhost:8080/`, `AllowedHosts=localhost;127.0.0.1`: plain http works on localhost; mail through `compose.mailpit.yml`). Differences:

- Podman refuses a bind source that does not exist: create `IPATH_VALUESETS_DIR` (and `IPATH_LEGACY_IMAGES_DIR` when used) first.
- Building a Linux image from files on Windows prints a file-permissions warning; it is harmless on a laptop.
- A `podman machine` of type WSL takes its memory from `%UserProfile%\.wslconfig` (`[wsl2]`, `memory=`); `podman machine list` can keep showing the 2 GiB the machine was created with. Raise it in `.wslconfig`, run `wsl --shutdown`, and start the machine again before the first build (3 to 4 GB are needed). Reported on the test laptop, not checked by the agents.
- Podman's default networks are not inside `172.16.0.0/12` (netavark uses 10.89.x.x, not checked here). That matters only behind a proxy, where `Hosting__TrustedNetworks__0` has to name the real network.
- On a machine that also runs a development setup, keep the stack off the development ports.

## Demo host (DEMO2)

A showcase host with synthetic content, reset every night, its own admin password file and slide cases: `deploy/demo/README.md` (files, `reset-demo.sh`, "How to sign in as demo admin"). `seed-demo` is described in the DEMO1 report (project archive) and the DEMO2 report (project archive).

## 9. IIS (notes only)  [UNTESTED, not testable here]

1. Install the **ASP.NET Core Hosting Bundle (.NET 10)** and Postgres, then `iisreset`.
2. Copy `artifacts/publish` to the site folder; replace the generated `web.config` by `deploy/web.config.iis` (upload limit just
   under 4 GB: keep `Files__MaxUploadBytes` below it).
3. Site with an HTTPS binding; application pool "No Managed Code"; give the pool identity modify rights on the files folder
   (`Files__Root`).
4. The values of `ipath.env.example` as **machine environment variables** (restart the pool), not in `web.config`.
   `Hosting__TrustedProxies__0` only when another proxy sits in front of IIS.
5. First admin: section 4, elevated PowerShell in the site folder.
6. In-process hosting ignores the Kestrel 1 MB JSON limit (IIS's own default applies) and ANCM's `requestTimeout` (it is for
   out-of-process hosting only); the upload endpoint's own size limit is honoured.
