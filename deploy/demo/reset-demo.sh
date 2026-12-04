#!/usr/bin/env bash
# Resets the iPath DEMO to the seeded state. DESTRUCTIVE: deletes the demo database and files (compose project ipath-demo only).
# Runs as root from root's crontab: demo-admin gets a new random password at every seed, and this script writes it to the
# root-only file admin-password.txt. Install it root-owned and mode 700 in /opt/ipath-demo together with
# compose.demo.yml and portainer-stack.yml (README.md): everything a root job reads must be root-owned and not writable by
# group or others, so nothing is read from a clone that a normal user can write. Never prints a password.
set -euo pipefail
umask 077

# Edit these values for your host (the examples are placeholders); public_url must equal App__PublicBaseUrl in the demo .env.
demo_dir=/opt/ipath-demo
image_tag=portainer                    # the tag of the iPath image to run (IPATH_TAG of the stack); the image must already exist locally
project=ipath-demo
server="$project-ipath_server-1"
password_file=admin-password.txt
public_url=https://demo.example.org/

die() { echo "REFUSED: $*"; exit 1; }

# Owned by root, and not writable by group or others.
trusted() {
  local owner mode
  read -r owner mode < <(stat -c '%u %a' "$1") || die "cannot stat $1"
  [ "$owner" -eq 0 ] && [ $(( 8#$mode & 8#022 )) -eq 0 ] || die "$1 must be owned by root and not writable by group or others"
}

# The last line KEY=value of a file, value only; nothing else of the file is interpreted.
last_value() {
  local line
  line=$(grep -E "^$1=" "$2" | tail -n 1) || true
  printf '%s' "${line#"$1="}"
}

[ "$(id -u)" -eq 0 ] || die "run as root (the admin password file is root-only)"
cd "$demo_dir"
for path in "$demo_dir" "$(readlink -f "$0")" .env demo-secret.env compose.demo.yml portainer-stack.yml; do
  [ -e "$path" ] || die "$path is missing"
  trusted "$path"
done
touch reset.log
chmod 600 reset.log

compose=(docker compose -p "$project" --env-file .env -f portainer-stack.yml -f compose.demo.yml)

exec 9>.reset.lock
flock -n 9 || { echo "reset is already running"; exit 1; }

[ "$(last_value App__PublicBaseUrl .env)" = "$public_url" ] || die ".env is not the demo's"
if [ -n "${App__PublicBaseUrl:-}" ] && [ "$App__PublicBaseUrl" != "$public_url" ]; then
  die "the environment variable App__PublicBaseUrl differs from the demo's"
fi

demo_password=$(last_value Demo__Password demo-secret.env)
if [[ $demo_password =~ ^\'([^\']+)\'$ ]]; then
  demo_password=${BASH_REMATCH[1]}
fi
[ -n "$demo_password" ] || die "Demo__Password in demo-secret.env is missing or empty"
switch_value=$(last_value Demo__Enabled demo-secret.env)
[ "$switch_value" = "true" ] || die "demo-secret.env lacks the demo switch"
export Demo__Password="$demo_password"
export Demo__Enabled="$switch_value"
unset demo_password switch_value

IPATH_TAG=$image_tag
[[ $IPATH_TAG =~ ^[A-Za-z0-9._-]+$ ]] || die "image_tag is not a plain tag"
export IPATH_TAG
docker image inspect "ipath-api:$IPATH_TAG" > /dev/null 2>&1 \
  || die "image ipath-api:$IPATH_TAG is missing (compose would build it)"
mkdir -p slides

date -Is
# The database is about to be replaced: the old password would be a stale one, so a missing file means "last reset failed".
rm -f "$password_file"
echo "== down -v ($project): deletes the demo database and files"
"${compose[@]}" down -v --remove-orphans
echo "== up (image ipath-api:$IPATH_TAG)"
"${compose[@]}" up -d

for _ in $(seq 1 40); do
  [ "$(docker inspect --format '{{.State.Health.Status}}' "$server" 2>/dev/null)" = healthy ] && break
  sleep 5
done
[ "$(docker inspect --format '{{.State.Health.Status}}' "$server")" = healthy ] \
  || { echo "NOT healthy after 200 s: docker logs $server"; exit 1; }

echo "== seed-demo"
tmp=$(mktemp "$demo_dir/.admin-password.XXXXXX")
trap 'rm -f "$tmp"' EXIT
# Variables are passed by name, so no password appears in a process list. Stdout is the admin password and nothing else.
docker exec -i -e Demo__Enabled -e Demo__Password "$server" dotnet iPath.Api.dll seed-demo --admin-password-to-stdout > "$tmp"
if [ "$(wc -l < "$tmp")" -ne 1 ] || [ ! -s "$tmp" ]; then
  die "seed-demo did not hand out exactly one password line; $password_file not written"
fi
chown root:root "$tmp"
chmod 600 "$tmp"
mv -f "$tmp" "$demo_dir/$password_file"
echo "== done ($password_file written, root-only)"
