#!/usr/bin/env bash
# Self-check of the one narrow exception in tools/check-private-strings.sh: the range lines of deploy/coturn/turnserver.conf.example pass, every
# other private address in that file is still reported. Works in a throw-away git repository (nothing of this checkout is changed).
# Exit 0: the exception behaves as documented. 1: it does not. Usage: tools/check-private-strings-selftest.sh
set -uo pipefail

root=$(git rev-parse --show-toplevel 2>/dev/null) || { echo "not inside a git checkout" >&2; exit 2; }
tmp=$(mktemp -d) || exit 2
trap 'rm -rf "$tmp"' EXIT

mkdir -p "$tmp/tools" "$tmp/deploy/coturn"
cp "$root/tools/check-private-strings.sh" "$tmp/tools/"
cp "$root/deploy/coturn/turnserver.conf.example" "$tmp/deploy/coturn/"
cd "$tmp" || exit 2
git init -q . && git add -A && git -c user.name=selftest -c user.email=selftest@example.invalid commit -q -m base

failed=0
expect() { # expect <description> <0|1> <exit code seen>
  if [ "$2" -ne "$3" ]; then echo "FAIL: $1 (expected exit $2, got $3)"; failed=1; else echo "ok:   $1"; fi
}

tools/check-private-strings.sh >/dev/null 2>&1
expect "the file as committed (ranges only) is clean" 0 $?

conf=deploy/coturn/turnserver.conf.example
# The addresses are put together here so that this file itself holds no private address.
lan="192.168"; ten="10"; low="172.16"; high="172.31"
for stray in "listening-ip=$lan.1.5" "allowed-peer-ip=$ten.1.2.3" "denied-peer-ip=$low.0.0-$high.255.255 # and $ten.9.9.9" "relay-ip=172.$((10 * 2)).0.4"; do
  cp "$root/$conf" "$conf"
  printf '%s\n' "$stray" >> "$conf"
  git add -A && git -c user.name=selftest -c user.email=selftest@example.invalid commit -q -m stray
  out=$(tools/check-private-strings.sh 2>&1)
  code=$?
  expect "a stray line is reported: $stray" 1 "$code"
  case "$out" in *"[private-ipv4] $conf:"*) echo "ok:   ... by the private-ipv4 rule" ;; *) echo "FAIL: ... not named by the private-ipv4 rule"; failed=1 ;; esac
done

exit "$failed"
