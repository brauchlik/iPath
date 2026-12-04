# The iPath demo host

How a public demo (example address `https://demo.example.org/`) can be run: its own folder (example `/opt/ipath-demo`), its own compose
project (`ipath-demo`), own database and volumes, reset every night (example: 03:30). The install steps (DNS, nginx, certificate, first run) are the
operator's plan; this folder holds the files they use. Synthetic content only, no real data, no real address or secret in the repository.

| File | Use |
|---|---|
| `reset-demo.sh` | the nightly reset: tear down, start, seed, write the admin password file. Run as root |
| `compose.demo.yml` | override for `deploy/portainer-stack.yml`: demo Mailpit, upload quotas, slide folder, settings the stack does not pass |
| `demo.env.example` | the lines of `/opt/ipath-demo/.env` (all commented) |
| `nginx-demo.conf` | the https server block on the proxy host |

## Files on the VM

In `/opt/ipath-demo` (all mode 600 except the script and the slide folder; never in git):

| File | Content |
|---|---|
| `.env` | the stack's settings (`demo.env.example`) |
| `demo-secret.env` | `Demo__Password='...'`, the password of `demo-viewer` and `demo-author` (reviewers get it), and the demo switch of `seed-demo` that the setting table of the DEMO1 report (project archive) names; the exact line is in the DEMO2 report (project archive). The switch is kept out of everything under `deploy/` on purpose (a test scans it). The password may contain no `'` and no `\`; at least 10 characters with upper case, lower case, a digit and a symbol. Type it into `read -rs` so it never lands in the shell history |
| `compose.demo.yml` | copy of the file in this folder, root-owned |
| `portainer-stack.yml` | copy of `deploy/portainer-stack.yml`, root-owned; refresh it by hand after each deploy that changes the stack file. The script never reads the stack file from a clone. Its build context is not used: the script requires the image to exist already |
| `reset-demo.sh` | copy of the script, **root-owned, mode 700**: a root job must not run a file from a clone that a normal user can write |
| `admin-password.txt` | written by the script, mode 600, owner root: the current password of `demo-admin` |
| `slides/` | the slide zips (below) |

Install the files as root, from a checkout of the repository:

```bash
sudo install -o root -g root -m 700 deploy/demo/reset-demo.sh /opt/ipath-demo/
sudo install -o root -g root -m 644 deploy/demo/compose.demo.yml deploy/portainer-stack.yml /opt/ipath-demo/
sudo chown root:root /opt/ipath-demo && sudo chmod 755 /opt/ipath-demo
sudo chown root:root /opt/ipath-demo/.env /opt/ipath-demo/demo-secret.env && sudo chmod 600 /opt/ipath-demo/.env /opt/ipath-demo/demo-secret.env
```

The script refuses to run unless the folder, itself, `.env`, `demo-secret.env`, `compose.demo.yml` and `portainer-stack.yml` are owned by root and not writable by group or others. It reads
only the `Demo__Password` and `Demo__Enabled` lines of `demo-secret.env` (last line wins; the file is never sourced), refuses an empty password, a `.env` whose last `App__PublicBaseUrl` is not the demo's, an environment variable
`App__PublicBaseUrl` that differs, an `image_tag` (set at the top of the script) that is not a plain tag (`A-Z a-z 0-9 . _ -`), and an image that does not exist locally. `reset.log` is kept at mode 600.

## How to sign in as demo admin

`demo-admin` has its own password. It is new at every reset (every seed run, nightly in the example), so a password you read yesterday no longer works. `Demo__Password`
does **not** apply to this account; `demo-viewer` and `demo-author` keep the fixed `Demo__Password`.

1. Read the current password on the VM (the file is root-only):

   ```bash
   sudo cat /opt/ipath-demo/admin-password.txt
   ```

   One line, the password. Copy it from the terminal; never paste it into chat or a ticket.

2. Sign in at `https://demo.example.org/` as `demo-admin` with that password.

If the file is missing or the password is refused, the last reset did not finish (the script deletes the old file before it replaces the database,
so a missing file always means a failed reset). Run the reset by hand (1 to 2 minutes; it deletes the demo data and seeds it again), then read the file again:

```bash
sudo /opt/ipath-demo/reset-demo.sh
sudo cat /opt/ipath-demo/admin-password.txt
```

If the script prints `REFUSED` or `NOT healthy`, read the last lines of `reset.log`. The reset must run as root (root's crontab: `sudo crontab -e`,
line `30 3 * * * umask 077; /opt/ipath-demo/reset-demo.sh >> /opt/ipath-demo/reset.log 2>&1`), or it cannot write the root-owned file.
Check the VM's time zone first (`timedatectl`); the site is down for 1 to 2 minutes at reset.

Without `--admin-password-to-stdout` the new admin password is shown to nobody: `seed-demo` then says so and the account cannot sign in. That is
intended for a host where nobody needs the admin; the demo host's script always passes the option.

## The command

`seed-demo` is run inside the container, once per reset, with the switch and the password passed by name from `demo-secret.env`:

```bash
docker exec -i -e <demo switch> -e Demo__Password ipath-demo-ipath_server-1 dotnet iPath.Api.dll seed-demo --admin-password-to-stdout > password-file
```

With `--admin-password-to-stdout` **stdout is the admin password and nothing else** (one line, written after a successful run); the log, the created-rows
summary and every message go to stderr, which the cron job appends to `reset.log`. A refused or failed run writes nothing to stdout and exits with 1.
A second run on the same database changes nothing and writes nothing to stdout (the existing password is not known any more, only its hash is stored).
The admin password never reaches the app log, telemetry or an exception text; tests check the process output, the log sink and the stored hash.

## Slides

`Demo__SlidesFolder` (set to `/slides` by `compose.demo.yml`) is a folder of `*.dzi.zip` files. Each valid file becomes one published case of
`demo-author` in the open group "Demo teaching cases" with the slide as its file, plus two comments by `demo-admin` posted 3 and 1 hours before the seed, so
`demo-viewer` finds that case new with 2 new comments. A missing or empty folder is skipped silently. A zip that is not a valid `.dzi.zip` is skipped with one line on stderr.
Without slides the two comments go to "Demo 4 · Thyroid, cytology". Running the seed again adds the slide cases that are missing and changes nothing else.

Zip layout: `slideNN.dzi` and the folder `slideNN_files/` at the zip root, nothing else, plain relative paths (`tar -a -c -f slide01.dzi.zip slide01.dzi slide01_files`).
The container runs as uid 1654, so the folder and the files must be world-readable: `chmod 755 slides && chmod 644 slides/*.dzi.zip` (the install steps' `umask 077` would make them unreadable).
The folder is mounted read-only. The seed does not apply the upload limits (a slide is 3 to 11 MB, the demo's limit 2 MB), but a slide that unpacks to
more than `Files__MaxUncompressedBytes` is refused by the seed and not served: `compose.demo.yml` sets 32 MiB, because the default is 4 times the upload limit (8 MiB).

## Quotas and limits

| Setting | Demo value | Note |
|---|---|---|
| `Files__MaxUploadBytes` | `2097152` (2 MB) | one file |
| `Files__MaxBytesPerUserPerDay` | `5242880` (5 MB) | kept in memory: the nightly restart resets it |
| `Files__MaxStoredBytesPerUser` | `20971520` (20 MB) | counts the originals a user created |
| `Files__MaxUncompressedBytes` | `33554432` (32 MiB) | see Slides; also bounds what a reviewer's upload may declare |

The stack file `portainer-stack.yml` passes only a fixed list of settings to the container (the three `Files__Max*` settings above and `Cases__NewWindowDays` are on it, empty by default); the override file gives them the demo's values and adds `Demo__SlidesFolder`. Any other setting (`RateLimiting__*`, `Identity__Password__*`, see `deploy/RUNBOOK.md`, "A plain VM without Portainer") needs a line in the override file. The seeded files (12 generated images, about 180 KB, and the slides) are created by the command, not by a user, so
**no account's stored-bytes quota counts them** (checked by a test): the quota is for what reviewers upload. Registration is closed (the demo community does not accept
registrations; `GET /api/registration` answers `open:false`). The account rate limit (`RateLimiting:Account`, default 10 per 1 minute) stays at its default. It is counted per client address and endpoint in a fixed window, not per account: the eleventh call to one endpoint from one address within the minute gets `429` until the window has passed, then it works again (a restart is not needed). Separately, Identity locks an account for 15 minutes after 5 wrong passwords in a row, which a visitor who keeps failing the shared password can cause for that account.

## New markers

The seeded cases are `3 x n` days old (n = 1 to 10: 3 to 30 days) and `Cases:NewWindowDays` is 30, so every case and every seeded comment is inside the window. All cases are published at seed
time, so any account that has not opened a case sees it as new; a case of the account itself never is.
