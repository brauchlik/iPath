#!/usr/bin/env bash
# Builds an Android APK of apps/mobile inside a rootless Podman container (JDK 21, Node 22, Android SDK 36: container/Containerfile).
#   scripts/apk-container.sh debug      # "debugapk" web build (tester settings on) + debug APK
#   scripts/apk-container.sh release    # production web build + UNSIGNED release APK (signing is done separately, on the maintainer's machine)
#   scripts/apk-container.sh image      # only build/refresh the image
# The whole repository (worktree) is mounted, because the app imports ../ui. No port is published. The Gradle and npm caches live in the named
# Podman volumes ipath-android-gradle and ipath-android-npm; the debug signing key lives in a folder of the user's home, IPATH_DEBUG_KEY_DIR (default ~/.local/share/ipath-android-debugkey), not in a volume: a `podman volume prune` once removed the volumes and with them the key (30 Nov). Back that folder up; a new key means every phone must uninstall the app once. The finished APK is copied to apps/mobile/apk-out/ (git-ignored) as
# ipath-<version>-<debug|release-unsigned>-<short commit>[-dirty].apk, and the path is printed on the last line.
#   Push (PUSH1, optional): when the Firebase client configuration exists, the build uses it. IPATH_GOOGLE_SERVICES_JSON names the file (default ~/.config/ipath/firebase/google-services.json, outside every repository,
#   mode 0600). It is checked on the host (valid JSON, a client entry; the content is never printed), mounted read-only into the container, copied to android/app/google-services.json after `npm ci` and just
#   before Gradle, and removed again when the container ends (the host removes it too, should the container be killed). The default file missing means a build with push off (no error); a file named by the variable
#   that is missing or invalid is an error. IPATH_NO_FIREBASE=1 builds without the file even when it exists. Debug and release builds both use it. The server's FCM key is not part of any build.
#   IPATH_SYSTEMD_SCOPE=1: start the build container (and the image build) inside its own transient systemd user scope (`systemd-run --user --scope`). Needed on a machine where an agent's
#   or a login session's end sends SIGTERM to everything it started (the build then survives the session); leave it unset elsewhere (no systemd, Windows, macOS). The scope names are ipath-apk-image-<time>-<pid> and ipath-apk-build-<time>-<pid>.
# Environment: PODMAN (default podman), IPATH_ANDROID_IMAGE (default localhost/ipath-android-build:1). The container gets IPATH_BUILD_COMMIT (short commit, "-dirty" when the tree has changes) for the app build to show.
#   IPATH_DEBUG_TRUST_CERT=<path of a PEM or DER certificate file>: "debug" only. Only its first certificate (extracted on the host with openssl, never a private key)
#   is mounted read-only into the container and the debug APK additionally trusts that one certificate (android/app/build.gradle). "release" never passes it, even when it is set on the host.
set -euo pipefail

kind="${1:-debug}"
case "$kind" in debug | release | image) ;; *) echo "usage: $0 debug|release|image" >&2; exit 1 ;; esac

podman="${PODMAN:-podman}"
# Optional: run the container in its own systemd user scope (see the header). in_scope <label> <command...>: the label keeps the scope names of the image build and of the build run apart.
in_scope() {
  local label=$1; shift
  if [ "${IPATH_SYSTEMD_SCOPE:-}" = 1 ]; then
    systemd-run --user --scope --quiet --unit="ipath-apk-$label-$(date +%s)-$$" -- "$@"
  else
    "$@"
  fi
}
if [ "${IPATH_SYSTEMD_SCOPE:-}" = 1 ]; then
  command -v systemd-run > /dev/null || { echo "IPATH_SYSTEMD_SCOPE=1 needs systemd-run on the PATH." >&2; exit 1; }
fi
image="${IPATH_ANDROID_IMAGE:-localhost/ipath-android-build:1}"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
root="$(git -C "$here" rev-parse --show-toplevel)"

if ! "$podman" image exists "$image"; then
  in_scope image "$podman" build -t "$image" -f "$here/container/Containerfile" "$here/container"
fi
[ "$kind" = image ] && exit 0

keydir="${IPATH_DEBUG_KEY_DIR:-$HOME/.local/share/ipath-android-debugkey}"
mkdir -p "$keydir" && chmod 700 "$keydir"
for v in ipath-android-gradle ipath-android-npm; do "$podman" volume exists "$v" || "$podman" volume create "$v" > /dev/null; done

# The debug trust certificate goes into the container only for a debug build. Only its FIRST certificate leaves the host: it is extracted here into a private temp directory
# (a file that also holds a private key never reaches the container, which runs npm install scripts) and mounted read-only at a fixed path. No message prints the path.
trust_args=()
[ "$kind" = debug ] || unset IPATH_DEBUG_TRUST_CERT
if [ "$kind" = debug ] && [ -n "${IPATH_DEBUG_TRUST_CERT:-}" ]; then
  command -v openssl > /dev/null || { echo "openssl is needed on the host to extract the certificate for IPATH_DEBUG_TRUST_CERT; install it or unset the variable." >&2; exit 1; }
  [ -f "$IPATH_DEBUG_TRUST_CERT" ] && [ -r "$IPATH_DEBUG_TRUST_CERT" ] || { echo "IPATH_DEBUG_TRUST_CERT is set but names no readable file." >&2; exit 1; }
  trust_dir="$(mktemp -d)"
  chmod 700 "$trust_dir"
  # PEM first (openssl skips other blocks such as a private key and stops at the first certificate), then DER.
  { openssl x509 -in "$IPATH_DEBUG_TRUST_CERT" -outform PEM -out "$trust_dir/cert.pem" 2> /dev/null ||
    openssl x509 -inform DER -in "$IPATH_DEBUG_TRUST_CERT" -outform PEM -out "$trust_dir/cert.pem" 2> /dev/null; } ||
    { echo "IPATH_DEBUG_TRUST_CERT holds no X.509 certificate (PEM or DER)." >&2; exit 1; }
  grep -q -- '-----BEGIN CERTIFICATE-----' "$trust_dir/cert.pem" && ! grep -q 'PRIVATE KEY' "$trust_dir/cert.pem" ||
    { echo "IPATH_DEBUG_TRUST_CERT holds no X.509 certificate (PEM or DER)." >&2; exit 1; }
  chmod 600 "$trust_dir/cert.pem"
  trust_args=(--mount "type=bind,source=$trust_dir/cert.pem,destination=/run/ipath-debug-trust-cert,readonly" -e IPATH_DEBUG_TRUST_CERT=/run/ipath-debug-trust-cert)
fi

# The Firebase client configuration (PUSH1) goes into the container only for the build and never into a repository: read-only mount at a fixed path, copied to android/app/google-services.json inside the
# container after `npm ci`, removed by the container's own trap and again here. The host checks the file first; nothing prints its content or its project.
gs_args=()
gs_target="$here/android/app/google-services.json"
gs_copied=
gs_file="${IPATH_GOOGLE_SERVICES_JSON:-$HOME/.config/ipath/firebase/google-services.json}"
if [ "${IPATH_NO_FIREBASE:-}" = 1 ]; then
  echo "google-services.json: not used (IPATH_NO_FIREBASE=1), push is off in this build." >&2
elif [ ! -e "$gs_file" ] && [ -z "${IPATH_GOOGLE_SERVICES_JSON:-}" ]; then
  echo "google-services.json: none found, push is off in this build." >&2
else
  [ -f "$gs_file" ] && [ -r "$gs_file" ] && [ -s "$gs_file" ] || { echo "IPATH_GOOGLE_SERVICES_JSON (or the default file) is not a readable, non-empty file." >&2; exit 1; }
  node -e 'const d=JSON.parse(require("fs").readFileSync(process.argv[1],"utf8"));if(!d.project_info||!Array.isArray(d.client)||!d.client.length||!d.client[0].client_info)process.exit(1)' "$gs_file" ||
    { echo "The google-services.json file is not valid (not JSON, or no project_info/client entry)." >&2; exit 1; }
  gs_args=(--mount "type=bind,source=$gs_file,destination=/run/ipath-google-services.json,readonly" -e IPATH_GOOGLE_SERVICES=/run/ipath-google-services.json)
  gs_copied=1
  echo "google-services.json: found, this build can use push notifications." >&2
fi
cleanup() { rm -rf "${trust_dir:-}"; [ -z "$gs_copied" ] || rm -f "$gs_target"; }
trap cleanup EXIT

# The build commit is taken here, on the host: inside the container a worktree's git folder is not mounted, so git cannot name the commit there.
sha="$(git -C "$root" rev-parse --short HEAD)"
[ -z "$(git -C "$root" status --porcelain)" ] || sha="$sha-dirty"

# --userns=keep-id: files made in the mounted worktree belong to the calling user. The caches share /cache. The debug signing key lives in the volume
# $keydir (ANDROID_USER_HOME): one fixed key for all test APKs, so a new test APK installs over the previous one (a new key every build would force an uninstall).
in_scope build "$podman" run --rm --userns=keep-id --user "$(id -u):$(id -g)" -e HOME=/tmp \
  -v "$root:/work" \
  -v ipath-android-gradle:/cache/gradle -v ipath-android-npm:/cache/npm \
  -v "$keydir:/cache/android" -e ANDROID_USER_HOME=/cache/android -e IPATH_BUILD_COMMIT="$sha" \
  "${trust_args[@]}" "${gs_args[@]}" \
  -w /work/apps/mobile "$image" \
  bash -euc '
    if [ -n "${IPATH_GOOGLE_SERVICES:-}" ]; then trap "rm -f android/app/google-services.json" EXIT; fi
    npm ci
    if [ -n "${IPATH_GOOGLE_SERVICES:-}" ]; then cp "$IPATH_GOOGLE_SERVICES" android/app/google-services.json; chmod 600 android/app/google-services.json; fi
    npm run apk:'"$kind"'
  '

version="$(node -p "require('$here/package.json').version")"
if [ "$kind" = debug ]; then
  src="$here/android/app/build/outputs/apk/debug/app-debug.apk"; name="ipath-$version-debug-$sha.apk"
else
  src="$here/android/app/build/outputs/apk/release/app-release-unsigned.apk"; name="ipath-$version-release-unsigned-$sha.apk"
fi
mkdir -p "$here/apk-out"
cp "$src" "$here/apk-out/$name"
echo "$here/apk-out/$name"
